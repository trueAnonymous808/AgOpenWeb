// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Coverage;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// An Auto section asked off, whose "should be off" reading is at its threshold, flickering from
/// one tick to the next (#1146). Each tick that read "not off" cancelled the request: the module
/// was told on again and the off phase started over, so the valve chattered and the section never
/// went off on the screen. Field job J3: a drill's outer section, half in the headland for 7 s
/// beside a headland line that runs nearly along the pass, its relay on and off every 0.3–0.6 s,
/// the screen holding it on for 5 s. An off request now ends only when the section should be on.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class SectionOffRequestHoldsTests
{
    private const double OffSeconds = 0.5, OnSeconds = 1.0, Hz = 100;
    private static readonly CoverageResult Uncovered = new(0, false, false, 0);
    private static readonly CoverageResult Covered = new(1.0, true, true, 0);

    private SectionControlService _service = null!;
    // What the coverage says this tick: the look-ahead points' readings.
    private CoverageResult _lookOn, _lookOff;
    private ICoverageMapService _coverage = null!;

    [SetUp]
    public void SetUp()
    {
        _n = 0;
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 400);
        config.Tool.Offset = 0;
        config.Tool.LookAheadOnSetting = OnSeconds;
        config.Tool.LookAheadOffSetting = OffSeconds;
        config.Tool.SlowSpeedCutoff = 0;
        config.Tool.IsSectionOffWhenOut = false;
        config.Tool.IsHeadlandSectionControl = false;

        var coverage = _coverage = Substitute.For<ICoverageMapService>();
        coverage.GetSegmentCoverageMulti(default, default, default, default, default)
            .ReturnsForAnyArgs(_ => (Uncovered, _lookOn, _lookOff));
        _service = new SectionControlService(Substitute.For<IToolPositionService>(), coverage, config) { TickHz = Hz };

        var fence = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (-1000.0, -1000.0), (1000.0, -1000.0), (1000.0, 1000.0), (-1000.0, 1000.0) })
            fence.Points.Add(new BoundaryPoint(e, n, 0));
        fence.UpdateBounds();
        _service.SetFieldContext(new SectionFieldContext(new Boundary { OuterBoundary = fence }, null, true, false));
        _service.SetAllAuto();
        _service.MasterState = SectionMasterState.Auto;
    }

    private double _n;

    /// <summary>One control tick, north at 2.5 m/s; whether the module is told the section is on.</summary>
    private bool Tick(double e = 0)
    {
        _service.Update(new Vec3(e, _n, 0), 0, 0, 2.5);
        _n += 2.5 / Hz;
        return (_service.GetSectionBits() & 1) != 0;
    }

    /// <summary>
    /// A lap along the boundary: the section's end is over it for a moment, the valve is told shut and at once open again.
    /// It had not had the time to close, so the section is on, not only after the whole opening time: the screen and the
    /// map had a hole of 3 m where it had sprayed (field job P6, VALVES-NOT-FOLLOWING). Out for longer than it takes to
    /// close, it is shut and has its opening time.
    /// </summary>
    [TestCase(0.3, 0.02)]
    [TestCase(0.45, 0.02)]
    [TestCase(0.7, OnSeconds)]
    public void A_valve_told_open_again_before_it_was_shut_is_open(double outFor, double onAfter)
    {
        ConfigurationStore.Instance.Tool.IsSectionOffWhenOut = true;
        const double In = 998.0, Out = 998.1;   // the fence is at 1000 m, the section 2 m to each side
        _lookOn = _lookOff = Uncovered;
        for (int i = 0; i < 3 * Hz; i++) Tick(In);
        Assert.That(_service.SectionStates[0].IsOn, Is.True);

        for (int i = 0; i < outFor * Hz; i++)
        {
            Assert.That(Tick(Out), Is.False, "shut at once over the boundary");
            Assert.That(_service.SectionStates[0].IsOn, Is.False);
        }
        int ticks = 0;
        while (!_service.SectionStates[0].IsOn && ticks < 5 * Hz) { Tick(In); ticks++; }
        Assert.That(ticks / Hz, Is.EqualTo(onAfter).Within(0.02));
    }

    /// <summary>What the operator shuts, with its button or the master, opens again with its whole time.</summary>
    [Test]
    public void A_section_the_operator_shut_has_its_whole_opening_time([Values] bool byTheMaster)
    {
        SectionOn();
        if (byTheMaster) _service.MasterState = SectionMasterState.Off; else _service.SetSectionState(0, AgOpenWeb.Services.Interfaces.SectionButtonState.Off);
        Assert.That(_service.SectionStates[0].IsOn, Is.False);
        if (byTheMaster) _service.MasterState = SectionMasterState.Auto; else _service.SetSectionState(0, AgOpenWeb.Services.Interfaces.SectionButtonState.Auto);
        int ticks = 0;
        while (!_service.SectionStates[0].IsOn && ticks < 5 * Hz) { Tick(); ticks++; }
        Assert.That(ticks / Hz, Is.EqualTo(OnSeconds).Within(0.02));
    }

    /// <summary>
    /// A computer too busy to deliver the control loop's rate: the phases last their seconds all the same. Counted in
    /// ticks, a delay of 2 s lasted 2.65 s at 75 ticks a second.
    /// </summary>
    [TestCase(1.0)]
    [TestCase(0.65)]
    [TestCase(0.2)]
    public void A_phase_lasts_its_seconds_however_slowly_the_loop_ticks(double delivered)
    {
        double dt = 1 / (Hz * delivered), t = 1;
        bool Late()
        {
            _service.TickedAt((long)(t * Clock.Current.Frequency));
            t += dt;
            return Tick();
        }
        _lookOn = _lookOff = Uncovered;
        double began = t;
        while (!_service.SectionStates[0].IsOn && t < 20) Late();
        Assert.That(t - began, Is.EqualTo(OnSeconds).Within(2 * dt), "on");
        _lookOn = _lookOff = Covered;
        began = t;
        while (_service.SectionStates[0].IsOn && t < 20) Late();
        Assert.That(t - began, Is.EqualTo(OffSeconds).Within(2 * dt), "off");
    }

    /// <summary>After a silence of the loop one tick that reads "off" does not switch the section off at once.</summary>
    [Test]
    public void One_tick_after_a_silence_is_no_whole_phase()
    {
        SectionOn();
        long f = Clock.Current.Frequency;
        _service.TickedAt(f);
        Tick();
        _lookOn = _lookOff = Covered;
        _service.TickedAt(6 * f);
        Tick();
        Assert.That(_service.SectionStates[0].IsOn, Is.True);
    }

    private void SectionOn()
    {
        _lookOn = _lookOff = Uncovered;
        for (int i = 0; i < (OnSeconds + 0.5) * Hz; i++) Tick();
        Assume.That(_service.SectionStates[0].IsOn, Is.True, "the section is on");
    }

    [Test]
    public void Asked_off_at_its_threshold_the_module_is_not_told_on_again_and_the_section_goes_off()
    {
        SectionOn();
        // Ahead is worked (the look-on point covered), and the look-off reading flickers at its threshold.
        _lookOn = Covered;
        var told = new List<bool>();
        for (int i = 0; i < 2 * OffSeconds * Hz; i++)
        {
            _lookOff = i % 7 == 6 ? new CoverageResult(0.98, true, false, 0.01) : Covered;
            told.Add(Tick());
        }

        Assert.Multiple(() =>
        {
            Assert.That(told.SkipWhile(on => on).Count(on => on), Is.Zero, "once asked off, the module is not told on again");
            Assert.That(_service.SectionStates[0].IsOn, Is.False, "the section goes off after its look-ahead off time");
        });
    }

    /// <summary>
    /// The same for an on request: beside a lap worked before, the ground ahead is worked but for a few cells of its ragged
    /// edge, and the reading at the look-on point flickers. Each tick that read "worked" took the request back: the valve
    /// was told on and off 47 times in ten seconds and never opened (field job P6), a quarter of all openings in J6.
    /// </summary>
    [Test]
    public void Asked_on_at_its_threshold_the_module_is_not_told_off_again_and_the_section_goes_on()
    {
        ConfigurationStore.Instance.Tool.MinCoverage = 100;
        _lookOn = _lookOff = Covered;
        for (int i = 0; i < Hz; i++) Tick();
        Assume.That(_service.SectionStates[0].IsOn, Is.False);
        var told = new List<bool>();
        for (int i = 0; i < OnSeconds * Hz; i++)
        {
            _lookOn = _lookOff = i % 7 == 6 ? Covered : new CoverageResult(0.95, true, false, 0.05);
            told.Add(Tick());
        }
        Assert.Multiple(() =>
        {
            Assert.That(told.FindAll(on => !on), Is.Empty, $"once asked on, the module is not told off again (tick {told.IndexOf(false)})");
            Assert.That(_service.SectionStates[0].IsOn, Is.True, "the section is on after its look-ahead on time");
        });
    }

    /// <summary>With nothing left to work ahead (another machine was there, the tractor turned away) it ends at once.</summary>
    [Test]
    public void An_on_request_ends_when_no_ground_to_work_is_left_ahead()
    {
        _lookOn = _lookOff = Uncovered;
        for (int i = 0; i < 0.5 * Hz; i++) Assert.That(Tick(), Is.True);
        _lookOn = _lookOff = Covered;
        Assert.That(Tick(), Is.True, "what was seen still lies ahead");
        _coverage.GetSegmentCoverage(default, default, default, default).ReturnsForAnyArgs(Covered);
        Assert.That(Tick(), Is.False);
        Assert.That(_service.SectionStates[0].SectionOnRequest, Is.False);
    }

    /// <summary>A spot shorter than the valve could follow: no request for it, the valve is left alone.</summary>
    [Test]
    public void A_spot_no_valve_could_follow_opens_none()
    {
        // Worked again 0.15 s beyond the look-on point (at 2.5 m/s).
        _coverage.GetSegmentCoverage(default, default, default, default).ReturnsForAnyArgs(Covered);
        _lookOff = Covered;
        for (int i = 0; i < 3 * Hz; i++)
        {
            _lookOn = i % 100 < 10 ? Uncovered : Covered;
            Assert.That(Tick(), Is.False, $"tick {i}");
        }
        // Unworked ground that goes on: asked on with the first tick that sees it.
        _coverage.GetSegmentCoverage(default, default, default, default).ReturnsForAnyArgs(Uncovered);
        _lookOn = Uncovered;
        Assert.That(Tick(), Is.True);
    }

    /// <summary>Never held against the field's edge: with the look-on point beyond it the request ends at once.</summary>
    [Test]
    public void An_on_request_ends_where_the_field_ends()
    {
        ConfigurationStore.Instance.Tool.IsSectionOffWhenOut = true;
        _lookOn = _lookOff = Covered;
        _n = 990;
        for (int i = 0; i < 0.5 * Hz; i++) Tick();
        _lookOn = Uncovered;
        Assert.That(Tick(), Is.True, "asked on, 7.5 m before the fence");
        while (_n < 997.5 + 0.1) Tick();
        Assert.That(Tick(), Is.False, "the look-on point is over the fence");
    }

    [Test]
    public void An_off_request_ends_when_the_section_should_be_on_again()
    {
        SectionOn();
        _lookOn = _lookOff = Covered;
        for (int i = 0; i < OffSeconds * Hz / 2; i++) Tick();
        Assume.That(Tick(), Is.False, "asked off");

        // Unworked ground ahead again, before the off phase ended (a short worked patch): it stays on.
        _lookOn = _lookOff = Uncovered;
        Assert.That(Tick(), Is.True, "told on again at once");
        for (int i = 0; i < 2 * OffSeconds * Hz; i++) Tick();
        Assert.That(_service.SectionStates[0].IsOn, Is.True, "and it stays on");
    }
}
