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
        /// <summary>
        /// What turns a tractor besides its wheels, as measured over 10 hours of real work: short knocks that are gone within half
        /// a second (0.19 degrees a second), and the rocking on its tyres about 1.45 times a second (0.40). Null: a push that
        /// lasts some seconds, as from soft ground under one wheel.
        /// </summary>
        /// <summary>SEASON_FIELD=1: as on the recordings (LikeTheField), and the speed wanders as little as there.</summary>
        public bool RealField = Environment.GetEnvironmentVariable("SEASON_FIELD") == "1";
        public Shaking? Shakes = Environment.GetEnvironmentVariable("SEASON_REAL") == "1" ? new Shaking() : null;
        public sealed class Shaking
        {
            private double _knock, _rock, _rockBefore;
            /// <summary>One tenth of a second; returns the turning (rad/s).</summary>
            public double Step(double much, double a, double b)
            {
                double keep = Math.Exp(-0.1 / 0.5), hold = 0.872;
                _knock = _knock * keep + a * 0.19 * Math.Sqrt(1 - keep * keep);
                (_rock, _rockBefore) = (2 * hold * Math.Cos(2 * Math.PI * 1.45 * 0.1) * _rock - hold * hold * _rockBefore + b * 0.40 / 1.956, _rock);
                return (_knock + _rock) * much * Math.PI / 180;
            }
        }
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
        /// <summary>How fast the wheels were moved on the line (deg/s, each fix's mean): what wears the motor.</summary>
        public readonly List<double> WheelsDegS = new();
        private double _angle = double.NaN, _travel, _travelAtHeld;
        public double Softness => Ground == Ground.Good ? 0.15 : 1;
        public readonly List<(double T, double Off, bool Bend)> Off = new();
        public SteerAutoTuner? Tuner;
        public readonly List<string> Said = new();
        public double ValveS, LookAheadS, Kmh;
        // ---- what the implement left on the ground (%, of what it went over inside; m2) ----
        public double MissedPct, TwicePct, OutsideM2, MapWrongPct, WorkedHa;

        /// <summary>The sprung cab with the antenna on its roof, and the box in it that is not quite fixed (null: stiff and fixed).</summary>
        public CabAndBox? Cab;
        /// <summary>Old wheel tracks (null: none), and corrections that come late (null: always in time).</summary>
        public Ruts? Tracks;
        public Link? Corrections;
        /// <summary>The unevenness of the ground under the wheels (null: a plane that slopes).</summary>
        internal Uneven? Humps;
        /// <summary>Potholes and tracks that are crossed (null: none).</summary>
        internal Holes? Drops;

        /// <summary>One of the real things that go wrong, SEASON_...: as the environment says; with SEASON_ALL=1 all of them, but for those set to 0.</summary>
        // SEASON_CHEAT: what is taken out of it, to see what costs the accuracy. g the receiver's noise, h and r the heading's and
        // the roll's errors, q the ground's pushes, f the implement's pull, c and t what a slope does, u an uneven motor; m a quick
        // motor, d no dead time
        internal static bool Cheat(char what) => _cheats.Contains(what);
        private static readonly string _cheats = Environment.GetEnvironmentVariable("SEASON_CHEAT") ?? "";
        public static string Real(string what, string all = "1") => Environment.GetEnvironmentVariable("SEASON_" + what) is { Length: > 0 } s ? s == "0" ? "" : s
            : Environment.GetEnvironmentVariable("SEASON_ALL") == "1" ? all : "";

        /// <summary>
        /// A cab on springs leans out of a bend and down a slope further than the tractor under it, and swings on after a bump; the
        /// antenna on its roof goes with it. The box with the IMU gives way when somebody leans on it or presses its button, and does
        /// not come back quite to where it was: from then on it tells another lean, and another heading.
        /// Its springs give a few centimetres only, about 0.65 m beside the middle, and then it stands on its rubber stops: 3 to 5
        /// degrees at the most. How far it leans in a pull follows from how fast it swings (a stiffer spring leans less).
        /// </summary>
        public sealed class CabAndBox
        {
            private readonly Random _r;
            private readonly double _softDegPerG, _rad, _damp, _along, _stop, _loose, _rattle;
            private readonly bool _onTheFrame;   // the box under the cab: it does not see the cab swing
            private readonly double _pullShare, _pullLag;   // how much of the pull in a bend the IMU takes for a lean
            private double _pull;
            private double _speed, _rock, _lastH = double.NaN, _touchT, _touchEnd = -1, _pushRoll, _pushTurn;
            /// <summary>The cab against the tractor (deg, + : the right side lower), and where the box stands now.</summary>
            public double CabDeg, BoxRoll, BoxTurn;
            public double MostCab, MostBox;

            public CabAndBox(int seed)
            {
                _r = Of(seed, 77);
                double U(double a, double b) => a + _r.NextDouble() * (b - a);
                double soft = U(0.7, 1.3), hz = U(1, 1.8);
                _softDegPerG = soft * 11.4 / (hz * hz); _rad = 2 * Math.PI * hz; _damp = U(0.15, 0.4); _along = U(1.2, 2.2); _stop = U(2.5, 4.5);
                _loose = U(0, 0.5); if (Environment.GetEnvironmentVariable("SEASON_BOX") == "fixed") _loose = 0;   // (screwed down: what a loose one costs)
                _rattle = 0.4 * _loose; _onTheFrame = _r.Next(4) == 0;
                _touchT = U(40, 300); _pullShare = Environment.GetEnvironmentVariable("SEASON_PULL") == "0" ? 0 * U(0, 0.6) : U(0, 0.6); _pullLag = U(0.2, 1);
            }

            public void Step(double t, double dt, double leanDeg, double h, double v, double bumpDeg)
            {
                double yaw = double.IsNaN(_lastH) ? 0 : (h - _lastH) / dt;
                _lastH = h;
                _pull += (v * yaw / 9.81 - _pull) * dt / (_pullLag + dt);
                double wants = _softDegPerG * (Math.Sin(leanDeg * D) - v * yaw / 9.81);
                // the tractor rocks under it and throws its floor sideways too: that much more than it turns it
                double under = _along * (bumpDeg - _rock) / dt;
                _rock = bumpDeg;
                for (int i = 0; i < 10; i++)
                {
                    double over = CabDeg - Math.Clamp(CabDeg, -_stop, _stop);
                    _speed += (_rad * _rad * (wants - CabDeg - 10 * over) - 2 * _damp * _rad * (over != 0 ? 4 : 1) * (_speed - under)) * dt / 10;
                    CabDeg += (_speed - under) * dt / 10;
                }
                double a = _r.NextDouble(), b = _r.NextDouble(), c = _r.NextDouble(), d = _r.NextDouble();
                if (t > _touchT)
                {
                    _touchT = t + 60 + 340 * a; _touchEnd = t + 0.3 + 1.2 * b;
                    _pushRoll = (c - 0.5) * 6 * _loose; _pushTurn = (d - 0.5) * 6 * _loose;
                    BoxRoll = Math.Clamp(BoxRoll + (a - 0.5) * 1.6 * _loose, -1, 1); BoxTurn = Math.Clamp(BoxTurn + (b - 0.5) * 2 * _loose, -2, 2);
                }
                MostCab = Math.Max(MostCab, Math.Abs(CabDeg)); MostBox = Math.Max(MostBox, Math.Abs(BoxRoll));
                _shake = (a + b + c + d - 2) * _rattle;
                _pressed = t < _touchEnd;
            }
            private double _shake; private bool _pressed;
            // (one of the box's faults left out, to see what each costs: tilt, turn, shake or press)
            private readonly string _without = Environment.GetEnvironmentVariable("SEASON_BOXNO") ?? "";
            private double Unless(string what, double v) => _without == what ? 0 : v;

            public double SeenRoll => (_onTheFrame ? 0 : CabDeg) + Unless("tilt", BoxRoll) + Unless("shake", _shake) + (_pressed ? Unless("press", _pushRoll) : 0) - _pullShare * Math.Atan(_pull) / D;
            public double SeenTurn => Unless("turn", BoxTurn) + (_pressed ? Unless("press", _pushTurn) : 0);
        }

        /// <summary>What years of work and a hurried morning leave on a tractor (null: nothing).</summary>
        public Worn? Wear;

        /// <summary>
        /// A battery and cables that sag when the lights, the fan or the hydraulics take their share: the steering motor turns slower
        /// for a while. Two tyres that do not hold the same air: the tractor leans, and pulls to one side, more so on soft ground.
        /// And a hitch with play: the implement wanders between its stops, down the slope and with the draft.
        /// </summary>
        public sealed class Worn
        {
            private readonly Random _r;
            private readonly double _volts, _sag, _air, _play;
            private double _nextSag, _sagEnd = -1, _low, _wander;
            /// <summary>The share of its speed the motor has now; how far the implement hangs to the right (m).</summary>
            public double MotorShare = 1, HitchM;
            public double LeanDeg => _air * 0.5;

            public Worn(int seed)
            {
                _r = Of(seed, 78);
                double U(double a, double b) => a + _r.NextDouble() * (b - a);
                _volts = U(0.8, 1); _sag = U(0, 0.45); _air = U(-1, 1); _play = U(0, 0.05); _nextSag = U(30, 120);
            }

            /// <summary>What the tyres turn the tractor by (rad/m): up to a third of a degree of wheel, twice that on soft ground.</summary>
            public double PullPerM(double soft) => _air * 0.002 * (1 + soft);

            public void Step(double t, double dt, double leanDeg, double v)
            {
                double a = _r.NextDouble(), b = _r.NextDouble(), c = _r.NextDouble();
                if (t > _nextSag) { _sagEnd = t + 1 + 7 * a; _nextSag = t + 20 + 200 * b; _low = _sag * (0.4 + 0.6 * c); }
                MotorShare += (_volts * (t < _sagEnd ? 1 - _low : 1) - MotorShare) * dt / (0.3 + dt);
                _wander += -_wander * dt / 4 + (a - 0.5) * 0.35 * Math.Sqrt(dt) * Math.Min(1, Math.Abs(v));
                HitchM = _play * Math.Clamp(_wander * 2 + leanDeg / 4, -1, 1);
            }
        }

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
            _seed = seed;
            if (Real("CAB") == "1") Cab = new CabAndBox(seed);
            if (Real("RUTS") is { Length: > 0 } ruts) Tracks = new Ruts(seed, ruts == "2");
            if (Real("LINK") == "1") Corrections = new Link(seed);
            if (Real("WORN") == "1") Wear = new Worn(seed);
            if (Real("UNEVEN") == "1") Humps = new Uneven(seed, Ground == Ground.Good);
            if (Real("HOLES") is { Length: > 0 } holes) Drops = new Holes(seed, holes == "2");
            if (Real("SLIDE").Length > 0) SlideCmPerDeg = 0.4 + 1.2 * (_slideRnd = Of(seed, 79)).NextDouble();
            // the roll zero found by standing on one spot both ways round (1.5 cm of place at the antenna's height), not by eye
            string zeroed = Environment.GetEnvironmentVariable("SEASON_ROLLZERO") ?? "";
            if (zeroed is "turned" or "frame") m.RollZero = (Of(seed, 81).NextDouble() - 0.5) * 2 * Math.Atan(0.0075 / m.AntennaHeight) / D;
            if (Real("IMULATE") == "1") ImuLateS = 0.02 + 0.08 * Of(seed, 80).NextDouble();
            m.Kmh = Kmh = 3 + 15 * _own.NextDouble();
            if (Ground == Ground.Good) { m.Push *= 0.25; m.Slope = Math.Min(m.Slope, 2); m.Slide *= 0.3; }
            else m.Push = Math.Max(m.Push, 0.35);
            // (from fix to fix 0.23 to 0.26 cm on the recordings of Dec 2026, four days; here 0.16 to 0.48)
            m.GpsNoise *= 0.4;
            if (WithImu) (m.Imu, m.Dual) = (true, false);
            if (Environment.GetEnvironmentVariable("SEASON_KIND") is { Length: > 0 } kind) (m.Imu, m.Dual) = (kind is "imu" or "dual", kind == "dual");
            BuildAs(m, Kind ?? Environment.GetEnvironmentVariable("SEASON_MACHINE") ?? "");
            SetUpAs(m, Environment.GetEnvironmentVariable("SEASON_LEVEL") ?? "");
            // what the tractor always leans (tyres that do not hold the same air) is in whatever zero was read off it: turned round it
            // leans to its same side ("frame": as if the lean were known and left out, which nobody can measure)
            if (zeroed == "turned") m.RollZero -= Wear?.LeanDeg ?? 0;
            if (Cheat('m')) m.Gain = 8; if (Cheat('d')) m.Dead = 0.05;
            if (double.TryParse(Environment.GetEnvironmentVariable("SEASON_PLAY"), System.Globalization.CultureInfo.InvariantCulture, out double play)) m.Play = play;
            if (!Twin) return;
            // the machine the recordings were made with, by what they show of it (9 hours, Dec 2026): no play explains its turning
            // best, on each of the four days, and it turns within a tenth of a second of its wheels
            if (play == 0) m.Play = 0;
            m.TyreM = 0.05; m.GpsNoise = 0.0017;
            m.Dead = 0.15; m.Gain = 4; m.Rate = m.RateLeft = 22; m.ShareLeft = m.ShareRight = 0.7; m.YawLag = 0.1;
            m.Kmh = Kmh = 8.3; m.Wheelbase = m.WheelbaseSet = 2.8; m.Imu = true; m.Dual = false;
        }

        /// <summary>
        /// Not every machine is a tractor. A combine is guided at its front axle and steers with the rear one, by hydraulics that
        /// take their time; its aerial is up at 4 m, so a lean moves it more, and it is heavy on soft tyres: it answers late. The
        /// header is before it. An articulated tractor bends in the middle.
        /// </summary>
        /// <remarks>
        /// From data sheets and papers: combines 3.53 to 3.72 m between the axles, 4.1 m high, 1.5 to 9.8 km/h, the wheels at the
        /// angle asked for after 1.5 to 2 s (Zhang et al., Agriculture 2025, 15(7), 676); an articulated tractor 3.5 m, 42 degrees,
        /// a cab of 3.6 m; self-propelled sprayers 4.47 to 4.57 m, a cab of 3.7 m. A tyre takes the side force of a new angle over a
        /// distance rolled (0.37 m at the front, Pearson, Auburn), not over a time: the slower, the later it turns.
        /// </remarks>
        private void BuildAs(Machine m, string kind)
        {
            double A(double a, double b) => a + _own.NextDouble() * (b - a);
            string? tyres = Real("TYRES", "2");
            // (2: as far as one and a half times the wheel's radius, as measured on large tyres at low pressure)
            if (tyres is "1" or "2") m.TyreM = kind == "combine" ? A(0.3, tyres == "2" ? 1.1 : 0.7) : A(0.2, tyres == "2" ? 0.9 : 0.5);
            _kind = kind switch { "combine" => VehicleType.Harvester, "articulated" => VehicleType.FourWD, _ => VehicleType.Tractor };
            if (kind == "sprayer")
            {
                m.Wheelbase = A(3.8, 4.6); m.WheelbaseSet = m.Wheelbase + A(-0.15, 0.15);
                m.AntennaHeight = A(3.6, 4); m.AntennaPivot = A(2.5, 4.5); m.AntennaPivotSet = m.AntennaPivot + A(-0.1, 0.1);   // (the cab over the front axle)
                m.Kmh = Kmh = A(8, 18);
            }
            if (_kind == VehicleType.Tractor) return;
            bool combine = _kind == VehicleType.Harvester;
            m.Wheelbase = A(3.4, 4.1); m.WheelbaseSet = m.Wheelbase + A(-0.15, 0.15);
            m.AntennaHeight = combine ? A(3.6, 4.2) : A(3.3, 3.9);
            m.AntennaPivot = combine ? A(-0.8, 1.5) : A(0.4, 2.2); m.AntennaPivotSet = m.AntennaPivot + A(-0.1, 0.1);
            m.Gain = A(1.3, 3); m.Rate = A(8, 18); m.RateLeft = m.Rate * A(0.7, 1.3);
            m.YawLag = combine ? A(0.2, 0.45) : A(0.1, 0.3);
            m.StopLeft = combine ? A(28, 38) : A(32, 42); m.StopRight = combine ? A(28, 38) : A(32, 42);
            if (combine) m.Kmh = Kmh = A(3, 9);
            else { m.JointM = m.Wheelbase / 2; m.ShareLeft = m.ShareRight = A(0.85, 1); }
        }
        /// <summary>How well its owner set the same machine up, SEASON_LEVEL: precise (measured and calibrated with care), roughly (by eye
        /// and with a tape) or badly (hardly at all; with SEASON_SETUP and SEASON_WRONG=1). The machine itself stays as it is.</summary>
        private void SetUpAs(Machine m, string level)
        {
            if (level.Length == 0) return;
            var rnd = new Random(_seed * 17 + 3);
            double Side() => rnd.Next(2) == 0 ? -1 : 1;
            double Off(double from, double to) => Side() * (from + rnd.NextDouble() * (to - from));
            (double zero, double scale, double tape, double roll) = level switch
            {
                "precise" => (Off(0, 0.15), Off(0, 0.015), 0.01, Off(0, 0.05)),
                "roughly" => (Off(0.3, 1), Off(0.02, 0.06), 0.08, Off(0.1, 0.4)),
                "badly" => (Off(1.5, 3), Off(0.07, 0.15), 0.15, Off(0.5, 1.2)),
                _ => throw new ArgumentException(level),
            };
            (m.ZeroOff, m.Scale, m.RollZero) = (zero, 1 + scale, roll);
            m.WheelbaseSet = m.Wheelbase + Side() * tape; m.AntennaPivotSet = m.AntennaPivot + Side() * tape;
        }

        /// <summary>Measured badly by its owner, SEASON_SETUP=base,pivot,height,side: more than the tape's few centimetres, either way.</summary>
        public void SetUpBadly(ConfigurationStore cfg, int seed)
        {
            var which = (Environment.GetEnvironmentVariable("SEASON_SETUP") ?? "").Split(',');
            var rnd = new Random(seed * 31 + 7);
            double Wrong(string name, double by) { double d = rnd.Next(2) == 0 ? by : -by; return which.Contains(name) ? d : 0; }
            cfg.Vehicle.Wheelbase += Wrong("base", 0.4);
            cfg.Vehicle.AntennaPivot += Wrong("pivot", 0.3);
            cfg.Vehicle.AntennaHeight += Wrong("height", 0.4);
            cfg.Vehicle.AntennaOffset += Wrong("side", 0.05) + SideWrongM;
        }

        public double SideWrongM;
        /// <summary>So long he swings the tractor by hand at first, 20 degrees to either side every five seconds.</summary>
        public double SwingS;
        /// <summary>So far to the right the tractor's own standing lean holds the antenna.</summary>
        public double LeansAntennaM;
        public SteerDrive? Drive { get; private set; }
        private int _seed;
        /// <summary>tractor, combine, articulated or sprayer, with real figures; null: as the environment says.</summary>
        public string? Kind;
        private VehicleType _kind;
        private double _toolAhead = -1;   // m from the point that is guided to the tool or its hitch, as it is set

        /// <summary>SEASON_TURNS=1: short passes on a plain field, a U-turn about every minute, and nobody interferes.</summary>
        public bool Turns = Environment.GetEnvironmentVariable("SEASON_TURNS") == "1";

        /// <summary>The implement carried in front of the tractor, so far before the axle (m).</summary>
        public void Front(ConfigurationStore cfg, double ahead)
        {
            cfg.Tool.SetToolType("front");
            cfg.Vehicle.FrontHitchLength = _toolAhead = ahead;
        }

        private readonly AgOpenWeb.Services.AutoSteer.SteerRunawayDetector _runaway = new();
        /// <summary>When the program would have taken AutoSteer off for a runaway: on these sound tractors every one of them is a mistake.</summary>
        public readonly List<string> Runaways = new();

        /// <summary>What the module reports, as AutoSteerService judges it.</summary>
        public void Module(double t, double angle, double setPoint, bool steers, bool drives)
        {
            if (!double.IsNaN(_angle)) _travel += Math.Abs(angle - _angle);
            _angle = angle;
            if (!steers) _runaway.NotSteering(t, angle);
            else if (!drives) _runaway.AddAtRest(t, angle, setPoint);
            else if (_runaway.Add(t, angle, setPoint)) Runaways.Add(FormattableString.Invariant($"{t:F1} s: {_runaway.LastTrace}"));
        }

        private Machine? _machine;
        private double _zeroSaid = double.NegativeInfinity;
        /// <summary>Every two minutes the roll zero in use and the one that would be right then (the box may have been pushed), and what the tuner did when.</summary>
        public readonly StringBuilder Zeros = new();

        private void SayZero(double t)
        {
            if (t < _zeroSaid + 120) return;
            _zeroSaid = t;
            Zeros.Append(FormattableString.Invariant($" {t:F0}:{_cfg.Ahrs.RollZero:F2}/{_machine!.RollZero + (Wear?.LeanDeg ?? 0) + (Cab?.BoxRoll ?? 0):F2}"));
        }

        public void Settings(ConfigurationStore cfg, object machine, double width)
        {
            _cfg = cfg;
            _machine = (Machine)machine;
            LeansAntennaM = ((Machine)machine).AntennaHeight * Math.Sin((Wear?.LeanDeg ?? 0) * D);
            // (measured by turning round, and the program knows it; SEASON_TURNED=0: the same zero, set some other way)
            if (Environment.GetEnvironmentVariable("SEASON_ROLLZERO") is "turned" or "frame" && Environment.GetEnvironmentVariable("SEASON_LEVEL") is null or "" or "precise"
                && Environment.GetEnvironmentVariable("SEASON_TURNED") != "0") cfg.Ahrs.RollZeroTurned = cfg.Ahrs.RollZero;
            // The antenna's place beside the middle taken from the same turning round: half of how far apart the two places come out. What the
            // tractor always leans is in it, with 1.5 cm of the wheels beside the marks and of the fix; or so many (SEASON_OFFSET=4). (+ : right, as the lean)
            if (Environment.GetEnvironmentVariable("SEASON_OFFSET") is { Length: > 0 } measured)
                cfg.Vehicle.AntennaOffset = Math.Round(((Machine)machine).AntennaHeight * Math.Sin((Wear?.LeanDeg ?? 0) * D) + (Of(_seed, 97).NextDouble() - 0.5) * (double.TryParse(measured, out double cm) ? cm / 100 : 0.015), 2);
            if (Environment.GetEnvironmentVariable("SEASON_DRIVE") is { Length: > 0 } drive)
            {
                // (the command's way to the module and back takes about this long; the drive has its own lateness)
                ((Machine)machine).Dead = 0.05;
                Drive = new SteerDrive(drive, _seed, ((Machine)machine).Gain, cfg);
            }
            cfg.Vehicle.Type = _kind;
            if (_kind == VehicleType.Harvester)
            {
                cfg.Tool.SetToolType("front");
                cfg.Vehicle.FrontHitchLength = _toolAhead = 2;
            }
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
            if (double.TryParse(Environment.GetEnvironmentVariable("SEASON_HOLD"), out double hold)) cfg.Guidance.GoalPointLookAheadHold = hold;
            if (double.TryParse(Environment.GetEnvironmentVariable("SEASON_INTEGRAL"), out double integral)) cfg.Guidance.PurePursuitIntegralGain = integral;
            _countsAtStart = cfg.AutoSteer.CountsPerDegree; _offsetAtStart = cfg.AutoSteer.WasOffset;
            string slide = Real("SLIDE");
            if (slide is "held" or "known") cfg.Tool.KeepOnLine = true;
            if (slide == "known") cfg.Tool.SlopeSlideCmPerDeg = Math.Round(SlideCmPerDeg, 1);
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
            if (r.Steer is not { } s) return;
            Tuner?.Feed(s);
            SayZero(s.T);
            Each?.Invoke(s);
            if (Recording != null && s.SpeedKmh >= AgOpenWeb.Services.Logging.DriveRecorder.MovingKmh) Recording.Append(AgOpenWeb.Services.Logging.DriveRecorder.Line(r, s, _cfg, r.Altitude)).Append('\n');
        }
        /// <summary>The job as the program records a real one (SEASON_RECORD=1): the same sums then measure both.</summary>
        public StringBuilder? Recording;
        public Action<AgOpenWeb.Models.State.SteerSample>? Each;
        private ToolPositionService? _tool;
        private ulong _open;

        /// <summary>How far a trailed implement runs down the slope beside its hitch (cm for each degree the ground leans), SEASON_SLIDE:
        /// 1 (the operator set nothing), held (Keep on line switched on, the slide not set) or known (both). Drills measured on
        /// slopes slid 0.8 to 1.4 cm a degree, 2 to 3 cm about that along a pass, and swung over the first 15 m after a turn.</summary>
        public double SlideCmPerDeg;
        /// <summary>How far down to the right the ground leans under the machine (deg).</summary>
        public double LeanDeg;
        private double _grip = 1;
        private Random _slideRnd = new(0);
        /// <summary>The implement's middle beside the line where it works, straight stretches and bends (m).</summary>
        public readonly List<(double Off, bool Bend, double Lean)> ToolOff = new();

        private static double Beside(IReadOnlyList<Vec3> line, double e, double n, double h)
        {
            double best = double.MaxValue, off = double.NaN;
            for (int i = 1; i < line.Count; i++)
            {
                double de = line[i].Easting - line[i - 1].Easting, dn = line[i].Northing - line[i - 1].Northing, l = Math.Sqrt(de * de + dn * dn);
                if (l < 1e-6) continue;
                double along = ((e - line[i - 1].Easting) * de + (n - line[i - 1].Northing) * dn) / l, on = Math.Clamp(along, 0, l);
                double fe = e - line[i - 1].Easting - de / l * on, fn = n - line[i - 1].Northing - dn / l * on, far = fe * fe + fn * fn;
                if (far >= best) continue;
                best = far;
                off = ((e - line[i - 1].Easting) * dn - (n - line[i - 1].Northing) * de) / l * Math.Sign(Math.Sin(h) * de + Math.Cos(h) * dn);
            }
            return off;
        }

        /// <summary>How old what the IMU tells is when it goes out with a fix (s), SEASON_IMULATE=1: its own filter, the 20 ms between
        /// its reports, the module's loop; 20 to 100 ms by the board and the sensor. The heading and the lean are as they were then.</summary>
        public double ImuLateS;
        private readonly double[] _headings = new double[16];
        private int _headingAt;
        private double _rollWas = double.NaN;
        public double HeadingThen(double h)
        {
            int back = (int)Math.Round(ImuLateS / 0.01);
            return back == 0 || _headingAt <= back ? h : _headings[(_headingAt - 1 - back) % _headings.Length];
        }
        public double RollThen(double roll, double dt)
        {
            double was = double.IsNaN(_rollWas) ? roll : _rollWas;
            _rollWas = roll;
            return roll + (was - roll) * Math.Min(1, ImuLateS / dt);
        }

        /// <summary>A hundredth of a second of the real machine.</summary>
        public void Step(double t, double e, double n, double h, double v, GpsCycleResult? seen)
        {
            _headings[_headingAt++ % _headings.Length] = h;
            var c = _cfg.Tool;
            double loose = Wear?.HitchM ?? 0;
            double hitchE = e + Math.Sin(h) * _toolAhead + Math.Cos(h) * loose, hitchN = n + Math.Cos(h) * _toolAhead - Math.Sin(h) * loose;
            if (c.IsToolTrailing)
            {
                double l = c.TrailingHitchLength;
                if (double.IsNaN(_toolH)) _toolH = h; else _toolH = Math.Atan2(hitchE - _toolE, hitchN - _toolN);
                _toolE = hitchE - Math.Sin(_toolH) * l; _toolN = hitchN - Math.Cos(_toolH) * l;
                if (SlideCmPerDeg > 0)
                {
                    // rolling on, it is drawn back behind the hitch in its own length: it hangs down the slope where the two are even
                    _grip += (1 - _grip) * Math.Abs(v) * 0.01 / 25 + (_slideRnd.NextDouble() - 0.5) * 0.35 * Math.Sqrt(Math.Abs(v) * 0.01 / 25);
                    double slip = SlideCmPerDeg / 100 * LeanDeg * Math.Clamp(_grip, 0.2, 1.8) * Math.Abs(v) * 0.01 / l;
                    _toolE += Math.Cos(_toolH) * slip; _toolN -= Math.Sin(_toolH) * slip;
                }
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
            if (t - _heldT < 0.15)
            {
                Yaw.Add(Math.IEEERemainder(h - _heldH, 2 * Math.PI) / D / (t - _heldT));
                WheelsDegS.Add((_travel - _travelAtHeld) / (t - _heldT));
            }
            _heldT = t; _heldH = h; _travelAtHeld = _travel; Sent.Add(sent);
            if (t - _bendT > 0.95) { _bendT = t; _bend = line is { Count: > 4 } && TighterThan(200, line, e, n); }
            Off.Add((t, off, _bend));
            Shown.Add(shown);
            if (line is { Count: > 1 } && !double.IsNaN(_toolH)) ToolOff.Add((Beside(line, _toolE, _toolN, h), _bend, LeanDeg));
        }

        /// <summary>Each U-turn driven to its end: the tractor and the implement beside the pass over the next 40 m, and whether the
        /// implement was inside the work area.</summary>
        public readonly List<List<(double Gone, double Off, double Tool, bool In)>> Landed = new();
        public IReadOnlyList<Vec2>? WorkArea;
        public bool Trailed => _cfg.Tool.IsToolTrailing;
        private double _gone = double.NaN;

        public void TurnEnds(bool driven)
        {
            _gone = driven ? 0 : double.NaN;
            if (driven) Landed.Add(new());
        }

        public void AfterTurn(bool quiet, double wayM, double off, double h, IReadOnlyList<Vec3>? line)
        {
            if (double.IsNaN(_gone)) return;
            if (!quiet && _gone < 25) { Landed.RemoveAt(Landed.Count - 1); _gone = double.NaN; return; }
            _gone += wayM;
            if (!quiet || _gone > 40) { _gone = double.NaN; return; }
            if (line is { Count: > 1 } && !double.IsNaN(_toolH)) Landed[^1].Add((_gone, off, Beside(line, _toolE, _toolN, h), WorkArea is { Count: > 2 } w && Among(w, _toolE, _toolN)));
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

        private static bool Among(IReadOnlyList<Vec2> ring, double e, double n)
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
        // (every machine from 2001 on, not six of them: one alone moved the share by 5 points when it did its passes in another order)
        foreach (int seed in Enumerable.Range(2001, 18))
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
    /// An articulated tractor bends in the middle: its front half turns at once and its joint swings out. Steered as if it had front
    /// wheels, 51 % of the time was within 6 cm of the line, and AutoSteer went off for a sensor that was well.
    /// </summary>
    [Test]
    public void An_articulated_tractor_is_held_on_the_line_and_AutoSteer_stays_on()
    {
        int held = 0, all = 0;
        foreach (int seed in new[] { 34001, 34002, 34005, 34007 })
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { Ground = Ground.Good, Kind = "articulated", SameDay = true };
            var rep = Work(seed, 450, null, SteerMethod.Mpc, Job.Lines, season);
            var straight = season.Off.Where(o => !o.Bend).ToList();
            held += straight.Count(o => Math.Abs(o.Off) <= 0.06);
            all += straight.Count;
            TestContext.Out.WriteLine($"{seed}: {100.0 * straight.Count(o => Math.Abs(o.Off) <= 0.06) / Math.Max(1, straight.Count):F1} % of {straight.Count}; {string.Join(" / ", rep.Findings.Select(f => f.What))}");
            // 34002 has no fix for 4 s in the middle of a U-turn: it is given up and told (A_U_turn_given_up_in_the_middle_is_told).
            Assert.That(rep.Findings.Where(f => f.What.Contains("off by itself") && !(seed == 34002 && f.Detail.Contains("too far beside the U-turn"))), Is.Empty, $"{seed}");
        }
        Assert.That(all, Is.GreaterThan(1000));
        Assert.That((double)held / all, Is.GreaterThan(0.85));
    }

    /// <summary>
    /// A cab on springs with the antenna on its roof, and the box with the IMU in it loose and touched now and then, on rough ground:
    /// no weaving, AutoSteer does not go off for it, and the line is held nearly as with a stiff cab.
    /// </summary>
    [Test]
    public void A_sprung_cab_and_a_box_that_gives_way_neither_make_it_weave_nor_switch_it_off()
    {
        int held = 0, all = 0;
        foreach (int seed in new[] { 65002, 65005, 65013, 65017, 65019, 65026, 74002, 74005, 74023, 74030 })   // the softest, and those that wove or went off with a cab without stops
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { Ground = Ground.Rough, SameDay = true, Cab = new Season.CabAndBox(seed) };
            var rep = Work(seed, 500, null, SteerMethod.Auto, Job.Lines, season);
            var straight = season.Off.Where(o => !o.Bend).ToList();
            held += straight.Count(o => Math.Abs(o.Off) <= 0.06);
            all += straight.Count;
            TestContext.Out.WriteLine($"{seed}: {100.0 * straight.Count(o => Math.Abs(o.Off) <= 0.06) / Math.Max(1, straight.Count):F1} % of {straight.Count}; {string.Join(" / ", rep.Findings.Select(f => f.What))}");
            Assert.That(rep.Findings.Select(f => f.What), Has.None.Contains("off by itself").And.None.Contains("weaves"), $"{seed}");
        }
        TestContext.Out.WriteLine($"all: {100.0 * held / all:F1} %");
        Assert.That(all, Is.GreaterThan(2000));
        Assert.That((double)held / all, Is.GreaterThan(0.92));
    }

    /// <summary>
    /// The motor set to a third of what it needs: the tractor weaves half a metre wide and no angle is ever held, which the motor's
    /// tuner waited for. It is made strong enough within minutes, and the line is held.
    /// (With LQR alone: hybrid steering holds the line within 17 cm even with such a motor, since MPC plans with how it answers. LQR
    /// too, once the motor is measured: it weaves in the first ten minutes only, so the motor itself is looked at as well.)
    /// </summary>
    [Test]
    public void The_tuner_makes_a_weak_motor_strong_enough_while_the_tractor_weaves_with_LQR()
    {
        Assert.That(WeakMotor(753, SteerMethod.Lqr, false, 0, 600), Is.GreaterThan(0.2), "the case is worth testing only when it weaves");
        Assert.That(WeakMotor(753, SteerMethod.Lqr, true, 600, 1200), Is.LessThan(0.1));
    }

    [Test]
    public void The_tuner_makes_a_weak_motor_strong_enough_with_hybrid_steering() =>
        Assert.That(Enumerable.Range(746, 8).Average(seed => WeakMotor(seed, SteerMethod.Hybrid, true, 600, 1200)), Is.LessThan(0.1));

    // how far off the straight it is from one time to another (m, 95 % of it)
    private double WeakMotor(int seed, SteerMethod method, bool tune, double from, double to)
    {
        Clock.Set(_clock = new TestClock());
        var season = new Season { WithImu = true, WrongStart = true, Tune = tune };
        Work(seed, 1200, null, method, Job.Lines, season);
        if (seed is 749 or 753) Assert.That(season.Said.Any(s => s.Contains("Motor strength")), Is.EqualTo(tune), "only the tuner makes the motor stronger");
        double p95 = Season.P95(season.Off.Where(o => !o.Bend && o.T > from && o.T <= to).Select(o => o.Off));
        TestContext.Out.WriteLine($"{seed} tuner {tune}: {100 * p95:F1} cm; {string.Join(" / ", season.Said)}");
        return p95;
    }

    /// <summary>
    /// A motor that eases softly onto its angle, at 12 to 16 km/h: MPC planned with one longer dead time and full speed after it
    /// and swung 14 to 26 cm to either side by itself. With the motor's own dead time and answer it holds the line.
    /// (20 minutes, and every machine from 9001 to 9304 with such a motor at that speed: how often one alone has to come back onto the
    /// line after its operator took over makes 10 cm or 15 of the same steering.)
    /// </summary>
    [Test]
    public void A_soft_motor_does_not_swing_with_MPC()
    {
        var all = new List<double>();
        foreach (int seed in new[] { 9018, 9032, 9042, 9065, 9125, 9135, 9218, 9228 })
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { WithImu = true };
            Work(seed, seed == 9042 ? 1800 : 1200, null, SteerMethod.Mpc, Job.Lines, season);   // (9042 gets to short passes, and is taken over often)
            Assert.That(season.Off.Count(o => !o.Bend), Is.GreaterThan(200), $"{seed}: enough of the straight to judge by");
            all.Add(Season.P95(season.Off.Where(o => !o.Bend).Select(o => o.Off)));
            TestContext.Out.WriteLine($"{seed}: {season.Kmh:F1} km/h, {100 * all[^1]:F1} cm");
        }
        TestContext.Out.WriteLine($"on average {100 * all.Average():F1} cm");
        Assert.That(all.Average(), Is.LessThan(0.12));   // (16 cm with the one longer dead time)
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

    /// <summary>
    /// What a U-turn is for: the implement is on the next pass where its work begins. A motor whose speed was never found out was
    /// taken for a slow one, and a sprayer in front of the tractor came to its work 2 m beside the pass.
    /// </summary>
    [Test]
    public void After_a_U_turn_the_implement_is_on_its_pass_where_the_work_begins()
    {
        var off = new List<double>();
        foreach (int seed in new[] { 97002, 97003, 97005, 97014, 97018, 97030, 97045, 97060 })
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { WithImu = true, Tune = true, Turns = true };
            var r = Work(seed, 300, null, SteerMethod.Auto, Job.Lines, season);
            var here = season.Landed.Where(w => w.Any(p => p.In)).Select(w => Math.Abs(w.First(p => p.In).Tool)).ToList();
            TestContext.Out.WriteLine($"{r.Setup}\n{r.Turns} turns, into the work at {string.Join(" ", here.Select(o => $"{100 * o:F0}"))} cm beside the pass");
            Assert.That(r.TurnsLost, Is.Zero, "what never came onto its pass is not among the measured ones");
            off.AddRange(here);
        }
        off.Sort();
        Assert.That(off, Has.Count.GreaterThan(20));
        Assert.That(off[off.Count / 2], Is.LessThan(0.16));
        Assert.That(off[off.Count * 9 / 10], Is.LessThan(0.4));
    }

    /// <summary>
    /// The U-turn over, the tractor is near its pass with the wheels still turned. Handed to the line's own method there and then,
    /// these ran over the pass: the implement came to its work 17 cm beside it on average.
    /// </summary>
    [Test]
    public void The_U_turn_steers_until_its_wheels_are_straight_again()
    {
        var off = new List<double>();
        foreach (int seed in new[] { 97002, 97010, 97060, 98205, 98208, 98259 })
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { WithImu = true, Tune = true, Turns = true };
            var r = Work(seed, 400, null, SteerMethod.Auto, Job.Lines, season);
            var here = season.Landed.Where(w => w.Any(p => p.In)).Select(w => Math.Abs(w.First(p => p.In).Tool)).ToList();
            TestContext.Out.WriteLine($"{seed}: into the work at {string.Join(" ", here.Select(o => $"{100 * o:F0}"))} cm beside the pass");
            foreach (double o in here) off.Add(o);
        }
        TestContext.Out.WriteLine($"on average {100 * off.Average():F1} cm, {off.Count} turns");
        Assert.That(off, Has.Count.GreaterThan(20));
        Assert.That(off.Average(), Is.LessThan(0.11));   // (7 cm with it, 17 without)
    }

    /// <summary>
    /// A recorded route round an 8 m corner: weighted as if it were coming onto a line, the tractor ran 1.3 m wide of it with
    /// half its steering unused. (The corner is measured itself, 70 to 85 s. The findings only begin 30 s after the operator last
    /// did something, here at 80 s: they saw the last of the way back and nothing of the corner.)
    /// </summary>
    [Test]
    public void A_tight_corner_of_a_route_is_not_run_wide()
    {
        Clock.Set(_clock = new TestClock());
        var trace = new StringBuilder();
        var r = Work(31010, 95, trace, SteerMethod.Hybrid, Job.Route, new Season { WithImu = true, SameDay = true });
        Assert.That(r.Held, Has.Count.GreaterThan(100));
        var off = trace.ToString().Split('\n').Select(l => System.Text.RegularExpressions.Regex.Match(l, @"^(\S+) e .* off (\S+) shown")).Where(m => m.Success)
            .Select(m => (T: double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), Off: Math.Abs(double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)))).ToList();
        double wide = off.Where(o => o.T is > 70 and < 85).Max(o => o.Off), back = off.Where(o => o.T > 82).Max(o => o.Off);
        TestContext.Out.WriteLine($"{wide:F2} m wide in the corner, {back:F2} m after it");
        Assert.That(wide, Is.LessThan(1));
        Assert.That(back, Is.LessThan(0.15));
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
                    if (Env("SEASON_RECORD", "0") == "1") season.Recording = new StringBuilder(AgOpenWeb.Services.Logging.DriveRecorder.Header + "\n");
                    var r = Work(s, seconds, trace, Enum.Parse<SteerMethod>(Env("SEASON_METHOD", "Hybrid")), Enum.Parse<Job>(Env("SEASON_JOB", "Lines")), season);
                    double Sd(IEnumerable<double> v) { var a = v.ToList(); if (a.Count == 0) return double.NaN; double mid = a.Average(); return Math.Sqrt(a.Average(x => (x - mid) * (x - mid))); }
                    int Within(bool bend, double limit) => season.Off.Count(o => o.Bend == bend && Math.Abs(o.Off) <= limit);
                    double P95(List<double> v) { if (v.Count == 0) return double.NaN; var a = v.Select(x => Math.Abs(x) * 100).OrderBy(x => x).ToList(); return a[(int)(a.Count * 0.95)]; }
                    double Part(bool bend, double from, double to) => 100 * Season.P95(season.Off.Where(o => o.Bend == bend && o.T >= from && o.T < to).Select(o => o.Off));
                    text.Append(FormattableString.Invariant($"{s};{ground};{season.Kmh:F1};{Part(false, 0, 1e9):F1};{Part(true, 0, 1e9):F1};{Part(false, 0, seconds / 3):F1};{Part(false, seconds * 2 / 3, 1e9):F1};{season.Off.Count(o => !o.Bend)};{season.Off.Count(o => o.Bend)};{season.MissedPct:F2};{season.TwicePct:F2};{season.OutsideM2:F0};{season.MapWrongPct:F2};{season.WorkedHa:F2};{season.ValveS:F2};{r.Turns};{r.TurnsLost};{r.TurnRms * 100:F0};{string.Join(" / ", r.Findings.Select(f => f.What))};{r.Setup.Replace(';', ',')};{string.Join(" / ", season.Said)};{Sd(season.Off.Select(o => o.Off * 100)):F2};{Sd(season.Yaw):F2};{Sd(season.Sent):F2};{Within(false, 0.03)};{Within(false, 0.06)};{Within(true, 0.06)};{Within(true, 0.12)};{(season.Off.Count > 0 ? season.Off.Average(o => o.Off) * 100 : double.NaN):F2};{P95(season.Shown):F2};{P95(season.Off.Select((o, i) => o.Off - season.Shown[i]).ToList()):F2};{season.Off.Where((o, i) => Math.Abs(o.Off - season.Shown[i]) <= (ground == Ground.Good ? 0.03 : 0.06)).Count()}\n"));
                    if (season.Recording != null) File.WriteAllText(Path.Combine(Env("SEASON_DIR", "."), $"rec-{s}-{ground}.csv"), season.Recording.ToString());
                    if (trace != null) File.WriteAllText(Path.Combine(Env("SEASON_DIR", "."), $"trace-{s}-{ground}.txt"), r.Setup + "\n" + trace);
                    foreach (bool bend in new[] { false, true })
                        if (season.ToolOff.Where(o => o.Bend == bend).ToList() is { Count: > 50 } beside)
                            text.Append(FormattableString.Invariant($"# implement {s} {ground} {(bend ? "bends" : "straight")} trailed {(r.Setup.Contains("trailed") ? 1 : 0)} slide {season.SlideCmPerDeg:F2} n {beside.Count} mean {beside.Average(o => o.Off) * 100:F2} p95 {Season.P95(beside.Select(o => o.Off)) * 100:F2} lean {beside.Average(o => Math.Abs(o.Lean)):F2} within5 {beside.Count(o => Math.Abs(o.Off) <= 0.05)}\n"));
                    foreach (var way in season.Landed.Where(w => w.Count > 0 && w[^1].Gone > 24))
                        text.Append(FormattableString.Invariant($"# landed {s} {ground} at {way[0].Off * 100:F0} most {way.Max(p => Math.Abs(p.Off)) * 100:F0} tool at {way[0].Tool * 100:F0} most {way.Max(p => Math.Abs(p.Tool)) * 100:F0} mean20 {way.Where(p => p.Gone <= 20).Average(p => Math.Abs(p.Tool)) * 100:F1} entry {(way.Any(p => p.In) ? Math.Abs(way.First(p => p.In).Tool) * 100 : -1):F0} from {(way.Any(p => p.In) ? way.First(p => p.In).Gone : -1):F1} tr {(season.Trailed ? 1 : 0)} settled {way.Where(p => Math.Abs(p.Tool) > 0.1).Select(p => p.Gone).DefaultIfEmpty(0).Max():F1}\n"));
                    if (season.WheelsDegS.Count > 0) text.Append(FormattableString.Invariant($"# wheels {s} {ground} {season.WheelsDegS.Average():F2} deg/s\n"));
                    foreach (var a in season.Runaways) text.Append($"# runaway {s} {ground} {a}\n");
                    text.Append($"# zero {s} {ground}{season.Zeros}\n");
                    foreach (var f in r.Findings) text.Append($"! {s} {ground} {f.T:F0} s {f.What}: {f.Detail}\n");
                    _failed.Clear();   // (told with the others)
                }
                catch (Exception ex) { text.Append($"{s};{ground};THROWS {ex}\n"); }
            }
        File.WriteAllText(Path.Combine(Env("SEASON_DIR", TestContext.CurrentContext.WorkDirectory), $"season-{range[0]}.txt"), text.ToString());
    }
}
