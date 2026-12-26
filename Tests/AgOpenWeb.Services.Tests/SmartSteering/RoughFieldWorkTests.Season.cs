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
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using AgOpenWeb.Services.Tool;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    internal enum Ground { Good, Rough }

    /// <summary>
    /// The field work simulator on top of <see cref="Work"/>: the ground it works on, the tuner that learns from it, and
    /// an implement in sections whose valves answer late. What it does to the ground is kept on a grid of its own, from
    /// where the implement really is, and not from where the program believes it to be.
    /// </summary>
    internal sealed class Season
    {
        private const double Cell = 0.2, D = Math.PI / 180;
        public Ground Ground = Ground.Rough;
        /// <summary>The tuner on, from steering values as somebody might have left them.</summary>
        public bool Tune, WrongStart, Twin, WithImu;
        /// <summary>The same day for every version compared: what happens, when, and all the noise hang on the seed and the time
        /// alone. Otherwise a tractor steered a centimetre differently has other things happen to it from there on, and two
        /// versions are compared over two different days.</summary>
        public bool SameDay;
        public static Random Of(int seed, long moment) => new(unchecked((int)(((ulong)seed * 0x9E3779B97F4A7C15UL ^ (ulong)moment * 0xC2B2AE3D27D4EB4FUL) * 0xFF51AFD7ED558CCDUL >> 33)));
        /// <summary>The receiver: a message each this many tenths of a second (1: 10 Hz, 2: 5 Hz), and how unevenly they
        /// come in over the network (ms, one standard deviation; the clock shows it, the place in them does not).</summary>
        public int FixEvery = 1;
        /// <summary>How old a message is when it comes in, in messages (the receiver works on it, then sends it).</summary>
        public int FixesLate;
        private readonly Queue<GpsData> _sentOff = new();
        public GpsData? ComesIn(GpsData data)
        {
            if (FixesLate == 0) return data;
            _sentOff.Enqueue(data);
            return _sentOff.Count > FixesLate ? _sentOff.Dequeue() : null;
        }
        public double JitterMs;
        private double _late;
        /// <summary>How long after the message before this one comes in, for one sent <paramref name="dt"/> later.</summary>
        public double ArrivesAfter(double dt)
        {
            if (JitterMs <= 0) return dt;
            double late = Math.Min(0.8 * dt, Math.Abs(Math.Sqrt(-2 * Math.Log(1 - _own.NextDouble())) * Math.Cos(2 * Math.PI * _own.NextDouble())) * JitterMs / 1000);
            double after = dt + late - _late;
            _late = late;
            return after;
        }
        /// <summary>The boxes failing one after another, in place of the operator's doings.</summary>
        public Faults? Faults;
        /// <summary>How much it turned and steered on the line (deg/s, deg): to compare with recordings.</summary>
        public readonly List<double> Yaw = new(), Sent = new(), Shown = new();
        public double Softness => Ground == Ground.Good ? 0.15 : 1;
        public readonly List<(double T, double Off, bool Bend)> Off = new();
        public SteerAutoTuner? Tuner;
        public readonly List<string> Said = new();
        public double ValveS, LookAheadS, Kmh;
        // ---- what the implement left on the ground (%, of what it went over inside; m2) ----
        public double MissedPct, TwicePct, OutsideM2, MapWrongPct, WorkedHa;

        private Random _own = new(0);
        private ConfigurationStore _cfg = null!;
        private CoverageMapService _coverage = null!;
        private SectionControlService _sections = null!;
        private double _x0, _y0, _toolH = double.NaN, _toolE, _toolN, _countsAtStart, _offsetAtStart, _tick, _fixE, _fixN, _fixH, _fixV, _sinceFix;
        private int _nx, _ny;
        private bool[] _swept = null!;
        private float[] _first = null!;
        private byte[] _done = null!;
        private readonly Queue<ulong> _orders = new();
        private readonly HashSet<int> _bendAt = new();
        private double _bendT = -9, _heldT = -9, _heldH; private bool _bend;

        public void Shape(object machine, int seed)
        {
            var m = (Machine)machine;
            _own = new Random(seed * 7919 + 13);
            m.Kmh = Kmh = 3 + 15 * _own.NextDouble();
            if (Ground == Ground.Good) { m.Push *= 0.25; m.Slope = Math.Min(m.Slope, 2); m.Slide *= 0.3; }
            else m.Push = Math.Max(m.Push, 0.35);
            // (from fix to fix 0.23 to 0.26 cm on the recordings of Dec 2026, four days; here 0.16 to 0.48)
            m.GpsNoise *= 0.4;
            if (WithImu) (m.Imu, m.Dual) = (true, false);
            if (Environment.GetEnvironmentVariable("SEASON_KIND") is { Length: > 0 } kind) (m.Imu, m.Dual) = (kind is "imu" or "dual", kind == "dual");
            if (!Twin) return;
            // the machine the recordings were made with, by what they show of it (9 hours, Dec 2026)
            m.Dead = 0.15; m.Gain = 2.3; m.Rate = m.RateLeft = 22; m.ShareLeft = m.ShareRight = 0.7; m.YawLag = 0.1;
            m.Kmh = Kmh = 8.3; m.Wheelbase = m.WheelbaseSet = 2.8; m.Imu = true; m.Dual = false;
        }

        public void Settings(ConfigurationStore cfg, object machine, double width)
        {
            _cfg = cfg;
            cfg.SmartSteering.Calm = SmartSteeringConfig.DefaultCalm;
            cfg.SmartSteering.HorizonS = SmartSteeringConfig.DefaultHorizonS;
            cfg.SmartSteering.RtkBridge = true;
            cfg.AutoSteer.MaxSteerSpeed = 20;
            cfg.ActiveVehicleProfileName = "Season"; cfg.ActiveToolProfileName = "Season";
            int n = Math.Clamp((int)Math.Round(width / 1.5), 2, 8);
            cfg.NumSections = n;
            for (int i = 0; i < n; i++) cfg.Tool.SetSectionWidth(i, width / n * 100);
            ValveS = 0.1 + 1.1 * _own.NextDouble();
            LookAheadS = Math.Round(Math.Max(0, ValveS + 0.2 * (_own.NextDouble() - 0.5)), 1);   // measured by eye
            cfg.Tool.LookAheadOnSetting = LookAheadS; cfg.Tool.LookAheadOffSetting = Math.Min(LookAheadS, 0.8 * LookAheadS + 0.05);
            if (WrongStart)
            {
                cfg.AutoSteer.ProportionalGain = 15 + _own.Next(90);
                cfg.Guidance.GoalPointLookAheadHold = 2.5 + 4 * _own.NextDouble();
            }
            _countsAtStart = cfg.AutoSteer.CountsPerDegree; _offsetAtStart = cfg.AutoSteer.WasOffset;
        }

        /// <summary>The module's own sums: what the tuner sets reaches the wheels through them.</summary>
        public double ReadScale => _countsAtStart / _cfg.AutoSteer.CountsPerDegree;
        public double ReadShift => (_cfg.AutoSteer.WasOffset - _offsetAtStart) / _cfg.AutoSteer.CountsPerDegree;
        public double GainFactor => _cfg.AutoSteer.ProportionalGain / 50.0;

        public void Begin(ConfigurationStore cfg, IReadOnlyList<Vec2> fence, CoverageMapService coverage, SectionControlService sections, LocalPlane plane)
        {
            _coverage = coverage; _sections = sections;
            sections.TickHz = 1 / 0.05;
            sections.MasterState = SectionMasterState.Auto;
            _x0 = fence.Min(p => p.Easting) - 20; _y0 = fence.Min(p => p.Northing) - 20;
            _nx = (int)((fence.Max(p => p.Easting) + 20 - _x0) / Cell); _ny = (int)((fence.Max(p => p.Northing) + 20 - _y0) / Cell);
            _swept = new bool[_nx * _ny]; _done = new byte[_nx * _ny]; _first = new float[_nx * _ny];
            for (int i = 0; i < (int)Math.Round(ValveS / 0.05); i++) _orders.Enqueue(0);
            if (!Tune) return;
            Tuner = new SteerAutoTuner(cfg, () => { });
            Tuner.Changed += s => Said.Add(s.ToString());
            Tuner.SetOn(true);
        }

        public void Fix(GpsCycleResult r, ToolPositionService tool)
        {
            _fixE = r.Easting; _fixN = r.Northing; _fixH = r.Heading * D; _fixV = r.IsReverse ? -r.Speed : r.Speed; _sinceFix = 0;
            _tool = tool;
            if (r.Steer is { } s) Tuner?.Feed(s);
        }
        private ToolPositionService? _tool;
        private ulong _open;

        /// <summary>A hundredth of a second of the real machine.</summary>
        public void Step(double t, double e, double n, double h, double v, GpsCycleResult? seen)
        {
            var c = _cfg.Tool;
            double hitchE = e - Math.Sin(h), hitchN = n - Math.Cos(h);   // (a metre behind the axle, as it is set)
            if (c.IsToolTrailing)
            {
                double l = c.TrailingHitchLength;
                if (double.IsNaN(_toolH)) _toolH = h; else _toolH = Math.Atan2(hitchE - _toolE, hitchN - _toolN);
                _toolE = hitchE - Math.Sin(_toolH) * l; _toolN = hitchN - Math.Cos(_toolH) * l;
            }
            else { _toolH = h; _toolE = hitchE; _toolN = hitchN; }
            if (_tool == null) return;
            _sinceFix += 0.01; _tick += 0.01;
            if (_tick < 0.05 - 1e-9) return;
            _tick = 0;
            // between two fixes the program carries the place on by the speed
            double ahead = _fixV * Math.Min(_sinceFix, 0.3);
            _tool.Update(new Vec3(_fixE + Math.Sin(_fixH) * ahead, _fixN + Math.Cos(_fixH) * ahead, _fixH), _fixH);
            _sections.Update(_tool.ToolPosition, _tool.ToolHeading, _fixH, _fixV);
            _orders.Enqueue(_sections.GetSectionBits64());
            _open = _orders.Dequeue();
            if (v < 0.05) return;
            double width = c.Width, ce = Math.Cos(_toolH), cn = -Math.Sin(_toolH);
            int sectionsN = _cfg.NumSections;
            for (double along = 0; along < v * 0.05; along += Cell * 0.7)
                for (double x = -width / 2 + 0.05; x < width / 2; x += 0.12)
                {
                    int ix = (int)((_toolE - Math.Sin(_toolH) * along + ce * x - _x0) / Cell), iy = (int)((_toolN - Math.Cos(_toolH) * along + cn * x - _y0) / Cell);
                    if (ix < 0 || iy < 0 || ix >= _nx || iy >= _ny) continue;
                    int k = ix * _ny + iy;
                    _swept[k] = true;
                    if ((_open & (1UL << Math.Min(sectionsN - 1, (int)((x + width / 2) / width * sectionsN)))) == 0) continue;
                    if (_done[k] == 0) { _done[k] = 1; _first[k] = (float)t; }
                    else if (t - _first[k] > 8) _done[k] = 2;
                }
        }

        public void Held(double t, double off, double shown, double sent, double h, IReadOnlyList<Vec3>? line, double e, double n)
        {
            if (t - _heldT < 0.15) Yaw.Add(Math.IEEERemainder(h - _heldH, 2 * Math.PI) / D / (t - _heldT));
            _heldT = t; _heldH = h; Sent.Add(sent);
            if (t - _bendT > 0.95) { _bendT = t; _bend = line is { Count: > 4 } && TighterThan(200, line, e, n); }
            Off.Add((t, off, _bend));
            Shown.Add(shown);
        }

        public void End(Boundary boundary, IReadOnlyList<Vec3>? inner)
        {
            var ring = (inner?.Select(p => new Vec2(p.Easting, p.Northing)) ?? boundary.OuterBoundary!.Points.Select(p => new Vec2(p.Easting, p.Northing))).ToList();
            var holes = boundary.InnerBoundaries.Select(b => b.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList()).ToList();
            long swept = 0, missed = 0, twice = 0, outside = 0, done = 0, wrong = 0;
            for (int ix = 0; ix < _nx; ix++) for (int iy = 0; iy < _ny; iy++)
            {
                int k = ix * _ny + iy;
                if (!_swept[k]) continue;
                double e = _x0 + (ix + 0.5) * Cell, n = _y0 + (iy + 0.5) * Cell;
                if (_done[k] > 0) done++;
                if (Among(ring, e, n) && !holes.Any(q => Among(q, e, n)))
                {
                    swept++;
                    if (_done[k] == 0) missed++;
                    if (_done[k] == 2) twice++;
                    if ((_done[k] > 0) != _coverage.IsPointCovered(e, n)) wrong++;
                }
                else if (_done[k] > 0) outside++;
            }
            if (swept == 0) return;
            MissedPct = 100.0 * missed / swept; TwicePct = 100.0 * twice / swept; MapWrongPct = 100.0 * wrong / swept;
            OutsideM2 = outside * Cell * Cell; WorkedHa = done * Cell * Cell / 1e4;
        }

        private static bool Among(List<Vec2> ring, double e, double n)
        {
            bool inside = false;
            for (int a = 0, b = ring.Count - 1; a < ring.Count; b = a++)
                if ((ring[a].Northing > n) != (ring[b].Northing > n) && e < (ring[b].Easting - ring[a].Easting) * (n - ring[a].Northing) / (ring[b].Northing - ring[a].Northing) + ring[a].Easting) inside = !inside;
            return inside;
        }

        public static double P95(IEnumerable<double> off)
        {
            var a = off.Select(Math.Abs).OrderBy(x => x).ToList();
            return a.Count == 0 ? double.NaN : a[(int)(a.Count * 0.95)];
        }
    }

    /// <summary>
    /// Machines with play, a slow motor, a sensor a little out and a push from the implement, at 3 to 18 km/h: how much of the time
    /// the tractor itself, not only what is shown of it, is within 3 cm of the line. (49 % over 36 of them before the play behind the sensor and the
    /// motor's own answer were in the plan; 89 with it; with nothing but the antenna's and the roll sensor's own error it would be 96.)
    /// </summary>
    [TestCase(Ground.Good, 0.03, 0.82)]
    [TestCase(Ground.Rough, 0.06, 0.86)]
    public void Machines_that_are_not_perfect_are_held_on_the_line(object ground, double within, double share)
    {
        int held = 0, all = 0;
        foreach (int seed in new[] { 2002, 2005, 2007, 2010, 2014, 2018 })
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { Ground = (Ground)ground, WithImu = true };
            Work(seed, 400, null, SteerMethod.Hybrid, Job.Lines, season);
            var straight = season.Off.Where(o => !o.Bend).ToList();
            held += straight.Count(o => Math.Abs(o.Off) <= within);
            all += straight.Count;
            TestContext.Out.WriteLine($"{seed}: {season.Kmh:F1} km/h, {100.0 * straight.Count(o => Math.Abs(o.Off) <= within) / Math.Max(1, straight.Count):F1} % of {straight.Count}");
        }
        TestContext.Out.WriteLine($"all: {100.0 * held / all:F1} %");
        Assert.That(all, Is.GreaterThan(2000));
        Assert.That((double)held / all, Is.GreaterThan(share));
    }

    /// <summary>
    /// The motor set to a third of what it needs: the tractor weaves half a metre wide and no angle is ever held, which the motor's
    /// tuner waited for. It is made strong enough within minutes, and the line is held.
    /// (With LQR alone: hybrid steering holds the line within 17 cm even with such a motor, since MPC plans with how it answers.)
    /// </summary>
    [TestCase(753, SteerMethod.Lqr, true)]
    [TestCase(749, SteerMethod.Hybrid, false)]
    [TestCase(753, SteerMethod.Hybrid, false)]
    public void The_tuner_makes_a_weak_motor_strong_enough_while_the_tractor_weaves(int seed, SteerMethod method, bool weaves)
    {
        double Last(bool tune)
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { WithImu = true, WrongStart = true, Tune = tune };
            Work(seed, 1200, null, method, Job.Lines, season);
            TestContext.Out.WriteLine($"{seed} tuner {tune}: {100 * Season.P95(season.Off.Where(o => !o.Bend && o.T > 600).Select(o => o.Off)):F1} cm; {string.Join(" / ", season.Said)}");
            return Season.P95(season.Off.Where(o => !o.Bend && o.T > 600).Select(o => o.Off));
        }
        if (weaves) Assert.That(Last(false), Is.GreaterThan(0.2), "the case is worth testing only when it weaves");
        Assert.That(Last(true), Is.LessThan(0.1));
    }

    /// <summary>
    /// A motor that eases softly onto its angle, at 12 to 16 km/h: MPC planned with one longer dead time and full speed after it
    /// and swung 14 to 26 cm to either side by itself. With the motor's own dead time and answer it holds the line.
    /// (20 minutes: in 400 s there were 9 s of straight for one of them, and 29 cm or 11 was a matter of luck.)
    /// </summary>
    [TestCase(9018)]
    [TestCase(9042)]
    [TestCase(9032)]
    public void A_soft_motor_does_not_swing_with_MPC(int seed)
    {
        Clock.Set(_clock = new TestClock());
        var season = new Season { WithImu = true };
        Work(seed, 1200, null, SteerMethod.Mpc, Job.Lines, season);
        Assert.That(season.Off.Count(o => !o.Bend), Is.GreaterThan(400), "enough of the straight to judge by");
        double p95 = Season.P95(season.Off.Where(o => !o.Bend).Select(o => o.Off));
        TestContext.Out.WriteLine($"{seed}: {season.Kmh:F1} km/h, {100 * p95:F1} cm");
        Assert.That(p95, Is.LessThan(0.13));
    }

    /// <summary>
    /// A steering that needs five seconds and more from lock to lock: the turn was seen only once the tractor was on it, begun
    /// from straight wheels, and left 4 to 6 m beside its path. Now the path ahead goes over into the turn before it begins.
    /// </summary>
    [TestCase(3020)]
    [TestCase(3049)]
    public void A_slow_motor_holds_the_U_turn(int seed)
    {
        Clock.Set(_clock = new TestClock());
        var r = Work(seed, 480, null, SteerMethod.Hybrid, Job.Lines, new Season { WithImu = true, Tune = true });
        TestContext.Out.WriteLine($"{r.Setup}\n{r.Turns} turns, {r.TurnsLost} left, rms {r.TurnRms:F2} m, most {r.InTurn.Max(Math.Abs):F1} m");
        Assert.That(r.Turns, Is.GreaterThanOrEqualTo(3));
        Assert.That(r.TurnsLost, Is.Zero);
        Assert.That(r.TurnRms, Is.LessThan(1.0));
    }

    /// <summary>Whole stretches of work, one line for each: SEASON=from-to, SEASON_S=seconds, SEASON_TUNE=1, SEASON_METHOD, SEASON_GROUND,
    /// SEASON_FIXEVERY=2 (5 Hz), SEASON_JITTER=ms, SEASON_LATE=messages.</summary>
    [Test, Explicit("measures, run by name")]
    public void MeasureSeason()
    {
        string Env(string name, string or) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : or;
        var range = Env("SEASON", "1-4").Split('-').Select(int.Parse).ToArray();
        double seconds = double.Parse(Env("SEASON_S", "1200"));
        var text = new StringBuilder();
        for (int s = range[0]; s <= range[1]; s++)
            foreach (var ground in Env("SEASON_GROUND", "Good,Rough").Split(',').Select(Enum.Parse<Ground>))
            {
                Clock.Set(_clock = new TestClock());
                var season = new Season { Ground = ground, Tune = Env("SEASON_TUNE", "0") == "1", WrongStart = Env("SEASON_WRONG", "0") == "1", Twin = Env("SEASON_TWIN", "0") == "1", SameDay = Env("SEASON_SAMEDAY", "0") == "1",
                    FixEvery = int.Parse(Env("SEASON_FIXEVERY", "1")), JitterMs = double.Parse(Env("SEASON_JITTER", "0")), FixesLate = int.Parse(Env("SEASON_LATE", "0")) };
                try
                {
                    var trace = Env("SEASON_TRACE", "0") == "1" ? new StringBuilder() : null;
                    var r = Work(s, seconds, trace, Enum.Parse<SteerMethod>(Env("SEASON_METHOD", "Hybrid")), Enum.Parse<Job>(Env("SEASON_JOB", "Lines")), season);
                    double Sd(IEnumerable<double> v) { var a = v.ToList(); if (a.Count == 0) return double.NaN; double mid = a.Average(); return Math.Sqrt(a.Average(x => (x - mid) * (x - mid))); }
                    int Within(bool bend, double limit) => season.Off.Count(o => o.Bend == bend && Math.Abs(o.Off) <= limit);
                    double P95(List<double> v) { if (v.Count == 0) return double.NaN; var a = v.Select(x => Math.Abs(x) * 100).OrderBy(x => x).ToList(); return a[(int)(a.Count * 0.95)]; }
                    double Part(bool bend, double from, double to) => 100 * Season.P95(season.Off.Where(o => o.Bend == bend && o.T >= from && o.T < to).Select(o => o.Off));
                    text.Append(FormattableString.Invariant($"{s};{ground};{season.Kmh:F1};{Part(false, 0, 1e9):F1};{Part(true, 0, 1e9):F1};{Part(false, 0, seconds / 3):F1};{Part(false, seconds * 2 / 3, 1e9):F1};{season.Off.Count(o => !o.Bend)};{season.Off.Count(o => o.Bend)};{season.MissedPct:F2};{season.TwicePct:F2};{season.OutsideM2:F0};{season.MapWrongPct:F2};{season.WorkedHa:F2};{season.ValveS:F2};{r.Turns};{r.TurnsLost};{r.TurnRms * 100:F0};{string.Join(" / ", r.Findings.Select(f => f.What))};{r.Setup.Replace(';', ',')};{string.Join(" / ", season.Said)};{Sd(season.Off.Select(o => o.Off * 100)):F2};{Sd(season.Yaw):F2};{Sd(season.Sent):F2};{Within(false, 0.03)};{Within(false, 0.06)};{Within(true, 0.06)};{Within(true, 0.12)};{(season.Off.Count > 0 ? season.Off.Average(o => o.Off) * 100 : double.NaN):F2};{P95(season.Shown):F2};{P95(season.Off.Select((o, i) => o.Off - season.Shown[i]).ToList()):F2};{season.Off.Where((o, i) => Math.Abs(o.Off - season.Shown[i]) <= (ground == Ground.Good ? 0.03 : 0.06)).Count()}\n"));
                    if (trace != null) File.WriteAllText(Path.Combine(Env("SEASON_DIR", "."), $"trace-{s}-{ground}.txt"), r.Setup + "\n" + trace);
                    foreach (var f in r.Findings) text.Append($"! {s} {ground} {f.T:F0} s {f.What}: {f.Detail}\n");
                }
                catch (Exception ex) { text.Append($"{s};{ground};THROWS {ex}\n"); }
            }
        File.WriteAllText(Path.Combine(Env("SEASON_DIR", TestContext.CurrentContext.WorkDirectory), $"season-{range[0]}.txt"), text.ToString());
    }
}
