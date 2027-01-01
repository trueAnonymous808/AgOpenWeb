// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tests.Planner;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>
/// Field work as it is, not as it should be: a tractor put together at random (no two steer alike: a slow motor, play,
/// a sensor that stands off and reads too little to one side, a stop that comes early), on soft and sloping ground that
/// takes the turning and pushes, with a speed that sags under load, a receiver that is noisy, floats and goes silent,
/// and an operator who starts from anywhere and takes the wheel, lets go, backs up and presses buttons at any time.
/// The whole GPS cycle drives it. A run is the same every time for its number.
/// </summary>
[TestFixture]
[NonParallelizable] // the clock is one for all
public partial class RoughFieldWorkTests
{
    private const double Dt = 0.1, D = Math.PI / 180;
    private TestClock _clock = null!;

    [SetUp] public void SetUp() => Clock.Set(_clock = new TestClock());
    [TearDown] public void TearDown() => Clock.Reset();

    private sealed class Machine
    {
        public double Wheelbase, Dead, Gain, Rate, RateLeft, Play, ZeroOff, Scale, ShareRight, ShareLeft, YawLag, StopLeft, StopRight,
            AntennaHeight, AntennaPivot, AntennaPivotSet, WheelbaseSet, Kmh, Push, Slope, SlopeDir, Slide, GpsNoise, ImuNoise, ImuOffset, RollZero;
        public bool Dual, Imu;
        public double TyreM;    // m rolled until the tyres take the side force of a new angle (then YawLag is not used)
        public double JointM;   // an articulated tractor: from its joint (what is guided) to its front axle; 0: one that turns its wheels
        public override string ToString() => FormattableString.Invariant(
            $"wheelbase {Wheelbase:F1} (set {WheelbaseSet:F1}), dead {Dead:F2} s, gain {Gain:F1}, {Rate:F0}/{RateLeft:F0} deg/s, play {Play:F1}, zero {ZeroOff:F1}, scale {Scale:F2}, turning {ShareRight:F2}/{ShareLeft:F2}, stops -{StopLeft:F0}/{StopRight:F0}, antenna {AntennaHeight:F1} up {AntennaPivot:F1} ahead (set {AntennaPivotSet:F1}), {Kmh:F1} km/h, push {Push:F2}, slope {Slope:F0} deg, slide {Slide:F2}, {(Dual ? "dual" : Imu ? "imu" : "gps only")}");
    }

    internal sealed record Finding(int Seed, double T, string What, string Detail);

    internal sealed class Report
    {
        public string Setup = "";
        public readonly List<Finding> Findings = new();
        public readonly List<double> Held = new();
        /// <summary>Laps along the boundary: how far from where the pass would be with the field's corners kept, in them and between them.</summary>
        public readonly List<double> InCorner = new(), Between = new();
        public int Turns, Engaged, Fixes, TurnsLost;
        public readonly List<double> InTurn = new();
        public double TurnRms => InTurn.Count == 0 ? double.NaN : Math.Sqrt(InTurn.Average(x => x * x));
        public double Rms => Held.Count == 0 ? double.NaN : Math.Sqrt(Held.Average(x => x * x));
    }

    /// <summary>One stretch of work, <paramref name="seconds"/> long.</summary>
    /// <summary>What is followed: lines side by side, the edge of what is done (laps along the fence), a route driven before,
    /// the laps along the boundary's own curve.</summary>
    internal enum Job { Lines, Contour, Route, Ring }

