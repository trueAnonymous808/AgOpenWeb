// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// The place jumps back along the way the tractor drives: at the start (the program stands where the tractor was last left, the
/// first fixes come from where it is now), or later when the receiver changes its solution. A direction taken across that jump
/// turned the tractor round: driving forwards was reversing from then on, and no section came on.
/// Real GPS cycle, real heading fusion, one antenna.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore and Clock are singletons.
public class PlaceJumpHeadingTests
{
    private const double Lat0 = 43.7128, Lon0 = -74.006;
    private const double MetresPerDegLat = 111_132.0;

    private TestClock _clock = null!;
    private GpsService _gps = null!;
    private GpsPipelineService _pipeline = null!;
    private List<GpsCycleResult> _results = null!;
    private PositionEstimator _estimator = null!;

    [SetUp]
    public void SetUp()
    {
        Clock.Set(_clock = new TestClock());
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Tool.Width = 6;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 600);
        config.Connections.IsDualGps = false;

        _gps = new GpsService();
        _gps.Start();
        var toolPosition = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var sectionControl = new SectionControlService(toolPosition, coverage, config);
        var autoSteer = new AutoSteerService(new TrackGuidanceService(),
            Substitute.For<IUdpCommunicationService>(), _gps, config);

        _pipeline = new GpsPipelineService(
            _gps, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
            new GpsHeadingFusionService(config),
            NullLogger<GpsPipelineService>.Instance,
            config,
            _estimator = new PositionEstimator());
        _pipeline.SetLocalPlane(new LocalPlane(new Wgs84(Lat0, Lon0), new SharedFieldProperties()));
        _pipeline.SynchronousMode = true;
        _pipeline.Start();
        _results = new List<GpsCycleResult>();
        _pipeline.CycleCompleted += r => _results.Add(r);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _gps.Stop();
        Clock.Reset();
    }

    private GpsCycleResult Fix(double north, double speedMs, bool dual = false, int ms = 100, bool imu = false)
    {
        _clock.AdvanceMs(ms);
        _gps.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position { Latitude = Lat0 + north / MetresPerDegLat, Longitude = Lon0, Heading = 0, Speed = speedMs },
            FixQuality = 4,
            IsValid = true,
            HasDualHeading = dual,
            ImuValid = imu,
        });
        return _results.Last();
    }

    [Test]
    public void The_first_fixes_far_from_where_it_was_left_do_not_turn_the_tractor_round([Values(-10.0, -3.0, 10.0)] double jump)
    {
        Fix(0, 0);
        GpsCycleResult r = null!;
        for (int i = 0; i < 100; i++) r = Fix(jump + i * 0.222, 2.22);

        Assert.That(r.IsReverse, Is.False);
        Assert.That(System.Math.Cos(r.Heading * System.Math.PI / 180), Is.GreaterThan(0.99), $"heading {r.Heading}");
    }

    [Test]
    public void A_jump_along_the_way_while_driving_is_no_reversing([Values(-3.0, -1.2, 3.0)] double jump)
    {
        double n = 0;
        for (int i = 0; i < 60; i++) Fix(n += 0.222, 2.22);
        n += jump;
        var wrong = new List<string>();
        for (int i = 0; i < 100; i++)
        {
            var r = Fix(n += 0.222, 2.22);
            if (r.IsReverse || System.Math.Cos(r.Heading * System.Math.PI / 180) < 0.99) wrong.Add($"fix {i}: heading {r.Heading:F0}, reverse {r.IsReverse}");
        }

        Assert.That(wrong, Is.Empty);
    }

    /// <summary>Two antennas, the signal silent for a while and back further behind (the receiver's new solution). At
    /// 0.5 m or more between two fixes the place expected for a reversing tractor kept the forward travel out for good.</summary>
    [Test]
    public void After_a_silence_and_a_jump_back_two_antennas_do_not_stay_in_reverse(
        [Values(100, 200)] int ms, [Values(2.8, 5.56, 9.0)] double speed)
    {
        ConfigurationStore.Instance.Connections.IsDualGps = true;
        double n = 0, step = speed * ms / 1000;
        for (int i = 0; i < 60; i++) Fix(n += step, speed, true, ms);
        _clock.AdvanceMs(1500);
        n -= 35;
        var wrong = new List<int>();
        for (int i = 0; i < 60; i++) if (Fix(n += step, speed, true, ms).IsReverse) wrong.Add(i);

        Assert.That(wrong, Is.Empty);
    }

    /// <summary>Between two fixes the control loop and the screen go on from the last one: the way the tractor moves.</summary>
    [Test]
    public void Between_the_fixes_the_place_goes_on_backwards_while_reversing([Values] bool dual)
    {
        ConfigurationStore.Instance.Connections.IsDualGps = dual;
        double n = 0, worst = 0;
        for (int i = 0; i < 40; i++) Fix(n += 0.2, 2, dual, imu: !dual);
        int reversed = 0;
        for (int i = 0; i < 60; i++)
        {
            if (!Fix(n -= 0.15, 1.5, dual, imu: !dual).IsReverse) continue;
            reversed++;
            double next = _estimator.GetPose(Clock.Current.GetTimestamp() + Clock.Current.Frequency / 10).Position.Northing;
            worst = System.Math.Max(worst, System.Math.Abs(next - (n - 0.15)));
        }
        Assert.That(reversed, Is.GreaterThan(30), "the fixes read as reversing");
        Assert.That(worst, Is.LessThan(0.03), "metres from the next fix");
    }

    [Test]
    public void From_reversing_to_fast_forwards_is_seen_at_once_and_reversing_still_too([Values(100, 200)] int ms)
    {
        ConfigurationStore.Instance.Connections.IsDualGps = true;
        double n = 0;
        for (int i = 0; i < 30; i++) Fix(n += 0.2, 2, true, ms);
        GpsCycleResult r = null!;
        for (int i = 0; i < 40; i++) r = Fix(n -= 1.5 * ms / 1000, 1.5, true, ms);
        Assert.That(r.IsReverse, Is.True);

        // the messages of the slow start were lost
        for (int i = 0; i < 4; i++) r = Fix(n += 5.5 * ms / 1000, 5.5, true, ms);
        Assert.That(r.IsReverse, Is.False);
    }
}
