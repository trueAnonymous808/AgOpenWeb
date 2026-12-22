// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
using AgOpenWeb.Services.Profile;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>
/// The smart steering through the whole GPS cycle: a tractor (bicycle model, wheels that lag and turn at a limited speed)
/// driven by the angles the pipeline works out, on a straight line and on a curve, both ways.
/// </summary>
[TestFixture]
[NonParallelizable] // the clock and ConfigurationStore are singletons
public class SmartSteeringPipelineTests
{
    private const double Dt = 0.1, Wheelbase = 2.8, RateDegS = 25;
    private readonly Wgs84 _origin = new(47.0, 19.0);
    private TestClock _clock = null!;

    [SetUp] public void SetUp() => Clock.Set(_clock = new TestClock());
    [TearDown] public void TearDown() => Clock.Reset();

    private sealed class Run
    {
        public readonly List<double> Off = new(), Angle = new();
        public bool EverModel;
        public GpsCycleResult? Last;
        public ConfigurationStore Store = null!;
        public double WorstAfter(double s) => Off.Skip((int)(s / Dt)).Max(Math.Abs);
        public double OverTheLine => -Off.Min();
    }

    /// <summary>Drives; the off-line distance is measured to the line itself, right positive.</summary>
    private Run Drive(Action<ConfigurationStore> setup, TrackModel track, Vec3 start, double seconds, double kmh = 9,
        double sensorErrorDeg = 0, Func<double, double, double>? offLine = null, double headingErrorDeg = 0, double turnShare = 1)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var store = ConfigurationStore.Instance;
        store.Vehicle.AntennaPivot = store.Vehicle.AntennaOffset = store.Vehicle.AntennaHeight = 0;
        store.Vehicle.Wheelbase = Wheelbase;
        store.Vehicle.MaxSteerAngle = 40;
        store.Tool.Width = 6;
        store.NumSections = 1;
        store.Tool.SetSectionWidth(0, 600);
        store.Tool.Overlap = 0;
        setup(store);

