// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    /// <summary>
    /// Old wheel tracks in the field, along the line. For 30 to 150 m a front wheel runs in one that lies up to 12 cm beside where the tractor
    /// drives: its wall pushes the wheel back to its middle, as strongly as half a degree to two and a half of steering, until
    /// the tractor is steered out of it.
    /// </summary>
    internal sealed class Ruts
    {
        private readonly Random _r;
        private readonly double _most, _every;
        private double _e, _n, _h, _left, _next;
        /// <summary>Degrees at the wheels.</summary>
        public double PullDeg;
        public double Metres;

        public Ruts(int seed)
        {
            _r = Season.Of(seed, 91);
            _most = U(0.5, 2.5); _every = U(80, 400); _next = U(20, 200);
        }
        private double U(double a, double b) => a + _r.NextDouble() * (b - a);

        public void Step(double dt, double e, double n, double h, double v, bool onTheLine)
        {
            double rolled = Math.Abs(v) * dt;
            if (_left <= 0)
            {
                PullDeg = 0;
                if ((_next -= rolled) > 0 || !onTheLine) return;
                double beside = U(-0.12, 0.12);
                (_e, _n, _h, _left) = (e + beside * Math.Cos(h), n - beside * Math.Sin(h), h, U(30, 150));
            }
            _left -= rolled;
            Metres += rolled;
            double off = (e - _e) * Math.Cos(_h) - (n - _n) * Math.Sin(_h);   // + : the tractor right of it
            if (Math.Abs(off) > 0.3) _left = 0;
            // its bottom is 6 cm wide, from 8 cm beside the middle the wall pushes all it can
            PullDeg = -Math.Sign(off) * _most * Math.Clamp((Math.Abs(off) - 0.03) / 0.05, 0, 1);
            if (_left <= 0) _next = _every * U(0.5, 1.5);
        }
    }

    /// <summary>
    /// The way the corrections take. On the recordings they are 1.3 s old, now and then 4 to 12, on one morning half the time; once 4
    /// minutes. The receiver goes on with fixed RTK meanwhile: its place walks off slowly, and springs back with the next message.
    /// </summary>
    internal sealed class Link
    {
        private readonly Random _r;
        private readonly double _every, _long, _walk;
        private double _gap, _next, _e, _n, _toE, _toN;
        public double Age = 1.3, OffE, OffN;

        public Link(int seed)
        {
            _r = Season.Of(seed, 92);
            bool poor = _r.Next(4) == 0;
            _every = poor ? 40 : 400; _long = poor ? 12 : 8;
            _walk = 0.0001 + 0.0005 * _r.NextDouble();   // m a second without corrections (recorded: 0.5 cm after 17 s, 1.9 after 38, 1.0 after 272)
            _next = _every * _r.NextDouble();
        }

        public void Step(double dt)
        {
            if (_gap > 0)
            {
                _gap -= dt; Age += dt;
                _toE += (_r.NextDouble() - 0.5) * 0.2 * dt; _toN += (_r.NextDouble() - 0.5) * 0.2 * dt;   // (which way: it turns slowly)
                double far = Math.Max(1, Math.Sqrt(_toE * _toE + _toN * _toN));
                _e += _toE / far * _walk * dt; _n += _toN / far * _walk * dt;
                (OffE, OffN) = (_e, _n);
                if (_gap <= 0) { Age = 1.3; OffE = OffN = 0; _next = -Math.Log(1 - _r.NextDouble()) * _every; }
                return;
            }
            if ((_next -= dt) > 0) return;
            _gap = _r.Next(25) == 0 ? 60 + 180 * _r.NextDouble() : 3 - Math.Log(1 - _r.NextDouble()) * (_long - 3);
            double way = 2 * Math.PI * _r.NextDouble();
            (_e, _n, _toE, _toN) = (0, 0, Math.Cos(way), Math.Sin(way));
        }
    }
}
