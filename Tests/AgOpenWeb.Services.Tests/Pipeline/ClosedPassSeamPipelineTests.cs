// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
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
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// AutoSteer at the seam of a boundary curve's lap, through the whole cycle. The lap ran
/// on 0.2 m past its seam and back (<see cref="CurveProcessing.CreateOffsetCurveWithInfo"/>), so a
/// tractor engaged a little off the line there was steered to a goal behind it and turned round.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class ClosedPassSeamPipelineTests
{
    private const double Wheelbase = 2.5;
    private const double SpeedKmh = 8;

    private readonly Wgs84 _origin = new(43.7128, -74.006);
    private LocalPlane _plane = null!;
    private GpsService _gpsService = null!;
    private GpsPipelineService _pipeline = null!;
    private List<GpsCycleResult> _results = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Vehicle.Wheelbase = Wheelbase;
        config.Tool.Width = 8;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 800);
        config.Tool.Overlap = 0;
        config.Tool.IsToolFrontFixed = false;
        config.Tool.IsToolRearFixed = true;
        config.Tool.IsToolTrailing = false;
        config.Tool.IsToolTBT = false;
        // A fixed tool's working point -1.5 m from the rear axle: the tractor's hitch there, the tool on it (#547).
        config.Vehicle.ThreePointHitchLength = config.Vehicle.FrontHitchLength = System.Math.Abs(-1.5);
        config.Tool.WorkingPointFromHitch = 0;
        config.Guidance.UTurnRadius = 8;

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
        _pipeline = new GpsPipelineService(
            _gpsService, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    new Geometry.PolygonOffsetService(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
            headingFusion,
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());

        _plane = new LocalPlane(_origin, new SharedFieldProperties());
        _pipeline.SetLocalPlane(_plane);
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

    // A round field of 30 m radius, its fence clockwise from the west point (the seam): the boundary
    // curve's first lap (pass 0) runs 4 m in, round a 26 m circle; at the seam it heads north.
    private const double FieldRadius = 30;
    private const double LapRadius = 26;

    private void Open()
    {
        const int n = 120;
        var fence = Enumerable.Range(0, n).Select(i =>
        {
            double a = 2 * Math.PI * i / n;
            return new Vec3(-FieldRadius * Math.Cos(a), FieldRadius * Math.Sin(a), 0);
        }).ToList();
        _pipeline.SetBoundary(new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
                IsHard = true,
            },
        });
        _pipeline.SetActiveTrack(new Models.Track.Track
        {
            Name = "Boundary Curve",
            Points = CurveProcessing.DensifyLoop(fence),
            Type = Models.Track.TrackType.Curve,
            IsClosed = true,
        }, passNumber: 0, nudgeOffset: 0);
        _pipeline.SetAutoSteerEngaged(true);
    }

    private GpsCycleResult Cycle(double e, double n, double headingRad)
    {
        var w = _plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
        _gpsService.UpdateGpsData(new GpsData
        {
            CurrentPosition = new Position
            {
                Latitude = w.Latitude, Longitude = w.Longitude,
                Heading = headingRad * 180.0 / Math.PI, Speed = SpeedKmh / 3.6, // m/s
            },
            FixQuality = 4,
            IsValid = true,
        });
        return _results[^1];
    }

    // Driven by hand round a three-cornered field, 0.8 m outside the lap 6 m in (4 m passes), with another lap shown at first: the
    // lap the tractor is on is shown, in the corners too, so that AutoSteer switched on there takes that one. The point ahead that
    // picks the pass is nearer the next side there and picked another lap: the tractor swung out to it, a width away.
    // Steered off it on a straight side, the next one in is shown.
    [Test]
    public void The_lap_shown_is_the_one_driven_through_the_corners()
    {
        var config = ConfigurationStore.Instance;
        config.Tool.Width = 4;
        config.Tool.SetSectionWidth(0, 400);
        config.AutoSteer.NextGuidanceTime = 1.5;
        var fence = new List<Vec3> { new(-80, -80, 0), new(-80, 80, 0), new(80, -80, 0) };
        _pipeline.SetBoundary(new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
        });
        var points = CurveProcessing.DensifyLoop(fence);
        _pipeline.SetActiveTrack(new Models.Track.Track
        {
            Name = "Boundary Curve", Points = points, Type = Models.Track.TrackType.Curve, IsClosed = true,
        }, passNumber: 0, nudgeOffset: 0);
        var lap = CurveProcessing.ResampleUniform(CurveProcessing.CurvePass(points, 6, closed: true, config.PassCornerRadius(lap: true)).Points, 0.25);
        var clock = new TestClock();
        Clock.Set(clock);
        try
        {
            int Shown(double e, double n, double h) { clock.AdvanceMs(100); return Cycle(e, n, h).Guidance!.HowManyPathsAway; }
            var other = new List<string>();
            for (int i = 0; i + 1 < lap.Count; i++)
            {
                double way = Math.Atan2(lap[i + 1].Easting - lap[i].Easting, lap[i + 1].Northing - lap[i].Northing);
                int pass = Shown(lap[i].Easting - 0.8 * Math.Cos(way), lap[i].Northing + 0.8 * Math.Sin(way), way);
                if (pass != 1) other.Add($"{pass} at ({lap[i].Easting:F0},{lap[i].Northing:F0})");
            }
            Assert.That(other, Is.Empty, $"{other.Count} of {lap.Count} fixes on another lap");

            double h = 35 * Math.PI / 180, e = -74;
            int last = 1;
            for (int i = 0; i < 20; i++, e += 0.25 * Math.Sin(h)) last = Shown(e, -20 + 0.25 * i * Math.Cos(h), h);
            Assert.That(last, Is.EqualTo(2), "steered off it, the next lap in");
        }
        finally { Clock.Reset(); }
    }

    // A square field: the lap goes into its corners as far as the tractor can be steered round them, not only as far as its
    // U-turns are wide (8 m), and the U-turn planner has the same lap. With the implement on a drawbar they are 8 m wide.
    [TestCase(false)]
    [TestCase(true)]
    public void A_lap_goes_into_the_corners_as_far_as_the_rig_can_turn(bool drawn)
    {
        var config = ConfigurationStore.Instance;
        config.Vehicle.MaxSteerAngle = 35;
        config.Tool.IsToolRearFixed = !drawn;
        config.Tool.IsToolTrailing = drawn;
        var fence = new List<Vec3> { new(-60, -60, 0), new(-60, 60, 0), new(60, 60, 0), new(60, -60, 0) };
        var boundary = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
        };
        var track = new Models.Track.Track
        {
            Name = "Boundary Curve", Points = CurveProcessing.DensifyLoop(fence), Type = Models.Track.TrackType.Curve, IsClosed = true,
        };
        _pipeline.SetBoundary(boundary);
        _pipeline.SetActiveTrack(track, passNumber: 0, nudgeOffset: 0);
        _pipeline.SetAutoSteerEngaged(true);

        var lap = Cycle(-56, 0, 0).Guidance!.DisplayTrack!.Points;

        // The lap 4 m in, its corner at (-56, 56). A round corner of radius r misses it by r (√2 - 1).
        double missed = lap.Min(p => Math.Sqrt((p.Easting + 56) * (p.Easting + 56) + (p.Northing - 56) * (p.Northing - 56)));
        double radius = missed / (Math.Sqrt(2) - 1);
        TestContext.Out.WriteLine($"the corner missed by {missed:F2} m, as round as {radius:F1} m");
        Assert.That(config.PassCornerRadius(lap: true), Is.EqualTo(drawn ? 8 : 5.36).Within(0.01));
        Assert.That(radius, Is.EqualTo(config.PassCornerRadius(lap: true)).Within(1.5));

        var planned = TurnPlanner.Make(PlannerInputsFromApp.Build(boundary, track, 0, config, null)!);
        Assert.That(planned.Stretches(0), Is.Not.Empty);
        Assert.That(PlannerInputsFromApp.Build(boundary, track, 0, config, null)!.Settings.CornerRadius, Is.EqualTo(config.PassCornerRadius(lap: true)));
    }

    // AutoSteer turned on with the tractor <paramref name="along"/> metres past the seam and
    // <paramref name="off"/> metres outside the lap (- inside), heading along it: it drives on round
    // the lap (40 m) and stays on it, never turning round.
    [Test]
    public void AutoSteer_engaged_at_the_seam_drives_on_round_the_lap(
        [Values(-3.0, -1.0, 0.0, 0.5, 2.0)] double along, [Values(-0.4, 0.4)] double off)
    {
        Open();
        double a0 = along / LapRadius, r0 = LapRadius + off;
        double e = -r0 * Math.Cos(a0), n = r0 * Math.Sin(a0), h = a0, step = SpeedKmh / 3.6 * 0.1;
        double worstHeading = 0, worstOff = 0;
        int cycles = (int)(40 / step);
        for (int i = 0; i < cycles; i++)
        {
            var r = Cycle(e, n, h);
            Assert.That(r.AutoSteerDisengagedThisCycle, Is.False, r.DisengageReason);
            double steer = r.Guidance!.SteerAngle * Math.PI / 180.0;
            h += step / Wheelbase * Math.Tan(steer);
            e += Math.Sin(h) * step;
            n += Math.Cos(h) * step;
            double a = Math.Atan2(n, -e); // where round the lap: its heading there is a
            worstHeading = Math.Max(worstHeading, Math.Abs(Math.IEEERemainder(h - a, 2 * Math.PI)) * 180 / Math.PI);
            worstOff = Math.Max(worstOff, Math.Abs(Math.Sqrt(e * e + n * n) - LapRadius));
        }
        double gone = Math.IEEERemainder(Math.Atan2(n, -e) - a0, 2 * Math.PI) * LapRadius;
        TestContext.Out.WriteLine($"driven {gone:F1} m round the lap, worst {worstHeading:F0}° off it, {worstOff:F2} m off it");
        Assert.Multiple(() =>
        {
            Assert.That(gone, Is.GreaterThan(35), "on round the lap");
            Assert.That(worstHeading, Is.LessThan(30), "never turned round");
            Assert.That(worstOff, Is.LessThan(1.0));
        });
    }
}