        var gps = new GpsService();
        gps.Start();
        var tool = new ToolPositionService(store);
        var coverage = new CoverageMapService(store);
        double wheels = 0;
        var steer = Substitute.For<IAutoSteerService>();
        steer.LastSteerDataUtc.Returns(_ => DateTime.UtcNow);
        steer.LastSteerData.Returns(_ => new SteerModuleData(wheels + sensorErrorDeg, 0, 0, false, false, false, false, 0));
        var fusion = Substitute.For<IGpsHeadingFusionService>();
        fusion.FuseHeading(default, default, default, default, default, default, default).ReturnsForAnyArgs(ci => ci.ArgAt<double>(0));
        var pipeline = new GpsPipelineService(gps, tool, new TrackGuidanceService(), new SectionControlService(tool, coverage, store),
            coverage, steer, new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, new Geometry.PolygonOffsetService(), store),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, store),
                NullLogger<YouTurnStateMachine>.Instance, store),
            Substitute.For<IAudioService>(), new PipelineIntents(), fusion, NullLogger<GpsPipelineService>.Instance, store, new PositionEstimator());
        var plane = new LocalPlane(_origin, new SharedFieldProperties());
        pipeline.SetLocalPlane(plane);
        pipeline.SynchronousMode = true;
        pipeline.Start();
        GpsCycleResult? result = null;
        pipeline.CycleCompleted += r => result = r;
        pipeline.SetActiveTrack(track, passNumber: 0, nudgeOffset: 0);
        pipeline.SetAutoSteerEngaged(true);

        var run = new Run { Store = store };
        double e = start.Easting, n = start.Northing, h = start.Heading, v = kmh / 3.6;
        var sent = new Queue<double>(new[] { 0.0, 0.0 });   // 0.2 s dead time
        for (double t = 0; t < seconds; t += Dt)
        {
            _clock.AdvanceSeconds(Dt);
            var w = plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
            gps.UpdateGpsData(new GpsData
            {
                CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Heading = (h * 180 / Math.PI + headingErrorDeg + 360) % 360, Speed = v },
                FixQuality = 4,
                DifferentialAge = 1,
                IsValid = true,
                ImuValid = turnShare != 1,
                ImuHeading = (h * 180 / Math.PI + 360) % 360,
            });
            run.Last = result;
            double angle = result!.Guidance!.HasGuidance ? result.Guidance.SteerAngle : 0;
            run.EverModel |= pipeline.Guidance.Smart.LastByModel;
            run.Angle.Add(angle);
            run.Off.Add(offLine == null ? e : offLine(e, n));
            sent.Enqueue(angle - sensorErrorDeg);   // the module turns until its reading is the angle asked for
            double target = sent.Dequeue();
            wheels += Math.Clamp(target - wheels, -RateDegS * Dt, RateDegS * Dt);
            h += v * Math.Tan(wheels * turnShare * Math.PI / 180) / Wheelbase * Dt;
            e += v * Math.Sin(h) * Dt;
            n += v * Math.Cos(h) * Dt;
        }
        pipeline.Stop();
        gps.Stop();
        return run;
    }

    // pass 0 runs half a tool width right of the track: the tracks lie that much to the left, so the pass is where it is measured
    private const double Half = 3;
    private static TrackModel North() => new()
    {
        Name = "north", Type = AgOpenWeb.Models.Track.TrackType.ABLine,
        Points = new List<Vec3> { new(-Half, -500, 0), new(-Half, 500, 0) },
    };

    private const double Radius = 40;
    // a curve: 60 m straight north, then a bend to the right of 40 m radius
    private static TrackModel Bend()
    {
        var p = new List<Vec3>();
        for (double n = -60; n < 0; n += 2) p.Add(new Vec3(-Half, n, 0));
        for (double a = 0; a < Math.PI; a += 2 / Radius) p.Add(new Vec3(Radius - (Radius + Half) * Math.Cos(a), (Radius + Half) * Math.Sin(a), a));
        return new TrackModel { Name = "bend", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = p };
    }
    private static double OffBend(double e, double n) =>
        n < 0 ? e : Radius - Math.Sqrt((e - Radius) * (e - Radius) + n * n);

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    public void Comes_onto_the_line_and_holds_it_both_ways(SteerMethod method)
    {
        foreach (bool south in new[] { false, true })
        {
            double side = south ? -1 : 1;
            var run = Drive(s => s.SmartSteering.Method = method, North(), new Vec3(1.5 * side, south ? 300 : -300, south ? Math.PI : 0), 40,
                offLine: (e, _) => e * side);
            TestContext.Out.WriteLine($"{method} south={south}: over {run.OverTheLine:F3} m, after 25 s {run.WorstAfter(25):F3} m");
            Assert.That(run.EverModel, Is.True);
            Assert.That(run.OverTheLine, Is.LessThan(0.15));
            Assert.That(run.WorstAfter(25), Is.LessThan(0.03));
        }
    }

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Hybrid)]
    public void Follows_a_bend_better_than_pure_pursuit(SteerMethod method)
    {
        var start = new Vec3(0, -55, 0);
        var pp = Drive(_ => { }, Bend(), start, 60, offLine: OffBend);
        var run = Drive(s => s.SmartSteering.Method = method, Bend(), start, 60, offLine: OffBend);
        TestContext.Out.WriteLine($"{method}: {run.WorstAfter(5):F3} m, Pure Pursuit {pp.WorstAfter(5):F3} m");
        Assert.That(run.WorstAfter(5), Is.LessThan(pp.WorstAfter(5)));
        Assert.That(run.WorstAfter(5), Is.LessThan(0.15));
    }

    [Test]
    public void The_style_and_the_horizon_change_the_angles()
    {
        double Differs(Action<SmartSteeringConfig> a, Action<SmartSteeringConfig> b)
        {
            Run R(Action<SmartSteeringConfig> set) => Drive(s => { s.SmartSteering.Method = SteerMethod.Mpc; set(s.SmartSteering); },
                North(), new Vec3(1.5, -300, 0), 15);
            return R(a).Angle.Zip(R(b).Angle, (x, y) => Math.Abs(x - y)).Max();
        }
        double calm = Differs(c => c.Calm = 7, c => c.Calm = 1), horizon = Differs(c => c.HorizonS = 2, c => c.HorizonS = 5);
        TestContext.Out.WriteLine($"calm {calm:F2} deg, horizon {horizon:F2} deg");
        Assert.That(calm, Is.GreaterThan(0.3));
        Assert.That(horizon, Is.GreaterThan(0.1));
    }

    [Test]
    public void Lqr_settles_in_a_bend()
    {
        // the bend starts all at once: LQR does not plan ahead for the wheels' turning (the hybrid gives bends to MPC), so it
        // is off at the start of it (Pure Pursuit 6 cm here, LQR 11), then settles 2 to 3 cm off
        var run = Drive(s => s.SmartSteering.Method = SteerMethod.Lqr, Bend(), new Vec3(0, -55, 0), 60, offLine: OffBend);
        TestContext.Out.WriteLine($"entry {run.WorstAfter(5):F3} m, in the bend " + string.Join(" ", Enumerable.Range(20, 40).Select(s => run.Off[s * 10].ToString("F3"))));
        Assert.That(run.WorstAfter(5), Is.LessThan(0.15));
        Assert.That(run.WorstAfter(32), Is.LessThan(0.04));
    }

    [Test]
    public void The_adaptive_look_ahead_follows_a_bend_better()
    {
        var start = new Vec3(0, -55, 0);
        var pp = Drive(_ => { }, Bend(), start, 60, offLine: OffBend);
        var run = Drive(s => s.SmartSteering.AdaptiveLookAhead = true, Bend(), start, 60, offLine: OffBend);
        TestContext.Out.WriteLine($"adaptive {run.WorstAfter(5):F3} m, Pure Pursuit {pp.WorstAfter(5):F3} m");
        Assert.That(run.EverModel, Is.False);
        Assert.That(run.WorstAfter(5), Is.LessThan(pp.WorstAfter(5)));
    }

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    public void Learns_a_sensor_zero_that_is_off(SteerMethod method)
    {
        var run = Drive(s => s.SmartSteering.Method = method, North(), new Vec3(0.5, -900, 0), 120, sensorErrorDeg: 2);
        TestContext.Out.WriteLine($"{method}: learnt {run.Store.SmartSteering.Learnt}, last {run.WorstAfter(100):F3} m");
        Assert.That(run.Store.SmartSteering.Learnt.OffsetDeg, Is.EqualTo(-2).Within(0.3));
        Assert.That(run.WorstAfter(100), Is.LessThan(0.03));
    }

    [Test]
    public void Measures_the_steering_gear()
    {
        var run = Drive(s => s.SmartSteering.Method = SteerMethod.Lqr, Bend(), new Vec3(3, -55, 0.2), 60, offLine: OffBend);
        TestContext.Out.WriteLine(run.Store.SmartSteering.Learnt);
        Assert.That(run.Store.SmartSteering.Learnt.GearDelayS, Is.EqualTo(0.2).Within(0.15));
    }

    [Test]
    public void Switched_off_the_angles_are_pure_pursuits_own()
    {
        // calm 1 and a horizon alone switch nothing on
        var a = Drive(_ => { }, Bend(), new Vec3(1, -55, 0), 40, offLine: OffBend);
        var b = Drive(s => { s.SmartSteering.Calm = 1; s.SmartSteering.HorizonS = 5; s.SmartSteering.Learnt = new SteerLearnt(5, 0.6, 10, 10); },
            Bend(), new Vec3(1, -55, 0), 40, offLine: OffBend);
        Assert.That(b.Angle, Is.EqualTo(a.Angle));
        Assert.That(a.EverModel, Is.False);
    }

    [Test]
    public void Stanley_wins_over_the_method_chosen()
    {
        var a = Drive(s => s.Guidance.IsPurePursuit = false, North(), new Vec3(1, -300, 0), 20);
        var b = Drive(s => { s.Guidance.IsPurePursuit = false; s.SmartSteering.Method = SteerMethod.Mpc; s.SmartSteering.AdaptiveLookAhead = true; },
            North(), new Vec3(1, -300, 0), 20);
        Assert.That(b.EverModel, Is.False);
        Assert.That(b.Angle, Is.EqualTo(a.Angle));
    }

    [TestCase(SteerMethod.PurePursuit)]
    [TestCase(SteerMethod.Hybrid)]
    public void Kept_to_the_middle_a_heading_that_is_off_no_longer_shifts_the_line(SteerMethod method)
    {
        foreach (bool south in new[] { false, true })
        {
            double side = south ? -1 : 1;
            Run Go(bool on) => Drive(s => { s.SmartSteering.Method = method; s.SmartSteering.LineCentre = on; }, North(),
                new Vec3(0, south ? 450 : -450, south ? Math.PI : 0), 300, headingErrorDeg: 1, offLine: (e, _) => e * side);
            var off = Go(false);
            var on = Go(true);
            TestContext.Out.WriteLine($"{method} south={south}: {off.WorstAfter(280):F3} m without, {on.WorstAfter(280):F3} m with, learnt {on.Store.SmartSteering.Learnt.CentreM:F3} m");
            Assert.That(off.WorstAfter(280), Is.GreaterThan(0.03), "nothing to learn");
            Assert.That(on.WorstAfter(280), Is.LessThan(off.WorstAfter(280) * 0.35));
            // what is told is the real distance, not the moved one
            Assert.That(on.Last!.Guidance!.CrossTrackError, Is.EqualTo(on.Off[^1]).Within(0.02));
            Assert.That(on.Last!.Steer!.OffLineM, Is.EqualTo(on.Off[^1]).Within(0.02));
        }
    }

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    public void Lost_turning_counted_in_a_bend_is_held_closer(SteerMethod method)
    {
        // soft ground: the tractor turns only as if its wheels stood at 60 % of their angle
        Run Go(bool on, string learnt) => Drive(s =>
        {
            s.SmartSteering.Method = method;
            s.SmartSteering.TurnShare = on;
            s.SmartSteering.Learnt = new SteerLearnt(TurnShare: learnt);
        }, Bend(), new Vec3(0, -55, 0), 60, offLine: OffBend, turnShare: 0.6);
        var off = Go(false, "");
        string learnt = "";
        for (int i = 0; i < 4; i++)
        {
            var lesson = Drive(s =>
            {
                s.SmartSteering.Method = method;
                s.SmartSteering.TurnShare = true;
                s.SmartSteering.Learnt = new SteerLearnt(TurnShare: learnt);
            }, Bend(), new Vec3(0, -55, 0), 125 + i, offLine: OffBend, turnShare: 0.6);
            learnt = lesson.Store.SmartSteering.Learnt.TurnShare;
        }
        var on = Go(true, learnt);
        TestContext.Out.WriteLine($"{method}: {off.WorstAfter(32):F3} m without, {on.WorstAfter(32):F3} m with; {learnt}");
        Assert.That(learnt, Is.Not.Empty);
        Assert.That(on.WorstAfter(32), Is.LessThan(off.WorstAfter(32)));
    }

    [Test]
    public void The_firm_hold_is_only_the_hybrids_and_only_lighter()
    {
        for (int calm = 1; calm <= 10; calm++)
        {
            double plain = LqrSteering.StyleWeight(calm, false, 0.3), firm = LqrSteering.StyleWeight(calm, true, 0.3);
            Assert.That(plain, Is.EqualTo(Math.Max(6, 10 * Math.Pow(2, (calm - 5) * 0.4))).Within(1e-12));
            Assert.That(firm, Is.InRange(2.5, plain));
        }
        Assert.That(LqrSteering.StyleWeight(5, true, 1), Is.GreaterThanOrEqualTo(8));
        var held = Drive(s => { s.SmartSteering.Method = SteerMethod.Hybrid; s.SmartSteering.FirmHold = true; }, North(), new Vec3(1.5, -300, 0), 40);
        Assert.That(held.OverTheLine, Is.LessThan(0.15));
        Assert.That(held.WorstAfter(25), Is.LessThan(0.03));

        // pushed a few centimetres off the line it was holding, it is back on it sooner; alone, LQR is not touched by it
        double Back(SteerMethod method, bool firm)
        {
            var run = Drive(s => { s.SmartSteering.Method = method; s.SmartSteering.FirmHold = firm; }, North(), new Vec3(0.08, -300, 0), 12);
            return run.Off.Sum(o => Math.Abs(o));
        }
        double plainHold = Back(SteerMethod.Hybrid, false), firmHold = Back(SteerMethod.Hybrid, true);
        TestContext.Out.WriteLine($"off the line in all: {plainHold:F3} m plain, {firmHold:F3} m firm");
        Assert.That(firmHold, Is.LessThan(plainHold * 0.95));
        Assert.That(Back(SteerMethod.Lqr, true), Is.EqualTo(Back(SteerMethod.Lqr, false)));
    }

    [Test]
    public void The_new_switches_and_figures_are_kept_with_the_vehicle()
    {
        string dir = Path.Combine(Path.GetTempPath(), "agow-smart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new ConfigurationStore();
            var s = store.SmartSteering;
            s.AutoTune = s.LineCentre = s.TurnShare = s.FirmHold = s.ImuHeadingLead = s.TractorCheck = s.BaseWatch = true;
            s.TuneBaseline = "1;2;3";
            VehicleProfileJsonService.Save(dir, "Fendt", store);
            string path = Path.Combine(dir, "Fendt.json"), shares = new TurnShare().Save();
            Assert.That(VehicleProfileJsonService.SaveLearnt(path, new SteerLearnt(CentreM: 0.04, TurnShare: shares), "2026-12-20=5"), Is.True);
            Assert.That(VehicleProfileJsonService.SaveLearnt(path, new SteerLearnt(CentreM: 0.04, TurnShare: shares), "2026-12-20=5"), Is.False);

            var back = new ConfigurationStore();
            Assert.That(VehicleProfileJsonService.Load(dir, "Fendt", back), Is.True);
            var r = back.SmartSteering;
            Assert.That(r.AutoTune && r.LineCentre && r.TurnShare && r.FirmHold && r.ImuHeadingLead && r.TractorCheck && r.BaseWatch, Is.True);
            Assert.That((r.TuneBaseline, r.ZeroHistory, r.Learnt.CentreM, r.Learnt.TurnShare), Is.EqualTo(("1;2;3", "2026-12-20=5", 0.04, shares)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void The_profile_keeps_the_settings_and_what_was_learnt()
    {
        string dir = Path.Combine(Path.GetTempPath(), "agow-smart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new ConfigurationStore();
            var s = store.SmartSteering;
            s.Method = SteerMethod.Hybrid; s.Calm = 3; s.HorizonS = 4;
            s.AdaptiveLookAhead = s.CalmSteering = s.PlayCompensation = s.FixSmoothing = true;
            s.Learnt = new SteerLearnt(1.5, 0.3, 20, 18);
            VehicleProfileJsonService.Save(dir, "Fendt", store);

            // the keeper writes the learnt figures only: a setting changed and not saved stays unsaved
            string path = Path.Combine(dir, "Fendt.json");
            Assert.That(VehicleProfileJsonService.SaveLearnt(path, new SteerLearnt(-2, 0.4, 21, 19)), Is.True);
            Assert.That(VehicleProfileJsonService.SaveLearnt(path, new SteerLearnt(-2, 0.4, 21, 19)), Is.False);

            var back = new ConfigurationStore();
            Assert.That(VehicleProfileJsonService.Load(dir, "Fendt", back), Is.True);
            var r = back.SmartSteering;
            Assert.That((r.Method, r.Calm, r.HorizonS), Is.EqualTo((SteerMethod.Hybrid, 3, 4.0)));
            Assert.That(r.AdaptiveLookAhead && r.CalmSteering && r.PlayCompensation && r.FixSmoothing, Is.True);
            Assert.That(r.Learnt, Is.EqualTo(new SteerLearnt(-2, 0.4, 21, 19)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void An_rtk_step_comes_in_smoothly_and_only_when_switched_on()
    {
        double Biggest(bool on)
        {
            var fix = new FixSmoothing();
            double last = 0, biggest = 0;
            for (int i = 0; i < 200; i++)
            {
                _clock.AdvanceSeconds(Dt);
                bool floating = i is > 50 and < 100;
                double e = floating ? 0.4 : 0, n = i * 0.25;
                fix.Apply(on, false, floating ? 5 : 4, 1, 2.5, 0, ref e, ref n);
                if (i > 0) biggest = Math.Max(biggest, Math.Abs(e - last));
                if (i == 30) Assert.That(fix.GoodData, Is.True);
                if (i == 60) Assert.That(fix.GoodData, Is.False);
                last = e;
            }
            Assert.That(last, Is.EqualTo(0).Within(0.02));
            return biggest;
        }
        Assert.That(Biggest(false), Is.EqualTo(0.4).Within(1e-9));
        Assert.That(Biggest(true), Is.LessThan(0.1));
    }

    [Test]
    public void The_dead_zone_shrinks_with_the_square_of_the_speed()
    {
        Assert.That(DeadZoneBySpeed.Factor(8), Is.EqualTo(1));
        Assert.That(DeadZoneBySpeed.Factor(20), Is.EqualTo(0.25).Within(1e-9));
    }
}
