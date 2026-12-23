// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Navigation;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Navigation;

/// <summary>AutoSteer on a road route through the whole GPS cycle: the lane, a corner, and everything that must end it.</summary>
[TestFixture]
[NonParallelizable] // the clock and ConfigurationStore are singletons
public class RoadSteeringTests
{
    private const double Dt = 0.1, Wheelbase = 2.8;
    private TestClock _clock = null!;

    [SetUp] public void SetUp() => Clock.Set(_clock = new TestClock());
    [TearDown] public void TearDown() => Clock.Reset();

    private static readonly LocalPlane Plane = new(new Wgs84(47, 19), new SharedFieldProperties());

    /// <summary>A road 200 m north, then 200 m east.</summary>
    private static Route Road(RoadClass cls)
    {
        var route = new Route();
        foreach (var (e, n) in new[] { (0.0, 0.0), (0.0, 200.0), (200.0, 200.0) })
        {
            var w = Plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
            route.Points.Add(new NavPoint(w.Latitude, w.Longitude));
        }
        route.Legs.AddRange(new[] { cls, cls });
        route.Steps.Add(new RouteStep { Turn = Manoeuvre.Arrive, PointIndex = 2 });
        route.LengthM = 400;
        route.TimeS = 100;
        return route;
    }

    private sealed record Run(List<(double E, double N)> Way, List<double> Angles, string? Reason, RoadSteering Road, bool SteersAtEnd);

