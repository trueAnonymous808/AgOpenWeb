// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    /// <summary>
    /// What the recordings of Dec 2026 show (16 hours at work, one tractor) and the plain simulation has not, SEASON_FIELD=1:
    /// the implement in the ground holds the tractor to the side; the angle of the wheels that goes straight wanders from pass to
    /// pass (0.24 to 0.29 degrees, one standard deviation) and through the day (up to 1.4 degrees in hours); the motor answers a
    /// small gap with less than half of the speed it has for a big one, and its speed takes 0.14 s to come; it turns more per
    /// degree at big angles, to one side; the ground tips it to the sides (0.33 degrees, over a few metres); and tipping looks
    /// like turning to the IMU (up to 0.22 of it). It tips and rocks about a point 0.7 to 1 m up, on its tyres, not about the
    /// ground: the position with the lean taken off at the aerial's whole height goes 1.2 to 1.8 cm a degree the other way. And
    /// where the IMU points walks off the way made good, 0.4 degrees in 40 s: half of it the IMU, half the tractor crabbing.
    /// </summary>
    /// <remarks>
    /// The implement: Pearson, Auburn 2007, measured 452 to 3385 N/deg at the hitch, by implement and depth, none out of the
    /// ground, on tractors of 2400 N/deg at the front axle. With the hitch about 0.6 of a wheelbase behind the rear axle it turns
    /// less by 1 / (1 + 0.36 Ch / Cf): 6 to 34 %.
    /// </remarks>
    internal sealed class LikeTheField
    {
        private const double LoweredS = 2.5, RateLagS = 0.14, TipsOverM = 4, RocksS = 0.5, GripS = 0.5, CrabS = 30, PatchM = 50;
        private readonly double _holds, _perPass, _perHour, _more, _tips, _leaks, _uneven, _crabs;
        private readonly bool _moreRight;
        private readonly int _seed;
        private double _down, _pull, _pullTo, _rate, _tip, _rock, _grip, _crab, _patch;
        private int _pass;
        private bool _turned;

        public LikeTheField(int seed, bool trailed, bool rough, bool twin = false)
        {
            var rnd = new Random(seed * 5479 + 3);
            double U(double a, double b) => a + rnd.NextDouble() * (b - a);
            _seed = seed;
            // (trailed on a drawbar it holds little by itself: the point of the hitch is free to turn)
            _holds = (trailed ? 0.2 : 1) * U(0.06, 0.35);
            _perPass = U(0.2, rough ? 0.7 : 0.4);
            _perHour = U(-1, 1);
            _more = U(0, 0.5);
            _moreRight = rnd.Next(2) == 0;
            _tips = rough ? U(0.3, 0.8) : U(0.15, 0.4);
            _leaks = U(-0.22, 0.22);
            _uneven = U(0.1, 0.6);
            _crabs = rough ? U(0.2, 0.4) : U(0.08, 0.25);
            ImuWalk = U(0.005, 0.02);
            RocksAboutM = U(0.3, 1.1);
            if (!twin) return;
            // the tractor of the recordings
            (_perPass, _tips, _leaks, _uneven, _crabs) = (0.5, 0.3, -0.2, 0.5, 0.2);
            (ImuWalk, RocksAboutM) = (0.0127, 0.9);
        }

        public override string ToString() => FormattableString.Invariant(
            $"held {100 * _holds:F0} %, straight wanders {_perPass:F2} deg a pass and {_perHour:F1} an hour, tips {_tips:F1}, leaks {_leaks:F2}");

        /// <summary>By how much less it turns with the implement in the ground.</summary>
        public double Held { get; private set; } = 1;
        /// <summary>What the ground and the implement turn it by, as an angle of the wheels (deg).</summary>
        public double Pull => Season.Cheat('f') ? 0 : _pull;
        /// <summary>How far the ground tips it (deg, + the right side lower).</summary>
        public double Tip => _tip;
        /// <summary>The rocking on its tyres on top of that (deg): it swings, it does not jump from fix to fix.</summary>
        public double Rock => _rock;
        /// <summary>What the IMU takes of the tipping for turning (deg).</summary>
        public double SeenTurn => _leaks * (_tip + _rock);
        /// <summary>How far it goes sideways, for some tens of seconds (deg), and how far the IMU's heading walks in a tenth of a second.</summary>
        public double Crab => Season.Cheat('c') ? 0 : _crab;
        public double ImuWalk { get; }
        /// <summary>How high up the point is about which it tips and rocks (m).</summary>
        public double RocksAboutM { get; }
        /// <summary>The noise of the module's IMU from fix to fix (deg): the recordings leave no room for more.</summary>
        public double ImuNoise => 0.03;
        public double RollNoise => 0.02;

        public void Step(double t, double dt, double v, bool working, double a)
        {
            _down += Math.Clamp((working ? 1 : 0) - _down, -dt / LoweredS, dt / LoweredS);
            Held = 1 / (1 + _holds * _down);
            // another pass, another furrow
            if (!working) _turned = true;
            else if (_turned)
            {
                _turned = false;
                var rnd = Season.Of(_seed, 1_000_000 + ++_pass);
                _pullTo = _perPass * Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
            }
            _pull += (_down * (_pullTo + _perHour * t / 3600) - _pull) * dt / 3;
            double keep = Math.Exp(-Math.Abs(v) * dt / TipsOverM);
            var own = Season.Of(_seed, 2_000_000 + (long)Math.Round(t / dt));
            double Bell() => Math.Sqrt(-2 * Math.Log(1 - own.NextDouble())) * Math.Cos(2 * Math.PI * own.NextDouble());
            // quiet stretches and bad ones, some 50 m each
            double here = Math.Exp(-Math.Abs(v) * dt / PatchM);
            _patch = _patch * here + Bell() * Math.Sqrt(1 - here * here);
            double bad = Math.Exp(0.5 * _patch - 0.25);
            _tip = _tip * keep + a * _tips * bad * Math.Sqrt(1 - keep * keep);
            double sway = Math.Exp(-dt / RocksS), stay = Math.Exp(-dt / GripS), moves = Math.Min(1, Math.Abs(v));
            _rock = _rock * sway + Bell() * 0.65 * _tips * bad * moves * Math.Sqrt(1 - sway * sway);
            double same = Math.Exp(-dt / CrabS);
            _crab = _crab * same + Bell() * _crabs * bad * Math.Sqrt(1 - same * same);
            if (Season.Cheat('t')) _tip = _rock = 0;
            _grip = _grip * stay + Bell() * _uneven * Math.Sqrt(1 - stay * stay);
        }

        /// <summary>How much of its share the tractor turns at this angle.</summary>
        public double AtAngle(double wheel) => wheel > 0 == _moreRight ? 1 + _more * Math.Min(1, Math.Abs(wheel) / 25) : 1;

        /// <summary>One hundredth of a second of the motor: its speed for the gap it is told to close.</summary>
        public double Motor(double gap, double gain, double left, double right)
        {
            double size = Math.Abs(gap), of = size < 0.05 ? 0 : 0.45 + 0.55 * Math.Clamp((size - 0.6) / 0.8, 0, 1);
            _rate += (Math.Clamp(gain * of * gap, -left, right) * (Season.Cheat('u') ? 1 : Math.Clamp(1 + _grip, 0.2, 1.8)) - _rate) * 0.01 / RateLagS;
            return _rate;
        }
    }
}
