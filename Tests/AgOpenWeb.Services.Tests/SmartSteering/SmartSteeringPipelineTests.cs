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
        public readonly List<double> Off = new(), Angle = new(), ByMpc = new(), Told = new();   // Told: the distance off the line the program works out
        public bool EverModel;
        public double SlideMs;
        public GpsCycleResult? Last;
        public ConfigurationStore Store = null!;
        public double WorstAfter(double s) => Off.Skip((int)(s / Dt)).Max(Math.Abs);
        public double OverTheLine => -Off.Min();
    }

    /// <summary>Drives; the off-line distance is measured to the line itself, right positive.</summary>
    private Run Drive(Action<ConfigurationStore> setup, TrackModel track, Vec3 start, double seconds, double kmh = 9,
        double sensorErrorDeg = 0, Func<double, double, double>? offLine = null, double headingErrorDeg = 0, double turnShare = 1, Action<ConfigurationStore, double>? before = null,
        Action<GpsData, double>? fix = null, FieldLearning? field = null, Func<double, double>? pushMs = null, double rateDegS = RateDegS)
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
        steer.LastSteerData.Returns(_ => new SteerModuleData(wheels + sensorErrorDeg, 0, 0, false, false, false, false, 64));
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
        if (field != null) pipeline.Memory!.Field = new FieldMemory(field, plane);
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
            before?.Invoke(store, t);
            _clock.AdvanceSeconds(Dt);
            var w = plane.ConvertGeoCoordToWgs84(new GeoCoord(n, e));
            var data = new GpsData
            {
                CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Heading = (h * 180 / Math.PI + headingErrorDeg + 360) % 360, Speed = v },
                FixQuality = 4,
                DifferentialAge = 1,
                IsValid = true,
                ImuValid = turnShare != 1,
                ImuHeading = (h * 180 / Math.PI + 360) % 360,
            };
            fix?.Invoke(data, t);
            fusion.GpsHeadingDeg.Returns((h * 180 / Math.PI + 360) % 360);
            gps.UpdateGpsData(data);
            run.SlideMs = pipeline.Guidance.Smart.SlideMs;
            run.Last = result;
            double angle = result!.Guidance!.HasGuidance ? result.Guidance.SteerAngle : 0;
            run.Told.Add(result.Guidance.CrossTrackError);
            run.EverModel |= pipeline.Guidance.Smart.LastByModel;
            run.Angle.Add(angle);
            run.ByMpc.Add(pipeline.Guidance.Smart.MpcShare);
            run.Off.Add(offLine == null ? e : offLine(e, n));
            sent.Enqueue(angle - sensorErrorDeg);   // the module turns until its reading is the angle asked for
            double target = sent.Dequeue();
            wheels += Math.Clamp(target - wheels, -rateDegS * Dt, rateDegS * Dt);
            h += v * Math.Tan(wheels * turnShare * Math.PI / 180) / Wheelbase * Dt;
            e += v * Math.Sin(h) * Dt;
            n += v * Math.Cos(h) * Dt;
            e += (pushMs?.Invoke(n) ?? 0) * Dt;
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
    private static TrackModel Bend(double Radius = Radius)
    {
        var p = new List<Vec3>();
        for (double n = -60; n < 0; n += 2) p.Add(new Vec3(-Half, n, 0));
        for (double a = 0; a < Math.PI; a += 2 / Radius) p.Add(new Vec3(Radius - (Radius + Half) * Math.Cos(a), (Radius + Half) * Math.Sin(a), a));
        return new TrackModel { Name = "bend", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = p };
    }
    // bends of 25 m radius to the right and to the left in turn
    private static TrackModel Winding()
    {
        var p = new List<Vec3>();
        double e = -Half, n = -60, h = 0;
        for (int i = 0; i < 160; i++)
        {
            p.Add(new Vec3(e, n, h));
            if (i >= 10) h += (i - 10) / 12 % 2 == 0 ? 1 / 25.0 : -1 / 25.0;
            e += Math.Sin(h);
            n += Math.Cos(h);
        }
        return new TrackModel { Name = "winding", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = p };
    }
    /// <summary>
    /// MPC, given a kink, keeps the line until the kink is behind. Handed back a metre before it, with the wheels still being
    /// turned, iLQR asked for the opposite at once and the tractor ran 45 cm wide (simulated field work, 91074).
    /// </summary>
    [Test]
    public void A_kink_begun_by_MPC_is_finished_by_it()
    {
        const double turned = 15 * Math.PI / 180;
        var p = new List<Vec3>();
        for (double n = -60; n <= 0; n += 2) p.Add(new Vec3(-Half, n, 0));
        for (double s = 2; s < 80; s += 2) p.Add(new Vec3(-Half + Math.Sin(turned) * s, Math.Cos(turned) * s, turned));
        var norths = new List<double>();
        var run = Drive(s => s.SmartSteering.Method = SteerMethod.Auto,
            new TrackModel { Name = "kink", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = p }, new Vec3(0, -50, 0), 34,
            offLine: (_, n) => { norths.Add(n); return 0; });
        var byMpc = norths.Zip(run.ByMpc).Where(x => x.Second > 0.5).Select(x => x.First).ToList();
        Assert.That(byMpc, Is.Not.Empty, "the kink is seen");
        Assert.That(byMpc.Max(), Is.InRange(2.5, 15), "until it is behind, and no longer");
        Assert.That(norths.Zip(run.ByMpc).Where(x => x.First > byMpc.Min() && x.First < byMpc.Max()).All(x => x.Second > 0.5), Is.True, "without a break");
    }

    /// <summary>The inner passes of a wave bend sharper than a machine follows: there the automatic choice gives the line to MPC.</summary>
    [TestCase(SteerMethod.Auto, 40, 0)]
    [TestCase(SteerMethod.Auto, 12, 1)]
    [TestCase(SteerMethod.Ilqr, 12, 0)]
    public void Automatic_takes_MPC_in_a_kink(SteerMethod method, double radius, double byMpc)
    {
        var run = Drive(s => s.SmartSteering.Method = method, Bend(radius), new Vec3(0, -40, 0), 20,
            offLine: (e, n) => n < 0 ? e : radius - Math.Sqrt((e - radius) * (e - radius) + n * n));
        Assert.That(run.ByMpc.Skip(30).Take(20).Max(), Is.EqualTo(0), "on the straight before it");
        Assert.That(run.ByMpc.Skip(170).Average(), Is.EqualTo(byMpc).Within(0.05), "in the bend");
        Assert.That(run.WorstAfter(5), Is.LessThan(0.3));
    }

    // a line with bends (degrees, + right; radius; straight on after it) one after another, from 40 m of straight on
    private static List<Vec3> Corners(params (double Deg, double R, double Then)[] bends)
    {
        var line = new List<Vec3>();
        double e = 0, n = -60, h = 0;
        void Go(double way, double k)
        {
            for (double s = 0; s < way; s += 0.5)
            {
                line.Add(new Vec3(e, n, h));
                h += k * 0.25;
                (e, n) = (e + Math.Sin(h) * 0.5, n + Math.Cos(h) * 0.5);
                h += k * 0.25;
            }
        }
        Go(60, 0);
        foreach (var (deg, r, then) in bends) { Go(Math.Abs(deg) * Math.PI / 180 * r, Math.Sign(deg) / r); Go(then, 0); }
        return line;
    }

    /// <summary>
    /// From one bend straight into the other the wheels take seconds. Once iLQR's plan asked for more than the motor's full speed,
    /// it did not see any more what its angles did, and on some lines it went from stop to stop, 2.9 m out. Each on eight lines,
    /// half of them recorded with 2 cm of noise, at 5.7 to 10.6 km/h.
    /// </summary>
    [TestCase(SteerMethod.Ilqr, 20, 13, 40, 0.35)]
    [TestCase(SteerMethod.Ilqr, 25, 6, 40, 0.50)]
    public void From_one_bend_into_the_other_it_stays_near_the_line(SteerMethod method, double rateDegS, double radius, double deg, double mostM)
    {
        var bends = radius == 13 ? new[] { (-deg, radius, 0.0), (2 * deg, radius, 0.0), (-deg, radius, 40.0) }
            : radius == 6 ? new[] { (-deg, radius, 2.0), (65.0, 5.2, 40.0) } : new[] { (-deg, radius, 0.0), (deg, radius, 40.0) };
        var worst = new List<double>();
        for (int seed = 1; seed <= 8; seed++)
        {
            var rnd = new Random(seed);
            double kmh = 5 + seed * 0.7, noise = seed % 2 * 0.04;
            var line = Corners(bends);
            var points = line.Where((_, i) => (i + seed) % 2 == 0).Select(q => new Vec3(q.Easting - Half * Math.Cos(q.Heading) + (rnd.NextDouble() - 0.5) * noise,
                q.Northing + Half * Math.Sin(q.Heading) + (rnd.NextDouble() - 0.5) * noise, q.Heading)).ToList();
            var run = Drive(s =>
                {
                    s.SmartSteering.Method = method;
                    s.SmartSteering.Learnt = new SteerLearnt { GearDelayS = 0.2, GearRightDegS = rateDegS, GearLeftDegS = rateDegS, GearAnswerPerS = 8, MotorDelayS = 0.2, MotorAnswerPerS = 12 };
                }, new TrackModel { Name = "corners", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = points },
                new Vec3(0, -55, 0), ((line.Count - 1) * 0.5 - 25) / (kmh / 3.6), kmh, rateDegS: rateDegS);
            worst.Add(run.Told.Skip(30).Max(Math.Abs));
        }
        Assert.That(worst.Max(), Is.LessThan(mostM), string.Join(" ", worst.Select(w => w.ToString("F2"))));
    }

    // the fixes on which the angle asked for moved by more than half a degree a second
    private static int Moves(Run run)
    {
        int moves = 0;
        for (int i = 1; i < run.Angle.Count; i++) if (Math.Abs(run.Angle[i] - run.Angle[i - 1]) / Dt > 0.5) moves++;
        return moves;
    }
    private static double OffBend(double e, double n) =>
        n < 0 ? e : Radius - Math.Sqrt((e - Radius) * (e - Radius) + n * n);

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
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

    [TestCase(SteerMethod.PurePursuit)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
    public void A_trailed_implement_is_kept_on_the_bend(SteerMethod method)
    {
        const double Hitch = 1, Drawbar = 6;
        (double Implement, double Shown) Worst(bool on)
        {
            double lastE = double.NaN, lastN = 0, wheelsE = 0, wheelsN = 0;
            // the implement pulled along behind the hitch; its own distance from the line
            double Implement(double e, double n)
            {
                if (double.IsNaN(lastE)) (wheelsE, wheelsN) = (e, n - Hitch - Drawbar);
                else
                {
                    double way = Math.Atan2(e - lastE, n - lastN), hitchE = e - Hitch * Math.Sin(way), hitchN = n - Hitch * Math.Cos(way);
                    double de = hitchE - wheelsE, dn = hitchN - wheelsN, d = Math.Sqrt(de * de + dn * dn);
                    (wheelsE, wheelsN) = (hitchE - de / d * Drawbar, hitchN - dn / d * Drawbar);
                }
                (lastE, lastN) = (e, n);
                return OffBend(wheelsE, wheelsN);
            }
            var run = Drive(s =>
            {
                s.SmartSteering.Method = method;
                s.Tool.SetToolType("trailing");
                s.Tool.TrailingHitchLength = Drawbar;
                s.Tool.TrailingToolToPivotLength = 0;
                s.Vehicle.HitchLength = Hitch;
                s.Tool.KeepOnLine = on;
            }, Bend(), new Vec3(0, -55, 0), 58, offLine: Implement);
            return (run.WorstAfter(42), Math.Abs(run.Last!.Guidance!.CrossTrackError));
        }
        var off = Worst(false);
        var on = Worst(true);
        TestContext.Out.WriteLine($"{method}: implement off the bend {off.Implement:F3} m, kept on it {on.Implement:F3} m; shown {on.Shown:F3} m");
        Assert.That(off.Implement, Is.GreaterThan(0.3));
        Assert.That(on.Implement, Is.LessThan(off.Implement * 0.35));
        Assert.That(on.Shown, Is.LessThan(0.15), "beside the line on purpose is not shown as an error");
    }

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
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

    // this steering's dead time, as a vehicle that has worked knows it (planned with 0.5 s until then)
    private static void Measured(ConfigurationStore s) => s.SmartSteering.Learnt = s.SmartSteering.Learnt with { GearDelayS = 0.2 };

    [Test]
    public void The_adaptive_look_ahead_follows_a_bend_better()
    {
        var start = new Vec3(0, -55, 0);
        var pp = Drive(_ => { }, Bend(), start, 60, offLine: OffBend);
        var run = Drive(s => { s.SmartSteering.AdaptiveLookAhead = true; Measured(s); }, Bend(), start, 60, offLine: OffBend);
        TestContext.Out.WriteLine($"adaptive {run.WorstAfter(5):F3} m, Pure Pursuit {pp.WorstAfter(5):F3} m");
        Assert.That(run.EverModel, Is.False);
        Assert.That(run.WorstAfter(5), Is.LessThan(pp.WorstAfter(5)));
    }

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
    public void Learns_a_sensor_zero_that_is_off(SteerMethod method)
    {
        var run = Drive(s => s.SmartSteering.Method = method, North(), new Vec3(0.5, -900, 0), 120, sensorErrorDeg: 2);
        TestContext.Out.WriteLine($"{method}: learnt {run.Store.SmartSteering.Learnt}, last {run.WorstAfter(100):F3} m");
        Assert.That(run.Store.SmartSteering.Learnt.OffsetDeg, Is.EqualTo(-2).Within(0.3));
        Assert.That(run.WorstAfter(100), Is.LessThan(0.03));
    }

    [Test]
    public void A_new_sensor_scale_takes_the_learnt_straight_ahead_with_it()
    {
        // the module reads 2 degrees straight ahead; at twice the counts per degree the same wheels read 1
        double learnt = 0;
        var run = Drive(s => { s.SmartSteering.Method = SteerMethod.Mpc; s.AutoSteer.CountsPerDegree = 100; s.AutoSteer.NoteSentToModule(); },
            North(), new Vec3(0.5, -900, 0), 60, sensorErrorDeg: 2, before: (s, t) =>
            {
                if (s.AutoSteer.CountsPerDegree != 100 || t < 60 - 1.5 * Dt) return;
                learnt = s.SmartSteering.Learnt.OffsetDeg;
                s.AutoSteer.CountsPerDegree = 200;
                s.AutoSteer.NoteSentToModule();
            });
        Assert.That(learnt, Is.EqualTo(-2).Within(0.3));
        Assert.That(run.Store.SmartSteering.Learnt.OffsetDeg, Is.EqualTo(learnt / 2).Within(0.15));
    }

    [Test]
    public void Measures_the_steering_gear()
    {
        // (a winding line: in one even bend the wheels move for a few seconds only, too little to measure by)
        var run = Drive(s => s.SmartSteering.Method = SteerMethod.Lqr, Winding(), new Vec3(1, -55, 0), 60);
        TestContext.Out.WriteLine($"{run.Store.SmartSteering.Learnt}; moving on {Moves(run)} fixes, in the one bend on "
            + Moves(Drive(s => s.SmartSteering.Method = SteerMethod.Lqr, Bend(), new Vec3(3, -55, 0.2), 60, offLine: OffBend)));
        Assert.That(run.Store.SmartSteering.Learnt.GearDelayS, Is.EqualTo(0.2).Within(0.15));
    }

    [Test]
    public void Switched_off_the_angles_are_pure_pursuits_own()
    {
        // calm 1 and a horizon alone switch nothing on (the learnt offset and gear do serve Pure Pursuit)
        var a = Drive(_ => { }, Bend(), new Vec3(1, -55, 0), 40, offLine: OffBend);
        var b = Drive(s => { s.SmartSteering.Calm = 1; s.SmartSteering.HorizonS = 5; },
            Bend(), new Vec3(1, -55, 0), 40, offLine: OffBend);
        Assert.That(b.Angle, Is.EqualTo(a.Angle));
        Assert.That(a.EverModel, Is.False);
    }

    /// <summary>Wheels that turn at 8 degrees a second, engaged metres off: it swung from side to side without end.</summary>
    [TestCase(SteerMethod.PurePursuit, 3)]
    [TestCase(SteerMethod.PurePursuit, 6)]
    [TestCase(SteerMethod.Lqr, 3)]
    [TestCase(SteerMethod.Lqr, 6)]
    [TestCase(SteerMethod.Hybrid, 6)]
    public void Slow_wheels_come_onto_the_line_from_metres_off(SteerMethod method, double off)
    {
        var run = Drive(s => { s.SmartSteering.Method = method; s.SmartSteering.Learnt = new SteerLearnt(0, 0.4, 8, 8); },
            North(), new Vec3(off, -300, 0), 90, kmh: 10, rateDegS: 8);
        TestContext.Out.WriteLine($"{method} from {off} m: {run.OverTheLine:F2} m over the line, {run.WorstAfter(45):F3} m after 45 s");
        Assert.That(run.OverTheLine, Is.LessThan(0.5));
        Assert.That(run.WorstAfter(45), Is.LessThan(0.05));
    }

    /// <summary>A steering sensor whose middle is 2 degrees out: Pure Pursuit and Stanley ran 20 to 40 cm beside the line.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void A_sensor_zero_that_is_out_does_not_hold_it_beside_the_line_whoever_steers(bool stanley)
    {
        var run = Drive(s => s.Guidance.IsPurePursuit = !stanley, North(), new Vec3(0.5, -900, 0), 150, sensorErrorDeg: 2);
        TestContext.Out.WriteLine($"{run.WorstAfter(110):F3} m, learnt {run.Store.SmartSteering.Learnt.OffsetDeg:F2} deg");
        Assert.That(run.WorstAfter(110), Is.LessThan(0.05));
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

    /// <summary>What a recording of the drive needs to tell a weak motor from a slow steering.</summary>
    [Test]
    public void How_hard_the_motor_is_driven_goes_with_the_fix()
    {
        var on = Drive(_ => { }, North(), new Vec3(0, -20, 0), 2);
        Assert.That(on.Last!.Steer!.MotorPwm, Is.EqualTo(64));
    }

    [TestCase(SteerMethod.PurePursuit)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
    public void Kept_to_the_middle_a_heading_that_is_off_no_longer_shifts_the_line(SteerMethod method)
    {
        foreach (bool south in new[] { false, true })
        {
            double side = south ? -1 : 1;
            var on = Drive(s => s.SmartSteering.Method = method, North(),
                new Vec3(0, south ? 450 : -450, south ? Math.PI : 0), 300, headingErrorDeg: 1, offLine: (e, _) => e * side);
            double before = on.Off.Skip(200).Take(100).Max(Math.Abs);
            TestContext.Out.WriteLine($"{method} south={south}: {before:F3} m at first, {on.WorstAfter(280):F3} m at the end, learnt {on.Store.SmartSteering.Learnt.CentreM:F3} m");
            Assert.That(on.WorstAfter(280), Is.LessThan(0.015));
            // what is told is the real distance, not the moved one
            Assert.That(on.Last!.Guidance!.CrossTrackError, Is.EqualTo(on.Off[^1]).Within(0.02));
            Assert.That(on.Last!.Steer!.OffLineM, Is.EqualTo(on.Off[^1]).Within(0.02));
        }
    }

    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
    public void Lost_turning_counted_in_a_bend_is_held_closer(SteerMethod method)
    {
        // soft ground: the tractor turns only as if its wheels stood at 60 % of their angle
        Run Go(string learnt) => Drive(s =>
        {
            s.SmartSteering.Method = method;
            s.SmartSteering.Learnt = new SteerLearnt(TurnShare: learnt);
        }, Bend(), new Vec3(0, -55, 0), 60, offLine: OffBend, turnShare: 0.6);
        var off = Go("");
        string learnt = "";
        for (int i = 0; i < 4; i++)
        {
            var lesson = Drive(s =>
            {
                s.SmartSteering.Method = method;
                s.SmartSteering.Learnt = new SteerLearnt(TurnShare: learnt);
            }, Bend(), new Vec3(0, -55, 0), 125 + i, offLine: OffBend, turnShare: 0.6);
            learnt = lesson.Store.SmartSteering.Learnt.TurnShare;
        }
        var on = Go(learnt);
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
        var held = Drive(s => { s.SmartSteering.Method = SteerMethod.Hybrid; }, North(), new Vec3(1.5, -300, 0), 40);
        Assert.That(held.OverTheLine, Is.LessThan(0.15));
        Assert.That(held.WorstAfter(25), Is.LessThan(0.03));
    }

    [Test]
    public void What_a_place_did_before_is_steered_against_the_next_time()
    {
        // the ground pushes the tractor to the right over 40 m, on every pass the same
        double Pass(FieldLearning field, bool on) => Drive(s => { s.SmartSteering.Method = SteerMethod.Hybrid; s.SmartSteering.FieldLearning = on; },
            North(), new Vec3(0, -60, 0), 52, field: field, pushMs: n => n > 0 && n < 40 ? 0.12 : 0).Off.Skip(240).Take(160).Average(Math.Abs);
        var learnt = new FieldLearning();
        double first = Pass(learnt, true), last = 0;
        for (int i = 0; i < 6; i++) last = Pass(learnt, true);
        var unused = new FieldLearning();
        double off = Pass(unused, false);
        TestContext.Out.WriteLine($"off the line where it is pushed: {first * 100:F1} cm first, {last * 100:F1} cm on the 7th pass, {off * 100:F1} cm switched off");
        Assert.That(first, Is.GreaterThan(0.02));
        Assert.That(last, Is.LessThan(first * 0.6));
        Assert.That(unused.Count, Is.Zero);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void The_rtk_bridge_holds_the_line_through_a_loss(bool on)
    {
        // 12 s of float that wanders off half a metre, after a minute and a half of RTK (a step alone is worked off without a bridge)
        var run = Drive(s => { s.SmartSteering.Method = SteerMethod.Hybrid; s.SmartSteering.RtkBridge = on; }, North(), new Vec3(0, -300, 0), 120,
            fix: (d, t) =>
            {
                d.ImuValid = true;
                if (t < 90 || t >= 102) return;
                d.FixQuality = 5;
                var there = new LocalPlane(_origin, new SharedFieldProperties());
                var at = there.ConvertWgs84ToGeoCoord(new Wgs84(d.CurrentPosition.Latitude, d.CurrentPosition.Longitude));
                var moved = there.ConvertGeoCoordToWgs84(new GeoCoord(at.Northing, at.Easting + 0.5 * (t - 90) / 12));
                d.CurrentPosition = d.CurrentPosition with { Latitude = moved.Latitude, Longitude = moved.Longitude };
            });
        double worst = run.WorstAfter(90);
        TestContext.Out.WriteLine($"worst {worst * 100:F1} cm, bridge {(on ? "on" : "off")}");
        if (on) Assert.That(worst, Is.LessThan(0.06));
        else Assert.That(worst, Is.GreaterThan(0.2));
    }

    // a slope: it slides downhill all the time, so it has to point uphill to go along the line
    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
    public void Sliding_sideways_it_still_runs_on_the_line(SteerMethod method)
    {
        foreach (bool south in new[] { false, true })
        {
            double side = south ? -1 : 1;
            var run = Drive(s => s.SmartSteering.Method = method, North(), new Vec3(0, south ? 300 : -300, south ? Math.PI : 0), 90,
                offLine: (e, _) => e * side, pushMs: _ => 0.15);
            TestContext.Out.WriteLine($"{method} south={south}: worst {run.WorstAfter(5):F3} m, after 45 s {run.WorstAfter(45):F3} m, slide {run.SlideMs:F3} m/s, "
                + $"offset {run.Store.SmartSteering.Learnt.OffsetDeg:F2}, centre {run.Store.SmartSteering.Learnt.CentreM:F3}");
            Assert.That(run.SlideMs, Is.EqualTo(0.15 * side).Within(0.03));
            Assert.That(run.WorstAfter(45), Is.LessThan(0.03));
        }
    }

    // rocking on its tyres 1.3 times a second: the antenna swings, the tractor does not go aside
    [TestCase(SteerMethod.Mpc)]
    [TestCase(SteerMethod.Lqr)]
    [TestCase(SteerMethod.Hybrid)]
    [TestCase(SteerMethod.Ilqr)]
    [TestCase(SteerMethod.Auto)]
    public void Rocking_on_rough_ground_hardly_moves_the_wheels(SteerMethod method)
    {
        var there = new LocalPlane(_origin, new SharedFieldProperties());
        var run = Drive(s => { s.SmartSteering.Method = method; Measured(s); }, North(), new Vec3(0, -300, 0), 60, fix: (d, t) =>
        {
            var at = there.ConvertWgs84ToGeoCoord(new Wgs84(d.CurrentPosition.Latitude, d.CurrentPosition.Longitude));
            var moved = there.ConvertGeoCoordToWgs84(new GeoCoord(at.Northing, at.Easting + 0.03 * Math.Sin(2 * Math.PI * 1.3 * t)));
            d.CurrentPosition = d.CurrentPosition with { Latitude = moved.Latitude, Longitude = moved.Longitude };
        });
        double asked = 0;
        for (int i = 200; i < run.Angle.Count; i++) asked += Math.Abs(run.Angle[i] - run.Angle[i - 1]);
        TestContext.Out.WriteLine($"{method}: asked to move {asked / 40:F2} deg/s, off by {run.WorstAfter(20):F3} m, slide {run.SlideMs:F3}");
        Assert.That(run.WorstAfter(20), Is.LessThan(0.03));
        Assert.That(asked / 40, Is.LessThan(Most[method]));
    }
    // (steering after the swing itself it is 6.9, 2.1 and 3.6)
    private static readonly Dictionary<SteerMethod, double> Most = new() { [SteerMethod.Mpc] = 5.5, [SteerMethod.Lqr] = 1.75, [SteerMethod.Hybrid] = 2.9,
        [SteerMethod.Ilqr] = 4.1, [SteerMethod.Auto] = 4.1 };

    [Test]
    public void The_new_switches_and_figures_are_kept_with_the_vehicle()
    {
        string dir = Path.Combine(Path.GetTempPath(), "agow-smart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new ConfigurationStore();
            var s = store.SmartSteering;
            s.AutoTune = true;
            s.TuneBaseline = "1;2;3";
            s.FieldLearning = s.PerTool = s.RtkBridge = true;
            (s.RollShiftS, s.RollGain, s.WasLinMiddle, s.WasLinBig, s.BridgeMaxS, s.BridgeMaxCm) = (0.12, 0.85, 0.95, 1.08, 200, 15);
            VehicleProfileJsonService.Save(dir, "Fendt", store);
            string path = Path.Combine(dir, "Fendt.json"), shares = new TurnShare().Save();
            Assert.That(VehicleProfileJsonService.SaveLearnt(path, new SteerLearnt(CentreM: 0.04, TurnShare: shares), "2026-12-20=5"), Is.True);
            Assert.That(VehicleProfileJsonService.SaveLearnt(path, new SteerLearnt(CentreM: 0.04, TurnShare: shares), "2026-12-20=5"), Is.False);

            var back = new ConfigurationStore();
            Assert.That(VehicleProfileJsonService.Load(dir, "Fendt", back), Is.True);
            var r = back.SmartSteering;
            Assert.That(r.AutoTune && r.FieldLearning && r.PerTool && r.RtkBridge, Is.True);
            Assert.That((r.RollShiftS, r.RollGain, r.WasLinMiddle, r.WasLinBig, (double)r.BridgeMaxS, (double)r.BridgeMaxCm),
                Is.EqualTo((0.12, 0.85, 0.95, 1.08, 200.0, 15.0)));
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
            s.AdaptiveLookAhead = true;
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
            Assert.That(r.AdaptiveLookAhead, Is.True);
            Assert.That(r.Learnt, Is.EqualTo(new SteerLearnt(-2, 0.4, 21, 19)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void An_rtk_step_comes_in_smoothly_once_rtk_was_seen()
    {
        double Biggest(bool rtkBefore)
        {
            var fix = new FixSmoothing();
            double last = 0, biggest = 0;
            for (int i = 0; i < 200; i++)
            {
                _clock.AdvanceSeconds(Dt);
                bool floating = !rtkBefore || i is > 50 and < 100;
                double e = i is > 50 and < 100 ? 0.4 : 0, n = i * 0.25;
                fix.Apply(false, floating ? 5 : 4, 1, 2.5, 0, ref e, ref n);
                if (i > 0) biggest = Math.Max(biggest, Math.Abs(e - last));
                if (i == 40) Assert.That(fix.GoodData, Is.EqualTo(rtkBefore));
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
