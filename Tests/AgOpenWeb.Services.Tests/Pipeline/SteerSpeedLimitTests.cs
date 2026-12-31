// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Reflection;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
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
/// #106: Min / Max steer speed were read by nothing. Like AgOpenGPS: above max disengages at
/// once; below min for ~8 s disengages; neither applies on the simulator; 0 = off.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class SteerSpeedLimitTests
{
    private GpsService _gpsService = null!;
    private GpsPipelineService _pipeline = null!;
    private AutoSteerService _autoSteer = null!;
    private List<GpsCycleResult> _results = null!;
    private long _now;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Tool.Width = 6;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 600);

        _gpsService = new GpsService();
        _gpsService.Start();

        var toolPosition = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var sectionControl = new SectionControlService(toolPosition, coverage, config);
        var autoSteer = _autoSteer = new AutoSteerService(new TrackGuidanceService(),
            Substitute.For<IUdpCommunicationService>(), _gpsService, config);

        var headingFusion = Substitute.For<IGpsHeadingFusionService>();
        headingFusion.FuseHeading(Arg.Any<double>(), Arg.Any<double>(), Arg.Any<bool>(),
                Arg.Any<double>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<bool>())
            .Returns(ci => ci.ArgAt<double>(0));

        _pipeline = new GpsPipelineService(
            _gpsService, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
            headingFusion,
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());

        _pipeline.SetLocalPlane(new LocalPlane( new Wgs84(43.7128, -74.006), new SharedFieldProperties()));
        _pipeline.SynchronousMode = true;
        _pipeline.Start();

        _results = new List<GpsCycleResult>();
        _pipeline.CycleCompleted += r => _results.Add(r);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _gpsService.Stop();
    }

    private GpsCycleResult Last => _results[^1];

    private void Drive(double kmh)
    {
        _gpsService.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position { Latitude = 43.7128, Longitude = -74.006, Speed = kmh / 3.6 },
            FixQuality = 4,
            IsValid = true,
        });
    }

    private void Engage(double min, double max)
    {
        var a = ConfigurationStore.Instance.AutoSteer;
        a.MinSteerSpeed = min;
        a.MaxSteerSpeed = max;
        _now = 0;
        _pipeline.NowMs = () => _now;
        _pipeline.SetAutoSteerEngaged(true);
    }

    [Test]
    public void AboveMax_DisengagesImmediately()
    {
        Engage(min: 0, max: 15);

        Drive(10);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False);
        Drive(16);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.True);
        Assert.That(Last.DisengageReason, Does.Contain("maximum"));
    }

    // The module was told only once the host loop had applied the cycle's result: held up by a save, it left the module
    // steering up to a second after the limit had switched AutoSteer off.
    [Test]
    public void What_the_cycle_switches_off_is_off_in_the_next_pgn_without_the_host_loop()
    {
        _autoSteer.Start();
        _autoSteer.Engage();
        Engage(min: 0, max: 15);

        Drive(10);
        Assert.That(_autoSteer.IsEngaged, Is.True);
        Drive(16);
        Assert.That(_autoSteer.IsEngaged, Is.False);
        _autoSteer.Stop();
    }

    [Test]
    public void BelowMin_DisengagesOnlyAfterTheGracePeriod()
    {
        Engage(min: 3, max: 0);

        Drive(1);
        _now = 7000; Drive(1);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False, "engage at a standstill, then pull away");

        _now = 8100; Drive(1);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.True);
        Assert.That(Last.DisengageReason, Does.Contain("minimum"));
    }

    [Test]
    public void BelowMin_TimerResetsWhenSpeedRecovers()
    {
        Engage(min: 3, max: 0);

        Drive(1);
        _now = 6000; Drive(8);      // back above min
        _now = 7000; Drive(1);      // dips again — new grace period starts here
        _now = 12000; Drive(1);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False);
    }

    [Test]
    public void ContourWithoutAStrip_TurnsAutoSteerOff_WithTheReason()
    {
        // the last wheel angle used to be held until the guidance went stale a second later
        _pipeline.SetContourMode(true);
        Engage(min: 0, max: 0);

        Drive(8);
        Drive(8);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False, "one or two fixes without a strip are let through");
        Drive(8);
        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.True);
        Assert.That(Last.DisengageReason, Is.EqualTo(GpsPipelineService.NoContourReason));
    }

    /// <summary>
    /// The contour button, then AutoSteer right after it: the line beside the tractor was looked for only a metre on, and
    /// AutoSteer had gone off before that, "no contour strip to follow", next to the strip.
    /// </summary>
    [Test]
    public void ContourSwitchedOnBesideAStrip_AutoSteerStaysOn()
    {
        _pipeline.SetHasActiveField(true);
        var strip = new List<Vec3>();
        for (double n = -60; n <= 100; n += 1) strip.Add(new Vec3(6, n, 0));
        _pipeline.LoadContours(new[] { strip });
        Drive(8);   // the last metre begins here, the contour still off
        _pipeline.SetContourMode(true);
        Engage(min: 0, max: 0);
        for (int i = 0; i < 6; i++)
        {
            Drive(8);
            Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False, $"fix {i}: {Last.DisengageReason}");
        }
    }

    [Test]
    public void WhereThereIsNoPass_AutoSteerGoesOff_AfterASecond()
    {
        // inside a bend of 10 m radius with a 6 m tool the second pass is not there (AgOpenGPS: CNoLineWatch); the bend goes
        // round past 180 degrees, or the pass would be there further out, between the curve's run-ons as they part
        var points = Enumerable.Range(0, 75).Select(i => new Vec3(10 * Math.Sin(i * 0.05), 10 * Math.Cos(i * 0.05), 0)).ToList();
        var bend = new AgOpenWeb.Models.Track.Track { Name = "Bend", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = CurveProcessing.CalculateHeadings(points), IsVisible = true, IsActive = true };
        int pass = CurveProcessing.CreateOffsetCurve(bend.Points, 12).Count == 0 ? 2 : -2;
        var clock = new AgOpenWeb.Models.Timing.TestClock();
        var before = AgOpenWeb.Models.Timing.Clock.Current;
        try
        {
            AgOpenWeb.Models.Timing.Clock.Set(clock);
            _pipeline.SetActiveTrack(bend, pass, 0);
            Engage(min: 0, max: 0);
            for (int i = 0; i < 9; i++)
            {
                Drive(8);
                Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False, $"a line being built takes a moment ({i * 0.1:0.0} s)");
                clock.Advance(TimeSpan.FromMilliseconds(100));
            }
            clock.Advance(TimeSpan.FromMilliseconds(300));
            Drive(8);
            Assert.That(Last.AutoSteerDisengagedThisCycle, Is.True);
            Assert.That(Last.DisengageReason, Is.EqualTo(GpsPipelineService.NoLineReason));
        }
        finally { AgOpenWeb.Models.Timing.Clock.Set(before); }
    }

    [Test]
    public void Simulator_IsExempt_LikeAgOpenGps()
    {
        Engage(min: 0, max: 15);
        _pipeline.SetSimulatorEnabled(true);

        Drive(30);

        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False);
    }

    [Test]
    public void ZeroLimits_AreOff()
    {
        Engage(min: 0, max: 0);

        Drive(60);
        _now = 60000; Drive(0.1);

        Assert.That(Last.AutoSteerDisengagedThisCycle, Is.False);
    }
}