    internal Report Work(int seed, double seconds, StringBuilder? trace = null, SteerMethod? only = null, Job job = Job.Lines, Season? season = null)
    {
        var rnd = new Random(seed);
        double U(double a, double b) => a + rnd.NextDouble() * (b - a);
        double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        var rep = new Report();

        var m = new Machine
        {
            Wheelbase = U(2.1, 3.3), Dead = U(0.1, 0.4), Gain = U(1.5, 5), Rate = U(10, 28), Play = U(0, 1.5), ZeroOff = U(-3, 3), Scale = U(0.88, 1.12),
            ShareRight = U(0.65, 1), ShareLeft = U(0.65, 1), YawLag = U(0.08, 0.3), StopLeft = U(26, 42), StopRight = U(26, 42),
            AntennaHeight = U(2.4, 3.6), AntennaPivot = U(-0.3, 1.8), Kmh = U(3.5, 12), Push = U(0.1, 0.7), Slope = U(0, 8), SlopeDir = U(0, 2 * Math.PI), Slide = U(0, 0.25),
            GpsNoise = U(0.004, 0.012), ImuNoise = U(0.05, 0.25), ImuOffset = U(0, 360), RollZero = U(-0.4, 0.4),
        };
        m.RateLeft = m.Rate * U(0.7, 1.3);
        m.WheelbaseSet = m.Wheelbase + U(-0.15, 0.15);
        m.AntennaPivotSet = m.AntennaPivot + U(-0.1, 0.1);
        m.Dual = rnd.Next(4) == 0;
        m.Imu = m.Dual || rnd.Next(8) != 0;

        season?.Shape(m, seed);

        var fields = PlannerCorpus.Generated.Concat(PlannerCorpus.GeneratedWithObstacles).ToList();
        var field = fields[rnd.Next(fields.Count)];
        int trackNo = rnd.Next(field.Tracks.Count);
        double width = new[] { 3.0, 4, 6, 9, 12 }[rnd.Next(5)], radius = U(5, 9);
        bool turns = season?.Turns == true && job == Job.Lines;
        if (turns)
        {
            // short passes on a plain field: a U-turn every minute, and all of them left to the program
            var own = new Random(seed * 13 + 5);
            double way = own.NextDouble() * 2 * Math.PI, half = 70 + 25 * own.NextDouble(), slant = 0.6 * (own.NextDouble() - 0.5) * own.Next(2);
            Vec2 At(double x, double y) => new(x * Math.Cos(way) + (y + slant * x) * Math.Sin(way), -x * Math.Sin(way) + (y + slant * x) * Math.Cos(way));
            var a = At(0, -half); var b = At(0, half);
            field = field with { Name = "Turns", Fence = new List<Vec2> { At(-110, -half), At(-110, half), At(110, half), At(110, -half) }, Obstacles = new List<List<Vec2>>(),
                Tracks = new List<(string, IReadOnlyList<Vec3>)> { ("AB", new List<Vec3> { new(a.Easting, a.Northing, way), new(b.Easting, b.Northing, way) }) } };
            trackNo = 0;
        }
        var method = new[] { SteerMethod.PurePursuit, SteerMethod.Mpc, SteerMethod.Lqr, SteerMethod.Hybrid, SteerMethod.Hybrid, SteerMethod.Hybrid }[rnd.Next(6)];
        bool stanley = rnd.Next(10) == 0, trailed = rnd.Next(3) == 0, adaptive = rnd.Next(2) == 0;
        if (only is { } o) { method = o; stanley = false; }

        // set up as its owner would: the limit just under the nearer stop, a turn it can drive on this ground
        double maxSteer = Math.Round(Math.Min(m.StopLeft, m.StopRight) / m.Scale - Math.Abs(m.ZeroOff) - 1);
        radius = Math.Max(radius, 1.2 * m.Wheelbase / Math.Tan(maxSteer * 0.8 * Math.Min(m.ShareLeft, m.ShareRight) * D));
        bool byHand = rnd.Next(2) == 0;   // turns at the ends by hand, as most do

        var cfg = new ConfigurationStore();
        ConfigurationStore.SetInstance(cfg);
        cfg.Vehicle.Wheelbase = m.WheelbaseSet; cfg.Vehicle.MaxSteerAngle = maxSteer; cfg.Vehicle.TrackWidth = 1.9;
        cfg.Vehicle.AntennaPivot = m.AntennaPivotSet; cfg.Vehicle.AntennaHeight = m.AntennaHeight; cfg.Vehicle.AntennaOffset = 0;
        season?.SetUpBadly(cfg, seed);
        cfg.Vehicle.HitchLength = 1; cfg.Vehicle.ThreePointHitchLength = 1;
        cfg.Tool.Width = width; cfg.NumSections = 1; cfg.Tool.SetSectionWidth(0, (int)(width * 100)); cfg.Tool.Overlap = 0;
        cfg.Tool.SetToolType(trailed ? "trailing" : "rear");
        if (trailed) { cfg.Tool.TrailingHitchLength = U(3, 6); cfg.Tool.TrailingToolToPivotLength = 0; }
        cfg.Guidance.UTurnRadius = radius; cfg.Guidance.UTurnDistanceFromBoundary = U(1, 5);
        cfg.Guidance.IsPurePursuit = !stanley;
        cfg.SmartSteering.Method = method;
        cfg.SmartSteering.Calm = rnd.Next(1, 11);
        cfg.SmartSteering.HorizonS = U(2, 5);
        cfg.SmartSteering.AdaptiveLookAhead = adaptive;
        cfg.SmartSteering.RtkBridge = rnd.Next(2) == 0;
        cfg.Connections.IsDualGps = m.Dual; cfg.Connections.AutoDualFix = false;
        season?.Settings(cfg, m, width);
        if (turns) { byHand = false; if (seed % 3 == 0) season!.Front(cfg, 3 + seed % 5 * 0.5); }
        string how = stanley ? "Stanley" : method + (method == SteerMethod.PurePursuit && adaptive ? " adaptive" : "");

        var fence = field.Fence.ToList();
        var plane = new LocalPlane(new Wgs84(47, 19), new SharedFieldProperties());
        var gps = new GpsService();
        gps.Start();
        var tool = new ToolPositionService(cfg);
        var coverage = new CoverageMapService(cfg);
        coverage.SetFieldBounds(fence.Min(p => p.Easting) - 20, fence.Max(p => p.Easting) + 20, fence.Min(p => p.Northing) - 20, fence.Max(p => p.Northing) + 20);
        var sections = new SectionControlService(tool, coverage, cfg);
        double wheel = 0, reading = 0, seenAt = 0;
        var faults = season?.Faults;
        var steer = Substitute.For<IAutoSteerService>();
        steer.LastSteerDataUtc.Returns(_ => faults?.ModuleSilent(seenAt) == true ? DateTime.UtcNow.AddSeconds(-10) : DateTime.UtcNow);
        steer.LastSteerData.Returns(_ => new SteerModuleData(faults?.Sensor(seenAt, reading) ?? reading, 0, 0, false, false, false, false, 0));
        // backing up, the program lets go of the wheel: the module's motor is off, and the wheels stay as they are
        bool letGo = false;
        steer.When(s => s.SetSteerPaused(Arg.Any<bool>())).Do(c => letGo = c.Arg<bool>());
        var audio = Substitute.For<IAudioService>();
        var intents = new PipelineIntents();
        var offset = new PolygonOffsetService();
        var failed = new List<Finding>();
        ProgramLog<T> Log<T>() => new(typeof(T) == typeof(GpsPipelineService) ? trace : null, () => seenAt, text => failed.Add(new Finding(seed, seenAt, "the program failed", text)));
        using var planner = new TurnPlannerService(Log<TurnPlannerService>(), inline: true);
        var pipeline = new GpsPipelineService(gps, tool, new TrackGuidanceService(), sections, coverage, steer, new YouTurnGuidanceService(),
            new YouTurnStateMachine(new YouTurnCreationService(Log<YouTurnCreationService>(), offset, cfg),
                new YouTurnPathingService(Log<YouTurnPathingService>(), cfg), Log<YouTurnStateMachine>(), cfg),
            audio, intents, new GpsHeadingFusionService(cfg),
            Log<GpsPipelineService>(), cfg, new PositionEstimator(),
            rnd.Next(2) >= 0 && Environment.GetEnvironmentVariable("SEASON_OLDTURN") != "1" ? planner : null);
        pipeline.SetLocalPlane(plane);
        pipeline.SynchronousMode = true;
        if (Environment.GetEnvironmentVariable("SEASON_COARSE") == "1") pipeline.Guidance.Smart.CoarseSearch = true;   // (as a slow tablet has it)
        GpsCycleResult? last = null;
        pipeline.CycleCompleted += r => last = r;
        season?.Begin(cfg, fence, coverage, sections, plane);
        pipeline.Start();
        pipeline.SetHasActiveField(true);
        var boundary = new Boundary
        {
            OuterBoundary = new BoundaryPolygon { Points = fence.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() },
            InnerBoundaries = field.Obstacles.Select(q => new BoundaryPolygon { Points = q.Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList() }).ToList(),
        };
        pipeline.SetBoundary(boundary);
        double headland = Math.Max(width * 2, radius * 2 + 4);
        var head = offset.CreateInwardOffset(fence, headland);
        var headLine = head is { Count: > 2 } ? offset.CalculatePointHeadings(head) : null;
        if (season != null) season.WorkArea = head;
        pipeline.SetHeadlandLine(headLine);
        pipeline.SetHeadlandOn(headLine != null);
        sections.SetFieldContext(new SectionFieldContext(boundary, headLine, true, headLine != null));
        sections.SetAllAuto();
        pipeline.SetYouTurnConfig(rnd.Next(3), false, headLine != null ? headland : 0, headLine != null ? headland : 0);
        var pts = field.Tracks[trackNo].Points;
        TrackModel track;
        if (pts.Count == 2)
        {
            double h0 = Math.Atan2(pts[1].Easting - pts[0].Easting, pts[1].Northing - pts[0].Northing);
            track = TrackModel.FromABLine("AB", new Vec3(pts[0].Easting, pts[0].Northing, h0), new Vec3(pts[1].Easting, pts[1].Northing, h0));
        }
        // A driven curve is taken past the fence as it is made (MainViewModel.ExtendCurvePastBoundary).
        else track = TrackModel.FromCurve("Curve", CurveProcessing.ExtendCurveEnds(CurveProcessing.CalculateHeadings(pts.ToList()), 300));
        pipeline.SetActiveTrack(track, 0, 0);
        pipeline.SetYouTurnEnabled(!byHand);
        var noise = new Random(seed * 7 + 1);   // a route is recorded by driving it, each point a centimetre off
        var recorded = Enumerable.Range(0, 1000).Select(_ => Math.Sqrt(-2 * Math.Log(1 - noise.NextDouble())) * Math.Cos(2 * Math.PI * noise.NextDouble())).ToArray();
        var ideal = new List<Vec3>();
        var lane = new List<Vec3>();   // laps along the fence, as a driver would take them: corners he can turn
        if (job != Job.Lines)
        {
            byHand = false;
            pipeline.SetYouTurnEnabled(false); pipeline.SetHeadlandOn(false); pipeline.SetHeadlandLine(null);
            sections.SetFieldContext(new SectionFieldContext(boundary, null, true, false));
            // as fast as this machine's wheels come round at the speed the corner is taken at
            double swing = Math.Min(0.03, 0.4 * Math.Min(m.RateLeft, m.Rate) * D / m.Wheelbase / Math.Sqrt(radius));
            List<Vec3> Lap(double inside, int laps = 1)
            {
                var ring = offset.CreateInwardOffset(fence, inside)!;
                var line = new List<Vec2>();
                for (int i = 0; i < ring.Count; i++)
                {
                    var p = ring[i]; var q = ring[(i + 1) % ring.Count];
                    double l = Math.Sqrt((q.Easting - p.Easting) * (q.Easting - p.Easting) + (q.Northing - p.Northing) * (q.Northing - p.Northing));
                    for (double at = 0; at < l; at += 1) line.Add(new Vec2(p.Easting + (q.Easting - p.Easting) * at / l, p.Northing + (q.Northing - p.Northing) * at / l));
                }
                // driven by hand once round and a bit: corners as wide as the wheels need, a wander of up to a hand's breadth
                double x = line[0].Easting, y = line[0].Northing, hd = Math.Atan2(line[1].Easting - x, line[1].Northing - y), bend = 0, a1 = U(0, 0.1), a2 = U(0, 6), gone = 0;
                int near = 0;
                var lap = new List<Vec3>();
                while (near < line.Count * laps + 40 && gone < line.Count * (laps + 2))
                {
                    for (int k = 0; k < 30; k++)
                    {
                        var c = line[(near + 1) % line.Count]; var c0 = line[near % line.Count];
                        if ((c.Easting - x) * (c.Easting - x) + (c.Northing - y) * (c.Northing - y) > (c0.Easting - x) * (c0.Easting - x) + (c0.Northing - y) * (c0.Northing - y)) break;
                        near++;
                    }
                    var to = line[(near + 7) % line.Count];
                    double ang = Math.IEEERemainder(Math.Atan2(to.Easting - x, to.Northing - y) - hd, 2 * Math.PI);
                    bend += Math.Clamp(Math.Clamp(2 * Math.Sin(ang) / 7, -1 / radius, 1 / radius) - bend, -swing, swing);
                    hd += bend * 0.5; x += 0.5 * Math.Sin(hd); y += 0.5 * Math.Cos(hd); gone += 0.5;
                    if (near >= 40 && lap.Count * 1.0 <= gone - 20) { double w = a1 * Math.Sin(gone / 9 + a2); lap.Add(new Vec3(x + w * Math.Cos(hd), y - w * Math.Sin(hd), (hd % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI))); }
                }
                return lap;
            }
            pipeline.SetActiveTrack(null, 0, 0);
            if (job == Job.Ring)
            {
                var round = TrackModel.FromCurve("Boundary Curve", CurveProcessing.DensifyLoop(fence.Select(p => new Vec3(p.Easting, p.Northing, 0)).ToList()), isClosed: true);
                int passIn = new[] { 1, -2 }.MaxBy(k => CurveProcessing.CurvePass(round.Points, AgOpenWeb.Models.Track.PassGeometry.Offset(round, k, width), true).Points.Select(p => Inside(fence, p.Easting, p.Northing)).DefaultIfEmpty(-999).Average());
                double at = AgOpenWeb.Models.Track.PassGeometry.Offset(round, passIn, width);
                ideal = CurveProcessing.CurvePass(round.Points, at, true).Points;
                lane = CurveProcessing.CurvePass(round.Points, at, true, cfg.PassCornerRadius(lap: true)).Points;
                pipeline.SetActiveTrack(round, passIn, 0);
            }
            else if (job == Job.Contour)
            {
                pipeline.LoadContours(new[] { Lap(width / 2 + 0.3) });
                lane = Lap(width * 1.5 + 0.3);
                pipeline.SetContourMode(true);
            }
            else lane = Lap(Math.Max(width, 6) + 2, 3);
        }
        int LaneAt(double e, double n) => Enumerable.Range(0, lane.Count).MinBy(i => (lane[i].Easting - e) * (lane[i].Easting - e) + (lane[i].Northing - n) * (lane[i].Northing - n));

        // as fast as the corner of the lap ahead lets it: 1 m/s2 sideways, from as far off as braking takes
        double CornerV(double e, double n, double h, double v)
        {
            int at = LaneAt(e, n), ahead = (int)Math.Max(8, v * v / 1.6 + v * 1.5);
            double way = Math.Cos(h - lane[at].Heading) < 0 ? -1 : 1, slowest = 99;
            for (int i = -4; i <= ahead; i++)
            {
                var a = lane[((at + (int)(way * i) - 2) % lane.Count + lane.Count) % lane.Count];
                var b = lane[((at + (int)(way * i) + 2) % lane.Count + lane.Count) % lane.Count];
                double bend = Math.Abs(Math.IEEERemainder(b.Heading - a.Heading, 2 * Math.PI));
                double l = Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));
                if (l > 0.5 && l < 6 && bend > 0.02) slowest = Math.Min(slowest, Math.Max(0.9, Math.Sqrt(l / bend)));
            }
            return slowest;
        }

        // from anywhere in the field, looking anywhere
        double e, n, h = U(0, 2 * Math.PI);
        do { e = U(fence.Min(p => p.Easting), fence.Max(p => p.Easting)); n = U(fence.Min(p => p.Northing), fence.Max(p => p.Northing)); }
        while (Inside(fence, e, n) < 15 || field.Obstacles.Any(q => Inside(q, e, n) > -10));
        double cE = fence.Average(p => p.Easting), cN = fence.Average(p => p.Northing);
        // Where he drives to when he has lost his way. The middle, unless a field with a bay has it outside or an obstacle stands
        // there: he drove round and round it for the rest of the hour.
        double Room(double x, double y) => Math.Min(Inside(fence, x, y), field.Obstacles.Select(q => -Inside(q, x, y)).DefaultIfEmpty(double.MaxValue).Min());
        if (Room(cE, cN) < 25)
            (cE, cN) = (from i in Enumerable.Range(0, 41) from j in Enumerable.Range(0, 41)
                let x = fence.Min(p => p.Easting) + i / 40.0 * (fence.Max(p => p.Easting) - fence.Min(p => p.Easting))
                let y = fence.Min(p => p.Northing) + j / 40.0 * (fence.Max(p => p.Northing) - fence.Min(p => p.Northing))
                select (x, y)).MaxBy(p => Room(p.x, p.y));

        rep.Setup = $"{field.Name}, {field.Tracks[trackNo].Name}, {width} m {(trailed ? "trailed" : "mounted")}, U-turn radius {radius:F1}, {how}, {(byHand ? "turned by hand" : "U-turns")}, style {cfg.SmartSteering.Calm}: {m}";

        var ground = season?.RealField == true ? new LikeTheField(seed, trailed, season.Ground == Ground.Rough, season.Twin) : null;
        if (ground != null) rep.Setup += ", " + ground;
        double v = 0, turning = 0, push = 0, speedDrift = 0, bogUntil = -1, floatUntil = -1, silentUntil = -1, floatE = 0, floatN = 0, imuDrift = 0;
        double drE = 0, drN = 0;
        double handUntil = U(4, 10), handWheel = 0, reverseUntil = -1, nextEvent = U(30, 60), quietSince = 0, sent = 0, lastAngle = 0;
        bool engaged = false, home = false, wasInTurn = false, turnBack = false;
        double turnHand = 0, turnGone = 0, turnWant = 180, stopUntil = -1;
        double turnedSinceQuiet = 0, lastHeading = h;
        string notice = "", turnState = "", lastEvent = ""; double turnKmh = 99, turnOff = 0, manualTurnT = -99, lastOff = 0, noticeT = -99, leavingT = -99;
        double warnedT = -99, offWas = 0, offT = -99;
        int flips = 0; double lastExtreme = 0, extremeT = 0;
        var asked = new Queue<double>();
        for (int i = 0; i < (int)Math.Round(m.Dead / 0.01); i++) asked.Enqueue(double.NaN);
        void Find(double t, string what, string detail)
        {
            if (rep.Findings.Any(f => f.What == what && t - f.T < 40)) return;
            rep.Findings.Add(new Finding(seed, t, what, detail));
        }
        void HandOver(double t) { engaged = false; pipeline.SetAutoSteerEngaged(false); quietSince = t; }
        // No cycle for a second (AutoSteerService.GuidanceStaleLimit): the program lets go of the steering, the operator takes the wheel.
        double cycleT = 0;
        void Blind(double t)
        {
            if (!engaged) return;
            var seen = last!;
            double off = (seen.Guidance?.CrossTrackError ?? 0) - ((seen.Easting - e) * Math.Cos(h) - (seen.Northing - n) * Math.Sin(h));
            faults!.Step(t, true, false, t - quietSince, off, sent, null);
            if (t - cycleT <= AgOpenWeb.Services.AutoSteer.AutoSteerService.GuidanceStaleLimit.TotalSeconds) return;
            HandOver(t);
            handWheel = 0; handUntil = t + 3;
            trace?.AppendLine($"# {t:F1} AutoSteer off by itself: no guidance for over a second");
            faults.Step(t, false, false, 0, 0, 0, "no guidance for over a second");
        }

        void turnedNow(double deg) => turnGone += deg;
        double memoryT = 0;
        int events = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (double t = 0; t < seconds; t += Dt)
        {
            if (t >= memoryT)
            {
                // a whole day's work must not fill the memory (the stand-ins keep every call made to them)
                memoryT += 1800;
                steer.ClearReceivedCalls(); audio.ClearReceivedCalls();
                if (seconds > 3600) TestContext.Progress.WriteLine(FormattableString.Invariant($"seed {seed} {t / 3600:F1} h heap {GC.GetTotalMemory(true) / 1048576.0:F1} MB, a second of work in {clock.Elapsed.TotalMilliseconds / 1800:F2} ms"));
                clock.Restart();
            }
            bool sameDay = season?.SameDay == true;
            long step = (long)Math.Round(t / Dt);
            if (sameDay) rnd = Season.Of(seed, 3 * step);
            // ---- the operator ----
            double inside = Inside(fence, e, n);
            if (engaged && inside < -4 && (job == Job.Lines || Math.Abs(lastOff) > 2)) { Find(t, "drove out of the field", $"{-inside:F1} m out, heading {h / D % 360:F0}, {t - quietSince:F0} s after anything, last event {lastEvent}, off {lastOff:F1}, turn {turnState}, notice {notice}"); HandOver(t); home = true; }
            if (engaged && (job == Job.Lines || Math.Abs(lastOff) > 2) && field.Obstacles.Any(q => Inside(q, e, n) > 1)) { if (t - quietSince > 2) Find(t, "drove into an obstacle", $"{t - quietSince:F0} s after anything, last event {lastEvent}, off {lastOff:F1}, turn {turnState}, notice {notice}"); HandOver(t); home = true; }
            double ahead = Inside(fence, e + 9 * Math.Sin(h), n + 9 * Math.Cos(h));
            bool blocked = ahead < 0 || field.Obstacles.Any(q => Inside(q, e + 9 * Math.Sin(h), n + 9 * Math.Cos(h)) > -2);
            bool told = t - noticeT < 60 && turnState != "driven";   // it said to take over
            if (job == Job.Lines && engaged && (byHand || told) && blocked && turnHand == 0 && reverseUntil < t)
            {
                HandOver(t);
                turnHand = rnd.Next(2) == 0 ? 1 : -1;
                turnGone = 0; turnBack = rnd.Next(3) == 0; turnWant = U(165, 195);
            }
            if (turnHand != 0)
            {
                handWheel = turnHand * (t < reverseUntil ? -maxSteer : Math.Min(maxSteer, 25));
                handUntil = t + 0.5;
                if (turnBack && Math.Abs(turnGone) > 80) { turnBack = false; reverseUntil = t + U(4, 8); }   // backs up in the middle of it
                if (Math.Abs(turnGone) > turnWant || home) { turnHand = 0; handWheel = 0; handUntil = t + U(0.5, 3); }
            }
            if (season is { SwingS: > 0 } && t > 10 && t < 10 + season.SwingS)
            {
                if (engaged) HandOver(t);
                turnHand = 0; reverseUntil = -1; handUntil = t + 0.5;
                bool fenceNear = Inside(fence, e + 25 * Math.Sin(h), n + 25 * Math.Cos(h)) < 0;
                handWheel = fenceNear ? 25 : Math.Clamp(Math.Atan(0.44 * m.Wheelbase / Math.Max(1, v)) / D, 0, 30) * Math.Cos(2 * Math.PI * t / 5);
            }
            if (job != Job.Lines && !engaged && t > handUntil && reverseUntil < t)
            {
                // drives along the lane by hand, and switches on once about on it
                int near = LaneAt(e, n);
                if (job == Job.Route) near %= lane.Count / 3;   // three laps on the same ground: from the first
                var to = lane[(near + 8) % lane.Count];
                double across = (e - lane[near].Easting) * Math.Cos(lane[near].Heading) - (n - lane[near].Northing) * Math.Sin(lane[near].Heading);
                double turned = Math.IEEERemainder(lane[near].Heading - h, 2 * Math.PI) / D;
                handWheel = Math.Clamp(Math.IEEERemainder(Math.Atan2(to.Easting - e, to.Northing - n) - h, 2 * Math.PI) / D, -25, 25);
                home = false;
                // (beside it, not somewhere on its line drawn on: that was outside the fence, and the contour there leads round the outside)
                double apart = (e - lane[near].Easting) * (e - lane[near].Easting) + (n - lane[near].Northing) * (n - lane[near].Northing);
                if (Math.Abs(across) < 1.2 && apart < 9 && Math.Abs(turned) < 25 && warnedT < t - 2)
                {
                    if (job == Job.Route) pipeline.SetRecordedPathGuidance(null, lane.Where((_, i) => i % 2 == 0).Select((q, i) => new Vec3(q.Easting + 0.01 * recorded[i % 997], q.Northing + 0.01 * recorded[i % 991 + 1], q.Heading)).ToList(), near / 2);
                    engaged = true; pipeline.SetAutoSteerEngaged(true); quietSince = t; turnedSinceQuiet = 0;
                }
            }
            else if (job != Job.Lines) { }
            else if (home)
            {
                double want = Math.IEEERemainder(Math.Atan2(cE - e, cN - n) - h, 2 * Math.PI) / D;
                handWheel = Math.Clamp(want, -25, 25);
                if (inside > 20 && !field.Obstacles.Any(q => Inside(q, e, n) > -8)) { home = false; handUntil = t + U(1, 5); }
            }
            else if (!engaged && t > handUntil && reverseUntil < t)
            {
                if (inside > 6 && !blocked) { engaged = true; pipeline.SetAutoSteerEngaged(true); quietSince = t; turnedSinceQuiet = 0; }
                else home = true;
            }
            if (job != Job.Lines && engaged && leavingT > t - 1) { HandOver(t); handUntil = t; warnedT = t; }   // told that it is about to leave the field
            // told that the lap ahead is too tight to steer: takes that corner by hand
            if (job == Job.Contour && last is { ContourAhead: not 0 } w1 && w1.ContourAheadM < Math.Max(8, v * 4))
            {
                warnedT = t;
                if (engaged) { trace?.AppendLine($"# {t:F1} by hand: contour ahead {w1.ContourAhead} at {w1.ContourAheadM:F0} m"); HandOver(t); handUntil = t; }
            }
            seenAt = t;
            if (t > nextEvent && !turns && !home && turnHand == 0 && faults == null)
            {
                if (sameDay) rnd = Season.Of(seed, -1 - events++);
                nextEvent = (sameDay ? nextEvent : t) + U(25, 90);
                quietSince = t; turnedSinceQuiet = 0;
                int what = rnd.Next(14);
                if (job == Job.Ring && what is 3 or 4 or 5 or 9 or 10) what = 0;   // (stays on its lap)
                trace?.AppendLine($"# {t:F1} event {what}");
                lastEvent = $"{what} at {t:F0}";
                switch (what)
                {
                    case 0: case 1: HandOver(t); handUntil = t + U(1, 8); handWheel = U(-20, 20); break;   // takes the wheel, lets go
                    case 2: HandOver(t); reverseUntil = t + U(3, 9); handUntil = reverseUntil + U(0.5, 3); handWheel = U(-10, 10); break;
                    case 3: intents.RequestGuidanceNudge(U(-0.5, 0.5)); break;
                    case 4: intents.RequestGuidanceSnap(rnd.Next(2) == 0); break;
                    case 5: manualTurnT = t; intents.RequestManualYouTurn(rnd.Next(2) == 0); break;
                    case 6: bogUntil = t + U(3, 12); break;                                                 // digs in, all but stands
                    case 7: floatUntil = t + U(4, 40); floatE = G() * 0.2; floatN = G() * 0.2; break;
                    case 8: silentUntil = t + U(0.5, 4); break;
                    case 9: pipeline.SetNextUTurnDirectionLeftOverride(rnd.Next(2) == 0); break;
                    case 10 when !wasInTurn: intents.RequestClearYouTurn(); break;
                    case 12: stopUntil = t + U(5, 40); break;                                              // stands: a look at the implement, seed, a phone call
                    case 13: reverseUntil = t + U(3, 8); break;                                            // backs up with AutoSteer left on
                    case 11: HandOver(t); handUntil = t + 0.3; handWheel = lastAngle; break;                 // off and on again at once
                }
            }

            if (sameDay) rnd = Season.Of(seed, 3 * step + 1);
            // ---- the ground and the engine ----
            // (0.035 is five times a real tractor's: over 2.5 s the way differs by 42 cm, on recordings of one at work by 8)
            speedDrift += -speedDrift * Dt / 6 + G() * (season is { SwingS: > 0 } or { RealField: true } ? 0.007 : 0.035);
            double wantV = m.Kmh / 3.6 * Math.Clamp(1 + speedDrift, 0.6, 1.25);
            wantV = Math.Min(wantV, (season == null ? 14 : 18) / 3.6);   // its owner knows the 15 km/h limit
            if (t < bogUntil) wantV = 0.12;
            if (wasInTurn) wantV = Math.Min(wantV, turnKmh / 3.6);         // as fast as it was told
            if (job != Job.Lines) wantV = Math.Min(wantV, CornerV(e, n, h, v));   // no driver takes a corner of the lap at 18 km/h
            if (wasInTurn || turnHand != 0) wantV = Math.Min(wantV, 1.9);   // about 7 km/h in a turn
            if (t < stopUntil) wantV = 0;
            bool back = t < reverseUntil;
            if (back) wantV = -1.1;
            if (home) wantV = Math.Min(wantV, 2);
            if (back && t < stopUntil) stopUntil = t;
            v += Math.Clamp(wantV - v, -1.2 * Dt, 0.7 * Dt);
            double soft = 0.5 + 0.5 * Math.Sin(e / 37 + 2 * Math.Sin(n / 53)) * Math.Cos(n / 41);   // patches of soft ground
            push += -push * Dt / 2.5 + G() * 0.0032 * m.Push * (0.5 + soft);
            if (season?.Shakes is { } shakes) push = (Season.Cheat('q') ? 0 : 1) * shakes.Step((0.5 + 1.7 * m.Push) * (0.5 + soft), G(), G());
            double slopeHere = m.Slope * (0.6 + 0.4 * Math.Sin((e + n) / 60));
            double lean = slopeHere * Math.Sin(m.SlopeDir - h);                                     // + : the right side lower
            var worn = season?.Wear;
            worn?.Step(t, Dt, lean, v);
            if (season != null) season.LeanDeg = lean;
            lean += worn?.LeanDeg ?? 0;
            lean += season?.Humps?.Step(Math.Abs(v) * Dt) ?? 0;
            var hole = season?.Drops;
            hole?.Step(Math.Abs(v) * Dt);
            lean += hole?.LeanDeg ?? 0;
            double rock = G() * (ground == null ? 0.3 * m.Push : 0);

            if (season != null) soft *= season.Softness;

            ground?.Step(t, Dt, v, !wasInTurn && turnHand == 0 && !back && (headLine == null || inside > headland - 1), G());
            if (ground != null) { lean += ground.Tip; rock = ground.Rock; }

            season?.Tracks?.Step(Dt, e, n, h, v, !wasInTurn && turnHand == 0 && !back && job == Job.Lines && Math.Abs(lastOff) < 0.08 && t - quietSince > 10);
            season?.Corrections?.Step(Dt);

            // ---- the wheels, 100 a second ----
            double readScale = season?.ReadScale ?? 1, readShift = season?.ReadShift ?? 0, gain = m.Gain * (season?.GainFactor ?? 1) * (worn?.MotorShare ?? 1), power = worn?.MotorShare ?? 1;
            double target = !engaged ? handWheel : faults?.ModuleSilent(t) == true ? reading : sent, seenBy = (faults?.Sensor(t, reading) ?? reading) - reading;
            double e0 = e, n0 = n;
            for (int i = 0; i < 10; i++)
            {
                // the angle and that it steers come in one message: what was asked for while it did not is not driven to afterwards
                asked.Enqueue(engaged && !letGo ? target : double.NaN);
                double now = asked.Dequeue();
                if (double.IsNaN(now)) now = reading + seenBy;
                double limit = 0;
                if (!engaged || letGo)
                {
                    // The motor comes to rest while it is not steering: kept as it was, it began the next time with the rest of its last
                    // movement, away from where it was asked to go (29 runaways in 72 hours that no tractor makes).
                    ground?.Motor(0, gain, m.RateLeft * power, m.Rate * power);
                    season?.Drive?.Move(t, 0, power, false);
                }
                if (engaged && letGo) { }
                else if (engaged)
                {
                    limit = Math.Clamp(gain * (now - reading - seenBy), -m.RateLeft * power, m.Rate * power);
                    if (Math.Abs(now - reading - seenBy) < 0.15) limit = 0;   // the module's own dead band
                    if (ground != null) limit = ground.Motor(now - reading - seenBy, gain, m.RateLeft * power, m.Rate * power);
                    if (season?.Drive is { } drive) limit = drive.Move(t, now - reading - seenBy, power, true);
                }
                else limit = Math.Clamp(4 * (handWheel - reading), -30, 30);
                double real = Math.Clamp(((reading - readShift) / readScale + m.ZeroOff) * m.Scale + limit * m.Scale * 0.01, -m.StopLeft, m.StopRight);
                reading = (real / m.Scale - m.ZeroOff) * readScale + readShift;
                wheel = Math.Clamp(wheel, real - m.Play / 2, real + m.Play / 2);
                if (i % 3 == 0) season?.Module(t + i * 0.01, reading + seenBy, target, engaged && !letGo, limit != 0);
                double share = (wheel < 0 ? m.ShareLeft : m.ShareRight) * (1 - 0.25 * soft * m.Push);
                double pulled = wheel + (season?.Tracks?.PullDeg ?? 0);
                if (ground != null) { share *= ground.Held * ground.AtAngle(wheel); pulled += ground.Pull; }
                double turningWas = turning;
                turning += (pulled * share - turning) * Math.Min(1, 0.01 / (m.TyreM > 0 ? 0.05 + m.TyreM / Math.Max(0.3, Math.Abs(v)) : m.YawLag));
                double bends = v * Math.Tan(turning * D) / m.Wheelbase;
                if (m.JointM > 0)
                {
                    // bending in the middle turns the front half at once, and the joint swings out: only the axles roll without slipping
                    bends = (v * Math.Sin(turning * D) + m.JointM * (turning - turningWas) * D / 0.01) / (m.JointM * (1 + Math.Cos(turning * D)));
                    e -= m.JointM * bends * Math.Cos(h) * 0.01; n += m.JointM * bends * Math.Sin(h) * 0.01;
                }
                h += (bends + push * Math.Min(1, Math.Abs(v)) + v * ((worn?.PullPerM(soft) ?? 0) + (hole?.TurnPerM ?? 0))) * 0.01;
                double slide = m.Slide * Math.Sin(lean * D) * Math.Abs(v) * (0.5 + soft) + (ground?.Crab ?? 0) * D * v;
                e += (v * Math.Sin(h) + slide * Math.Cos(h)) * 0.01;
                n += (v * Math.Cos(h) - slide * Math.Sin(h)) * 0.01;
                season?.Step(t + i * 0.01, e, n, h, v, last);
            }

            if (sameDay) rnd = Season.Of(seed, 3 * step + 2);
            // ---- what is seen of it ----
            _clock.AdvanceSeconds(season?.ArrivesAfter(Dt) ?? Dt);
            drE += -drE * Dt / 60 + G() * 0.0004; drN += -drN * Dt / 60 + G() * 0.0004; if (Season.Cheat('g')) { m.GpsNoise = 0; drE = drN = 0; }
            imuDrift += G() * (ground?.ImuWalk ?? 0.002) * (Season.Cheat('h') ? 0 : 1);
            var cab = season?.Cab;
            cab?.Step(t, Dt, lean, h, v, rock);
            if (t < silentUntil) { quietSince = t; continue; }
            if (faults?.Silent(t) == true) { Blind(t); continue; }
            if (season is { FixEvery: > 1 } && (int)Math.Round(t / Dt) % season.FixEvery != 0) continue;
            bool floating = t < floatUntil;
            double roll = lean + rock, side = m.AntennaHeight * Math.Sin(roll * D) - (Season.Cheat('r') ? 0 : ground?.RocksAboutM ?? 0) * Math.Sin((rock + (ground?.Tip ?? 0)) * D);
            if (cab != null) { side += Math.Max(0.5, m.AntennaHeight - 1.3) * Math.Sin(cab.CabDeg * D); roll += cab.SeenRoll; }   // (it swings about its floor)
            double errE = G() * m.GpsNoise + drE + (floating ? floatE + G() * 0.03 : 0), errN = G() * m.GpsNoise + drN + (floating ? floatN + G() * 0.03 : 0);
            if (season?.Corrections is { } link) { errE += link.OffE; errN += link.OffN; }
            double aE = e + m.AntennaPivot * Math.Sin(h) + side * Math.Cos(h) + errE, aN = n + m.AntennaPivot * Math.Cos(h) - side * Math.Sin(h) + errN;
            double course = Math.Atan2(e - e0, n - n0) / D, hd = h / D, hdImu = (season?.HeadingThen(h) ?? h) / D;
            roll = season?.RollThen(roll, Dt) ?? roll;   // what the IMU tells of it; the antenna leans now
            double Deg(double a) => (a % 360 + 360) % 360;
            var w = plane.ConvertGeoCoordToWgs84(new GeoCoord(aN, aE));
            var data = new GpsData
            {
                CurrentPosition = new Position { Latitude = w.Latitude, Longitude = w.Longitude, Heading = Deg(m.Dual ? hd + G() * 0.1 : course + G() * 0.4), Speed = Math.Abs(v) + G() * 0.02 },
                FixQuality = floating ? 5 : 4, DifferentialAge = season?.Corrections?.Age ?? 1, SatellitesInUse = 20, Hdop = 0.6, IsValid = true,
                HasDualHeading = m.Dual, ImuValid = m.Imu, ImuHeading = Deg(hdImu + m.ImuOffset * (m.Dual ? 0 : 1) + (cab?.SeenTurn ?? 0) + (Season.Cheat('h') ? 0 : ground?.SeenTurn ?? 0) + imuDrift + G() * (Season.Cheat('h') ? 0 : 1) * (ground?.ImuNoise ?? m.ImuNoise)),
                ImuRoll = m.Imu ? roll + m.RollZero + G() * (Season.Cheat('r') ? 0 : 1) * (ground?.RollNoise ?? 0.1) - cfg.Ahrs.RollZero : 0,   // (the parser takes the zero off)
            };
            if (season != null) { if (season.ComesIn(data) is not { } came) continue; data = came; }
            var before = last;
            gps.UpdateGpsData(faults?.Gps(t, data, hd) ?? data);
            if (faults != null && ReferenceEquals(before, last)) { Blind(t); continue; }
            cycleT = t;
            var r = last!;
            rep.Fixes++;
            tool.Update(new Vec3(r.Easting, r.Northing, r.Heading * D), r.Heading * D);
            if (season == null) sections.Update(tool.ToolPosition, tool.ToolHeading, r.Heading * D, Math.Abs(v));
            else season.Fix(r, tool);

            // ---- what came of it ----
            var g = r.Guidance;
            bool inTurn = r.YouTurn?.IsExecuting == true;
            if (!string.IsNullOrEmpty(r.YouTurnNotice)) noticeT = t;
            if (r.YouTurnNotice?.Contains("about to leave") == true) leavingT = t;
            if (!string.IsNullOrEmpty(r.YouTurnNotice)) trace?.AppendLine(FormattableString.Invariant($"# {t:F1} told: {r.YouTurnNotice}"));
            if (r.YouTurnNotice is { } said && said.Contains("Too fast") && int.TryParse(said[(said.LastIndexOf('=') + 1)..], out int below)) turnKmh = below;
            if (!string.IsNullOrEmpty(r.YouTurnNotice)) notice = $"'{r.YouTurnNotice}' at {t:F0}";
            turnState = inTurn ? "driven" : r.YouTurn?.TurnPath is { Count: > 0 } tp ? $"planned ({tp[0].Easting:F0},{tp[0].Northing:F0})-({tp[^1].Easting:F0},{tp[^1].Northing:F0})" : "none";
            lastOff = g?.CrossTrackError ?? 0;
            if (inTurn || wasInTurn) quietSince = t;
            if (wasInTurn && !inTurn)
            {
                rep.Turns++; turnedSinceQuiet = 0; turnKmh = 99;
                if (Math.Abs(turnOff) > 2.5 && !(noticeT > t - 1 && notice.Contains("too far from where it starts"))) { rep.TurnsLost++; Find(t, "U-turn left unfinished", $"{turnOff:F1} m beside its path, {inside:F0} m from the fence, notice {notice}"); }
            }
            if (wasInTurn != inTurn) season?.TurnEnds(!inTurn && engaged && Math.Abs(turnOff) <= 2.5);
            if (inTurn && engaged && g is { HasGuidance: true }) { turnOff = g.CrossTrackError; if (t > manualTurnT + 12) rep.InTurn.Add(turnOff); }
            wasInTurn = inTurn;
            if (floating || t < bogUntil || t < stopUntil || t < reverseUntil || Math.Abs(v) < 0.4) quietSince = t;
            if (turnHand != 0) turnedNow(Math.IEEERemainder(h - lastHeading, 2 * Math.PI) / D);
            if (engaged && !pipeline.IsAutoSteerEngaged)
            {
                engaged = false;
                trace?.AppendLine($"# {t:F1} AutoSteer off by itself: {r.DisengageReason}");
                bool atEnd = job == Job.Route && Math.Abs(lane[^1].Easting - e) + Math.Abs(lane[^1].Northing - n) < 12;   // the route driven to its end
                bool noCorrections = season?.Corrections?.Age > AgOpenWeb.Services.SmartSteering.RtkGuard.OldCorrectionS;   // off for a minute without them is right
                if (!atEnd && !floating && !noCorrections && !((r.DisengageReason ?? "").Contains("end of curve") && inside < 12) && !(r.DisengageReason ?? "").Contains("boundar", StringComparison.OrdinalIgnoreCase))
                    Find(t, "AutoSteer off by itself", r.DisengageReason ?? "no reason given");
                handWheel = 0; handUntil = t + U(1, 4); quietSince = t; home = inside < 8;
            }
            if (faults != null)
            {
                var pass = r.Guidance?.CrossTrackError ?? 0;
                faults.Step(t, engaged, inTurn, t - quietSince, pass - ((r.Easting - e) * Math.Cos(h) - (r.Northing - n) * Math.Sin(h)), r.Guidance?.SteerAngle ?? 0, r.DisengageReason);
            }
            sent = engaged ? 0 : reading;   // (AutoSteerService.Engage: the wheels stay where they are until the first guidance)
            if (engaged && g is { HasGuidance: true })
            {
                rep.Engaged++;
                sent = g.SteerAngle;
                if (!double.IsFinite(sent)) { Find(t, "no number for an angle", ""); sent = 0; }
                if (Math.Abs(sent) > maxSteer + 0.01) Find(t, "an angle over the limit", $"{sent:F1}");
                double err = (r.Easting - e) * Math.Cos(h) - (r.Northing - n) * Math.Sin(h);
                double off = g.CrossTrackError - err;
                // a corner of the lap tighter than the tractor turns: nobody drives that one, and it takes a while to be back
                if (job == Job.Contour && g.DisplayTrack is { Points.Count: > 4 } lap && TighterThan(radius * 1.1, lap.Points, e, n)) { quietSince = Math.Max(quietSince, t - 18); offT = -99; }   // (cutting it, the nearest side of it changes)
                double quiet = t - quietSince;
                season?.AfterTurn(!inTurn && turnHand == 0 && t >= reverseUntil && !floating && t >= bogUntil, v * Dt * season.FixEvery, off, h, g.DisplayTrack?.Points);
                if (job != Job.Lines && offT > t - 0.15 && Math.Abs(off - offWas) > 1) Find(t, "the line jumps", $"{offWas:F1} m off, then {off:F1} m, {inside:F0} m from the fence");
                offWas = off; offT = t;
                turnedSinceQuiet += Math.IEEERemainder(h - lastHeading, 2 * Math.PI) / D;
                if (Math.Abs(turnedSinceQuiet) > 500 && !inTurn && job == Job.Lines) { Find(t, "goes round in circles", $"{turnedSinceQuiet:F0} deg"); turnedSinceQuiet = 0; }
                if (job == Job.Ring && quiet > 15)
                    (TighterThan(30, ideal, e, n) ? rep.InCorner : rep.Between).Add(FromLine(ideal, e, n));
                if (quiet > 30)
                {
                    rep.Held.Add(off);
                    season?.Held(t, off, g.CrossTrackError, sent, h, g.DisplayTrack?.Points, e, n);
                    if (Math.Abs(off) > 0.4) Find(t, "beside the line", $"{off:F2} m (shown {g.CrossTrackError:F2}) {quiet:F0} s after anything happened, {v * 3.6:F1} km/h, pass {g.HowManyPathsAway}");
                    if (Math.Abs(sent - lastAngle) > 8 * (season?.FixEvery ?? 1)) Find(t, "the angle jumps", $"{lastAngle:F1} to {sent:F1}");
                    if (Math.Sign(sent - lastExtreme) != 0 && Math.Abs(sent - lastExtreme) > 9) { flips = t - extremeT < 6 ? flips + 1 : 0; lastExtreme = sent; extremeT = t; if (flips > 8) { Find(t, "weaves", $"steering swings over 9 degrees, {off:F2} m off, {v * 3.6:F1} km/h"); flips = 0; } }
                }
                else { flips = 0; lastExtreme = sent; }
                trace?.AppendLine(FormattableString.Invariant($"{t:F1} e {e:F2} n {n:F2} h {Deg(hd):F3} seen {r.Heading:F3} v {v * 3.6:F2} off {off:F4} shown {g.CrossTrackError:F3} sent {sent:F1} mpc {pipeline.Guidance.Smart.MpcShare:F1} bend {pipeline.Guidance.Smart.BendAhead:F3} reads {reading:F1} wheel {wheel:F3} pass {g.HowManyPathsAway} same {g.IsHeadingSameWay} {(inTurn ? "TURN" : "")} {(floating ? "FLOAT" : "")} roll {r.RollDegrees:F1}/{lean:F1} in {inside:F0} rut {season?.Tracks?.PullDeg ?? 0:F2} {r.YouTurnNotice} {turnState} learnt {cfg.SmartSteering.Learnt.OffsetDeg:F2} centre {cfg.SmartSteering.Learnt.CentreM * 100:F0} motor {cfg.SmartSteering.Learnt.MotorDelayS:F2}/{cfg.SmartSteering.Learnt.MotorAnswerPerS:F1} play {cfg.SmartSteering.Learnt.HiddenPlayDeg:F2} turning {cfg.SmartSteering.Learnt.TurnShare} rate {cfg.SmartSteering.Learnt.GearRightDegS:F0}/{cfg.SmartSteering.Learnt.GearLeftDegS:F0} dead {cfg.SmartSteering.Learnt.GearDelayS:F2} answer {cfg.SmartSteering.Learnt.GearAnswerPerS:F1}"));
                lastAngle = sent;
            }
            else
            {
                if (engaged && t - quietSince > 10 && Math.Abs(v) > 0.3) Find(t, "AutoSteer on and no guidance", r.StatusMessage ?? "");
                trace?.AppendLine(FormattableString.Invariant($"{t:F1} e {e:F2} n {n:F2} h {Deg(hd):F1} seen {r.Heading:F1} v {v * 3.6:F1} by hand {handWheel:F1} shown {g?.HowManyPathsAway} engaged {engaged} rev {r.IsReverse} in {inside:F0} {r.YouTurnNotice}"));
            }
            lastHeading = h;
        }
        pipeline.Stop();
        gps.Stop();
        season?.End(boundary, headLine is { Count: > 2 } && job == Job.Lines ? headLine : null);
        // (caught and logged by the program, which goes on: without this nobody would hear of it)
        rep.Findings.AddRange(failed);
        _failed.AddRange(failed);
        return rep;
    }

    private readonly List<Finding> _failed = new();

    /// <summary>However well it drove: nothing in the program may have failed.</summary>
    [TearDown]
    public void Nothing_in_the_program_failed()
    {
        var failed = _failed.Select(f => FormattableString.Invariant($"{f.Seed}, {f.T:F1} s: {f.Detail}")).ToList();
        _failed.Clear();
        Assert.That(failed, Is.Empty);
    }

    /// <summary>How far from the line, whichever side (m).</summary>
    private static double FromLine(IReadOnlyList<Vec3> line, double e, double n)
    {
        double best = double.MaxValue;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var a = line[i]; var b = line[i + 1];
            double de = b.Easting - a.Easting, dn = b.Northing - a.Northing, l2 = de * de + dn * dn;
            double u = l2 < 1e-9 ? 0 : Math.Clamp(((e - a.Easting) * de + (n - a.Northing) * dn) / l2, 0, 1);
            double x = a.Easting + u * de - e, y = a.Northing + u * dn - n;
            best = Math.Min(best, x * x + y * y);
        }
        return Math.Sqrt(best);
    }

    /// <summary>Whether the line bends tighter than the radius within 15 m of here.</summary>
    private static bool TighterThan(double radius, IReadOnlyList<Vec3> line, double e, double n)
    {
        const double chord = 4;
        var near = line.Where(p => Math.Sqrt((p.Easting - e) * (p.Easting - e) + (p.Northing - n) * (p.Northing - n)) < 15 + chord).ToList();
        for (int i = 0; i < near.Count; i++)
        {
            int j = i, k;
            while (j < near.Count && Far(near[i], near[j]) < chord) j++;
            for (k = j; k < near.Count && Far(near[j], near[k]) < chord; ) k++;
            if (k >= near.Count) break;
            double a = Math.Atan2(near[j].Easting - near[i].Easting, near[j].Northing - near[i].Northing), b = Math.Atan2(near[k].Easting - near[j].Easting, near[k].Northing - near[j].Northing);
            if (Math.Abs(Math.IEEERemainder(b - a, 2 * Math.PI)) > chord / radius) return true;
        }
        return false;
        static double Far(Vec3 a, Vec3 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));
    }

    /// <summary>How far inside the ring (m), negative outside.</summary>
    private static double Inside(IReadOnlyList<Vec2> ring, double e, double n)
    {
        bool inside = false;
        double best = double.MaxValue;
        for (int a = 0, b = ring.Count - 1; a < ring.Count; b = a++)
        {
            double ae = ring[a].Easting, an = ring[a].Northing, be = ring[b].Easting, bn = ring[b].Northing;
            if ((an > n) != (bn > n) && e < (be - ae) * (n - an) / (bn - an) + ae) inside = !inside;
            double de = be - ae, dn = bn - an, k = Math.Clamp(((e - ae) * de + (n - an) * dn) / Math.Max(1e-9, de * de + dn * dn), 0, 1);
            best = Math.Min(best, Math.Sqrt((ae + k * de - e) * (ae + k * de - e) + (an + k * dn - n) * (an + k * dn - n)));
        }
        return inside ? best : -best;
    }

    /// <summary>Tractors that swung metres out of their U-turns and were left beside the fence, unsaid.</summary>
    [TestCase(54, SteerMethod.PurePursuit)]
    [TestCase(41, SteerMethod.PurePursuit)]
    [TestCase(70, SteerMethod.Hybrid)]
    [TestCase(41, SteerMethod.Hybrid)]
    public void Slow_wheels_drive_their_U_turns_to_the_end(int seed, SteerMethod method)
    {
        var r = Work(seed, 600, null, method);
        TestContext.Out.WriteLine($"{r.Turns} turns, rms {r.TurnRms:F2} m; the line {r.Rms:F3} m | {r.Setup}");
        foreach (var f in r.Findings) TestContext.Out.WriteLine($"{f.T:F0} s {f.What}: {f.Detail}");
        Assert.That(r.Turns, Is.GreaterThan(0));
        Assert.That(r.TurnsLost, Is.Zero);
        Assert.That(r.Findings.Where(f => f.What.Contains("out of the field")), Is.Empty);
    }

    /// <summary>No fix for 4 s in the middle of a U-turn: metres out of it the turn is given up, and the operator is told.</summary>
    [Test]
    public void A_U_turn_given_up_in_the_middle_is_told()
    {
        var r = Work(387, 600, null, SteerMethod.Mpc);
        var left = r.Findings.Where(f => f.What == "U-turn left unfinished").ToList();
        foreach (var f in r.Findings) TestContext.Out.WriteLine($"{f.T:F0} s {f.What}: {f.Detail}");
        Assume.That(left, Is.Not.Empty);
        Assert.That(left.Select(f => f.Detail), Has.All.Contain("U-turn left: too far beside its path"));
    }

    /// <summary>A recorded route and the contour are followed as a line is: their own look-ahead ran decimetres beside them.</summary>
    [TestCase(2, Job.Route)]
    [TestCase(14, Job.Route)]
    [TestCase(25, Job.Route)]
    [TestCase(37, Job.Route)]
    [TestCase(15, Job.Contour)]
    [TestCase(29, Job.Contour)]
    public void A_route_and_the_contour_are_held_like_a_line(int seed, object job)
    {
        var r = Work(seed, 400, null, null, (Job)job);
        TestContext.Out.WriteLine($"{r.Rms:F3} m | {r.Setup}");
        Assert.That(r.Held, Has.Count.GreaterThan(500));
        Assert.That(r.Rms, Is.LessThan(0.2));
    }

    /// <summary>
    /// Laps along the boundary go into the field's corners as far as the tractor can be steered round them
    /// (ConfigurationStore.PassCornerRadius). As wide as the U-turns, they stayed 1.25 and 1.9 m from where these two should be.
    /// </summary>
    [TestCase(505, 0.6)]
    [TestCase(556, 1.0)]
    public void Laps_along_the_boundary_go_into_its_corners(int seed, double most)
    {
        var r = Work(seed, 600, null, SteerMethod.Auto, Job.Ring);
        double inCorner = Share(r.InCorner, 0.95), between = Share(r.Between, 0.95);
        TestContext.Out.WriteLine($"in the corners {inCorner:F2} m, between them {between:F2} m | {r.Setup}");
        Assert.That(r.InCorner, Has.Count.GreaterThan(200));
        Assert.That(inCorner, Is.LessThan(most));
        Assert.That(between, Is.LessThan(0.1));
    }

    private static double Share(List<double> x, double part) => x.Count == 0 ? double.NaN : x.Order().ElementAt((int)Math.Min(x.Count - 1, part * x.Count));

    [Test, Explicit("looks for faults, run by name; ROUGH_SEEDS=from-to, ROUGH_TRACE=seed")]
    public void LookForFaults()
    {
        string dir = TestContext.CurrentContext.WorkDirectory;
        if (int.TryParse(Environment.GetEnvironmentVariable("ROUGH_TRACE"), out int one))
        {
            var sb = new StringBuilder();
            var r = Work(one, 600, sb, Enum.TryParse(Environment.GetEnvironmentVariable("ROUGH_METHOD"), out SteerMethod sm) ? sm : null,
                Enum.TryParse(Environment.GetEnvironmentVariable("ROUGH_JOB"), out Job job) ? job : Job.Lines);
            File.WriteAllText(Path.Combine(dir, $"rough-trace-{one}.txt"), r.Setup + "\n" + sb);
            foreach (var f in r.Findings) TestContext.Out.WriteLine($"{f.T:F1} s {f.What}: {f.Detail}");
            return;
        }
        var range = (Environment.GetEnvironmentVariable("ROUGH_SEEDS") ?? "1-20").Split('-').Select(int.Parse).ToArray();
        var text = new StringBuilder();
        for (int s = range[0]; s <= range[1]; s++)
        {
            Clock.Set(_clock = new TestClock());
            string line;
            try
            {
                var r = Work(s, 600, null, Enum.TryParse(Environment.GetEnvironmentVariable("ROUGH_METHOD"), out SteerMethod sm) ? sm : null,
                Enum.TryParse(Environment.GetEnvironmentVariable("ROUGH_JOB"), out Job job) ? job : Job.Lines);
                string laps = r.InCorner.Count + r.Between.Count == 0 ? "" : FormattableString.Invariant($"LAPS {s} {r.InCorner.Count} {Share(r.InCorner, 0.5):F3} {Share(r.InCorner, 0.95):F3} {Share(r.InCorner, 1):F3} {r.Between.Count} {Share(r.Between, 0.5):F3} {Share(r.Between, 0.95):F3} {Share(r.Between, 1):F3}\n");
                line = laps + FormattableString.Invariant($"{s}: rms {r.Rms * 100:F1} cm, turns {r.Turns} lost {r.TurnsLost} rms {r.TurnRms * 100:F0} cm, engaged {100 * r.Engaged / Math.Max(1, r.Fixes)} % | {r.Setup}\n") + string.Concat(r.Findings.Select(f => $"   ! {f.T:F0} s {f.What}: {f.Detail}\n"));
            }
            catch (Exception ex) { line = $"{s}: THROWS {ex}\n"; }
            text.Append(line);
        }
        File.WriteAllText(Path.Combine(dir, $"rough-{range[0]}.txt"), text.ToString());
    }
}