    private Run Drive(RoadClass cls, double seconds, double kmh = 10, Action<GpsData, double>? fix = null, Action<GpsPipelineService, double>? before = null,
        double startE = 0, bool reverse = false)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var store = ConfigurationStore.Instance;
        store.Vehicle.AntennaPivot = store.Vehicle.AntennaOffset = store.Vehicle.AntennaHeight = 0;
        store.Vehicle.Wheelbase = Wheelbase;
        store.Vehicle.MaxSteerAngle = 40;
        store.AutoSteer.MaxSteerSpeed = 25; // over the 15 km/h of the road
        var gps = new GpsService();
        gps.Start();
        var tool = new ToolPositionService(store);
        var coverage = new CoverageMapService(store);
        double wheels = 0, h = 0;
        var steer = Substitute.For<IAutoSteerService>();
        steer.LastSteerDataUtc.Returns(_ => DateTime.UtcNow);
        steer.LastSteerData.Returns(_ => new SteerModuleData(wheels, 0, 0, false, false, false, false, 0));
        var fusion = Substitute.For<IGpsHeadingFusionService>();
        fusion.FuseHeading(default, default, default, default, default, default, default).ReturnsForAnyArgs(ci => ci.ArgAt<double>(0));
        fusion.IsReverse.Returns(reverse);
        var pipeline = new GpsPipelineService(gps, tool, new TrackGuidanceService(), new SectionControlService(tool, coverage, store),
            coverage, steer, new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, new Geometry.PolygonOffsetService(), store),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, store),
                NullLogger<YouTurnStateMachine>.Instance, store),
            Substitute.For<IAudioService>(), new PipelineIntents(), fusion, NullLogger<GpsPipelineService>.Instance, store, new PositionEstimator());
        pipeline.SetLocalPlane(Plane);
        pipeline.SynchronousMode = true;
        pipeline.Start();
        GpsCycleResult? result = null;
        pipeline.CycleCompleted += r => result = r;
        var road = new RoadSteering(Road(cls), RouteSteer.LaneOffsetM, 0);
        pipeline.SetRoadSteering(road);
        pipeline.SetAutoSteerEngaged(true);

        double e = startE, n = 10, v = kmh / 3.6;
        string? reason = null;
        var way = new List<(double, double)>();
        var angles = new List<double>();
        for (double t = 0; t < seconds; t += Dt)
        {
            before?.Invoke(pipeline, t);
            _clock.AdvanceSeconds(Dt);
            var w = Plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
            var data = new GpsData
            {
                CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Heading = (h * 180 / Math.PI + 360) % 360, Speed = v },
                FixQuality = 4, DifferentialAge = 1, IsValid = true,
            };
            fix?.Invoke(data, t);
            fusion.GpsHeadingDeg.Returns((h * 180 / Math.PI + 360) % 360);
            gps.UpdateGpsData(data);
            if (result!.AutoSteerDisengagedThisCycle) reason ??= result.DisengageReason;
            double angle = result.Guidance is { HasGuidance: true } g ? g.SteerAngle : 0;
            way.Add((e, n));
            angles.Add(angle);
            wheels += Math.Clamp(angle - wheels, -25 * Dt, 25 * Dt);
            h += v * Math.Tan(wheels * Math.PI / 180) / Wheelbase * Dt;
            e += v * Math.Sin(h) * Dt;
            n += v * Math.Cos(h) * Dt;
        }
        bool steers = result!.Guidance is { HasGuidance: true };
        pipeline.Stop();
        gps.Stop();
        return new Run(way, angles, reason, road, steers);
    }

    [Test]
    public void It_drives_in_the_right_hand_lane_round_the_corner_and_lets_go_before_the_end()
    {
        var run = Drive(RoadClass.Residential, 160);
        foreach (var (e, n) in run.Way.Where(p => p.N is > 100 and < 160))
            Assert.That(e, Is.EqualTo(RouteSteer.LaneOffsetM).Within(0.15), $"in its lane at {n:F0} m");
        var after = run.Way.Where(p => p.E is > 60 and < 150).ToList();
        Assert.That(after, Is.Not.Empty, "it came round the corner");
        foreach (var (e, n) in after)
            Assert.That(n, Is.EqualTo(200 - RouteSteer.LaneOffsetM).Within(0.2), $"right of the road going east, at {e:F0} m");
        Assert.That(run.Reason, Is.EqualTo(OperatorText.Say("AutoSteer disengaged - almost at the destination").Wire));
        Assert.That(run.SteersAtEnd, Is.False);
    }

    [Test]
    public void On_a_field_track_it_keeps_to_the_middle()
    {
        var run = Drive(RoadClass.Track, 50, startE: 1);
        foreach (var (e, _) in run.Way.Where(p => p.N is > 100 and < 140)) Assert.That(e, Is.EqualTo(0).Within(0.15));
    }

    [Test]
    public void A_fix_that_is_no_RTK_ends_it_for_good()
    {
        var run = Drive(RoadClass.Track, 20, fix: (d, t) => { if (t is > 5 and < 6) d.FixQuality = 5; });
        Assert.That(run.Reason, Is.EqualTo(OperatorText.Say("AutoSteer disengaged - no RTK fix on the road").Wire));
        Assert.That(run.SteersAtEnd, Is.False, "RTK is back, but only the operator switches it on again");
        Assert.That(run.Road.Block, Is.EqualTo(SteerBlock.None), "and it could be");
    }

    [Test]
    public void Old_corrections_end_it()
    {
        var run = Drive(RoadClass.Track, 10, fix: (d, t) => { if (t > 5) d.DifferentialAge = 9; });
        Assert.That(run.Reason, Is.EqualTo(OperatorText.Say("AutoSteer disengaged - no RTK fix on the road").Wire));
    }

    [Test]
    public void Too_fast_it_does_not_steer()
    {
        var run = Drive(RoadClass.Track, 3, kmh: 18);
        Assert.That(run.Reason, Is.EqualTo(OperatorText.Say("AutoSteer disengaged - faster than 15 km/h on the road").Wire));
        Assert.That(run.Angles, Is.All.Zero);
    }

    [Test]
    public void Far_from_the_route_or_in_reverse_it_does_not_steer()
    {
        Assert.That(Drive(RoadClass.Track, 2, startE: 12).Reason, Is.EqualTo(OperatorText.Say("AutoSteer disengaged - too far from the route").Wire));
        Assert.That(Drive(RoadClass.Track, 2, reverse: true).Reason, Is.EqualTo(OperatorText.Say("AutoSteer disengaged - reversing on the route").Wire));
    }

    [Test]
    public void Without_the_operators_leave_there_is_nothing_to_steer_along()
    {
        var run = Drive(RoadClass.Track, 3, startE: 1, before: (p, t) => { if (t == 0) p.SetRoadSteering(null); });
        Assert.That(run.Angles, Is.All.Zero);
    }
}
