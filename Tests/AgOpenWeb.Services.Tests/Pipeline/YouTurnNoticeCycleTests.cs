// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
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
/// A manual U-turn that is refused reaches the host as <see cref="GpsCycleResult.YouTurnNotice"/>,
/// on the cycle of the press only (bug report "manual U-turn does nothing", 2026-11-11: the
/// status message alone is not sent to the web client, so the press did nothing on the screen).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class YouTurnNoticeCycleTests
{
    private GpsService _gpsService = null!;
    private GpsPipelineService _pipeline = null!;
    private PipelineIntents _intents = null!;
    private List<GpsCycleResult> _results = null!;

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
        var autoSteer = new AutoSteerService(new TrackGuidanceService(),
            Substitute.For<IUdpCommunicationService>(), _gpsService, config);

        var headingFusion = Substitute.For<IGpsHeadingFusionService>();
        headingFusion.FuseHeading(Arg.Any<double>(), Arg.Any<double>(), Arg.Any<bool>(),
                Arg.Any<double>(), Arg.Any<double>(), Arg.Any<double>(), Arg.Any<bool>())
            .Returns(ci => ci.ArgAt<double>(0));

        _intents = new PipelineIntents();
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
            _intents,
            headingFusion,
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());

        _pipeline.SetLocalPlane(new LocalPlane(new Wgs84(43.7128, -74.006), new SharedFieldProperties()));
        _pipeline.SynchronousMode = true;
        _pipeline.Start();

        _results = new List<GpsCycleResult>();
        _pipeline.CycleCompleted += r => _results.Add(r);
    }

    [TearDown]
    public void TearDown()
    {
        Clock.Reset();
        _pipeline.Stop();
        _gpsService.Stop();
    }

    private static GpsData ValidFix() => new()
    {
        CurrentPosition = new Position { Latitude = 43.7128, Longitude = -74.006 },
        FixQuality = 4,
        IsValid = true,
    };

    [Test]
    public void ARefusedManualPress_IsANoticeOnThatCycleOnly()
    {
        _pipeline.SetActiveTrack(
            Models.Track.Track.FromABLine("AB", new Vec3(0, -100, 0), new Vec3(0, 100, 0)), passNumber: 0, nudgeOffset: 0);
        _gpsService.UpdateGpsData(ValidFix());
        Assert.That(_results[^1].YouTurnNotice, Is.Null, "nothing pressed");

        _intents.RequestManualYouTurn(turnLeft: true); // AutoSteer is off
        _gpsService.UpdateGpsData(ValidFix());
        Assert.That(_results[^1].YouTurnNotice, Does.Contain("autosteer"));

        _gpsService.UpdateGpsData(ValidFix());
        Assert.That(_results[^1].YouTurnNotice, Is.Null, "said once");
    }

    /// <summary>
    /// A played route has no track to show, and the line the warning looks along was taken from that: 15 m before a corner
    /// that takes the tractor over the fence nothing was said.
    /// </summary>
    [Test]
    public void ARoutesCornerThatLeadsOutOfTheField_IsToldBeforeIt()
    {
        var clock = new TestClock();
        Clock.Set(clock);
        BoundaryPolygon field = new() { Points = new List<BoundaryPoint> { new(-60, -60, 0), new(60, -60, 0), new(60, 40, 0), new(-60, 40, 0) } };
        _pipeline.SetBoundary(new Boundary { OuterBoundary = field });
        var route = new List<Vec3>();
        for (int n = -20; n < 39; n++) route.Add(new Vec3(0, n, 0));
        for (int e = 0; e < 50; e++) route.Add(new Vec3(e, 39, System.Math.PI / 2));   // 1 m inside the fence
        _pipeline.SetRecordedPathGuidance(null, route, 0);
        _pipeline.SetAutoSteerEngaged(true);
        var plane = new LocalPlane(new Wgs84(43.7128, -74.006), new SharedFieldProperties());

        string? said = null;
        double at = double.NaN;
        for (double n = 0; n < 39 && said == null; n += 0.5)
        {
            clock.AdvanceSeconds(0.5 / 4);
            var w = plane.ConvertGeoCoordToWgs84(new GeoCoord(n, 0));
            _gpsService.UpdateGpsData(new GpsData
            {
                CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Heading = 0, Speed = 4 },
                FixQuality = 4, IsValid = true,
            });
            (said, at) = (_results[^1].YouTurnNotice, n);
        }
        Assert.That(said, Does.Contain("leave the field"));
        Assert.That(at, Is.LessThan(34), "with metres left");
    }
}
