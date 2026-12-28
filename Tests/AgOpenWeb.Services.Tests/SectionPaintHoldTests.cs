// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// While the machine module is not answering, nothing is painted (MODULE-LOST-SILENT, Machine
/// Module harness K4, 20 Nov 2026: 495 m² painted in a 30 s Wi-Fi drop with the valves shut).
/// The sections keep their state and their bits, so the valves work again the moment the
/// module hears them, and painting resumes with them.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class SectionPaintHoldTests
{
    private ICoverageMapService _coverage = null!;
    private SectionControlService _sections = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.NumSections = 2;
        config.Tool.SetSectionWidth(0, 300);
        config.Tool.SetSectionWidth(1, 300);
        config.Tool.LookAheadOnSetting = 0;
        config.Tool.LookAheadOffSetting = 0;
        _coverage = Substitute.For<ICoverageMapService>();
        _sections = new SectionControlService(Substitute.For<IToolPositionService>(), _coverage, config);
        _sections.SetAllSections(SectionButtonState.On);
    }

    private int _n;
    private void Drive(int ticks)
    {
        for (int i = 0; i < ticks; i++)
            _sections.Update(new Vec3(0, _n++ * 0.3, 0), 0, 0, 3.0);
    }

    private int Painted()
    {
        int n = _coverage.ReceivedCalls().Count(c => c.GetMethodInfo().Name == nameof(ICoverageMapService.AddCoveragePoint));
        _coverage.ClearReceivedCalls();
        return n;
    }

    [Test]
    public void Held_NothingIsPainted_TheSectionsStayOn_AndPaintingResumesWhenReleased()
    {
        Drive(10);
        Assume.That(Painted(), Is.GreaterThan(0), "painting while the module answers");

        _sections.HoldPainting = true;
        Drive(30);

        _coverage.Received().StopMapping(0);   // the strips end
        _coverage.Received().StopMapping(1);
        Assert.That(Painted(), Is.Zero, "the module is not answering: its valves are shut");
        Assert.That(_sections.SectionStates.Take(2).All(s => s.IsOn), Is.True, "the sections keep their state");
        Assert.That(_sections.GetSectionBits(), Is.Not.Zero, "their bits still go to the module");

        _sections.HoldPainting = false;
        Drive(10);
        Assert.That(Painted(), Is.GreaterThan(0), "the module answers again: painting resumes");
    }

    private int[] PaintedSections()
    {
        var n = _coverage.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(ICoverageMapService.AddCoveragePoint))
            .Select(c => (int)c.GetArguments()[0]!).Distinct().OrderBy(i => i).ToArray();
        _coverage.ClearReceivedCalls();
        return n;
    }

    // An ISOBUS implement's own word (IsobusPainting) against the program's sections.
    [Test]
    public void A_section_painted_as_reported_follows_the_implement_and_the_others_themselves()
    {
        Drive(10);
        Assume.That(PaintedSections(), Is.EqualTo(new[] { 0, 1 }));
        ulong bits = _sections.GetSectionBits64();

        _sections.PaintAsReported = new ImplementSections(0b01, 0b00);   // the first is shut
        Drive(5); PaintedSections(); Drive(10);
        Assert.That(PaintedSections(), Is.EqualTo(new[] { 1 }));
        Assert.That(_sections.GetSectionBits64(), Is.EqualTo(bits), "what goes to the valves stays");

        _sections.SetAllSections(SectionButtonState.Off);
        _sections.PaintAsReported = new ImplementSections(0b11, 0b10);   // worked at its own terminal: the second is open
        Drive(5); PaintedSections(); Drive(10);
        Assert.That(PaintedSections(), Is.EqualTo(new[] { 1 }), "open, though the program has it off");
        Assert.That(_sections.GetSectionBits64(), Is.Zero);

        _sections.HoldPainting = true;
        Drive(5); PaintedSections(); Drive(10);
        Assert.That(PaintedSections(), Is.Empty, "held: nothing");

        _sections.HoldPainting = false;
        _sections.PaintAsReported = null;
        Drive(5); PaintedSections(); Drive(10);
        Assert.That(PaintedSections(), Is.Empty, "by the program's own again: off");
    }

    [Test]
    public void Standing_or_slow_an_automatic_section_that_the_implement_has_open_goes_on_being_painted()
    {
        _sections.SetAllSections(SectionButtonState.Auto);
        ConfigurationStore.Instance.Tool.SlowSpeedCutoff = 20;   // the program shuts them
        _sections.PaintAsReported = new ImplementSections(0b11, 0b11);
        Drive(20);
        Assert.That(PaintedSections(), Is.EqualTo(new[] { 0, 1 }));
    }
}
