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
    /// <para>One field in four is full of them, on the others they are far between. Of a push that the wheels do not explain 0.04 to
    /// 0.12 is left 2 to 4 s later on the four days of recordings of Dec 2026 (one tractor, 10.6 hours). Here it is 0.00 without
    /// tracks (the middle one of 21 drives), 0.14 with every field full of them and 0.03 like this, over 0.1 on one drive in three.
    /// SEASON_RUTS=2: every field full of them all the same.</para>
    /// </summary>
    internal sealed class Ruts
    {
        private readonly Random _r;
        private readonly double _most, _every;
        private double _e, _n, _h, _left, _next;
        /// <summary>Degrees at the wheels.</summary>
        public double PullDeg;
        public double Metres;

        public Ruts(int seed, bool everyField)
        {
            _r = Season.Of(seed, 91);
            _most = U(0.5, 2.5); _every = U(80, 400); _next = U(20, 200);
            if (!everyField && Season.Of(seed, 92).NextDouble() >= 0.25) { _every *= 10; _next *= 10; }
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
    /// The program's log: what it says of the turns, into the trace of a run (when each was asked, from where and why dropped),
    /// and every error, told. A GPS cycle that failed was only a line in a log nobody read, and the drive was measured as if it had not.
    /// </summary>
    private sealed class ProgramLog<T>(System.Text.StringBuilder? trace, Func<double> now, Action<string> failed) : Microsoft.Extensions.Logging.ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= Microsoft.Extensions.Logging.LogLevel.Error) failed($"{formatter(state, exception)} {exception?.GetType().Name} {exception?.StackTrace?.Split('\n')[0].Trim()}");
            if (trace == null) return;
            string line = formatter(state, exception);
            if (line.Contains("YouTurn]", StringComparison.Ordinal)) trace.AppendLine(FormattableString.Invariant($"# {now():F1} log {line}"));
        }
    }

    /// <summary>
    /// Ground is not a plane: one wheel goes higher than the other for some metres, and on the next pass, some metres beside, it is another
    /// one. From four days of recordings (Dec 2026, fields of one farm), the lean averaged over 10 m: 0.36, 0.5, 0.75 and 0.9 degrees other
    /// after 10, 20, 50 and 100 m, and 0.41 to 0.52 beside what the same slope gives on the pass next to it, driven the other way. It is the
    /// tractor that leans, not the sensor that wanders: the tractor is not steered after it (0.3 to 0.8 cm a degree, the sensor's would be 5).
    /// A walk with a pull to the middle, 50 m long, by the metres driven; two metres of it are smoothed by the tyres and the wheelbase.
    /// </summary>
    internal sealed class Uneven
    {
        private readonly Random _r;
        private readonly double _sd;
        private double _here, _felt;

        public Uneven(int seed, bool good)
        {
            _r = Season.Of(seed, 93);
            _sd = good ? 0.3 + 0.3 * _r.NextDouble() : 0.6 + 0.4 * _r.NextDouble();
            _here = _felt = _sd * Bell();
        }

        private double Bell() => Math.Sqrt(-2 * Math.Log(1 - _r.NextDouble())) * Math.Cos(2 * Math.PI * _r.NextDouble());

        /// <summary>The lean it gives (deg, + : the right side lower), so many metres on.</summary>
        public double Step(double metres)
        {
            double keeps = Math.Exp(-metres / 50);
            _here = _here * keeps + _sd * Math.Sqrt(1 - keeps * keeps) * Bell();
            return _felt += (_here - _felt) * (1 - Math.Exp(-metres / 2));
        }
    }

    /// <summary>
    /// Potholes, washed-out gullies and dried tracks that are crossed: a wheel drops in, the tractor lies over for a metre or two and is
    /// pulled to that side. On 85 km of the recordings of Dec 2026 driven straight the lean jumped out of its surroundings by over 2
    /// degrees 0.56 times a km, over 3 0.13, over 4 0.05, half as high for 0.7 s, and the tractor turned by 2 degrees a second
    /// that the wheels do not explain. Ten of the eleven biggest were on one of the four fields: one field in four is full of them,
    /// on the others they are rare (over 2, 3, 4 degrees like this: 0.66, 0.17, 0.03 a km). SEASON_HOLES=2: every field full of them.
    /// </summary>
    internal sealed class Holes
    {
        private readonly Random _r;
        private readonly double _aKm;
        private double _next, _left, _long = 1, _deg, _turns;

        /// <summary>The lean it adds (deg, + : the right side lower), and what it turns the tractor by (rad/m, + : to the right).</summary>
        public double LeanDeg, TurnPerM;
        public int Count;

        public Holes(int seed, bool everyField)
        {
            _r = Season.Of(seed, 95);
            bool full = _r.NextDouble() < 0.25 || everyField;
            _aKm = full ? 2 + 6 * _r.NextDouble() : 0.3;
            _next = Gap();
        }

        private double Gap() => -Math.Log(1 - _r.NextDouble()) / _aKm * 1000;

        public void Step(double metres)
        {
            if (_left <= 0)
            {
                LeanDeg = TurnPerM = 0;
                if ((_next -= metres) > 0) return;
                _left = _long = 1 + 1.5 * _r.NextDouble();
                _deg = (_r.Next(2) == 0 ? -1 : 1) * Math.Min(8, 1.5 - Math.Log(1 - _r.NextDouble()) / 1.35);
                _turns = 0.1 + 0.4 * _r.NextDouble();   // (of its lean in every metre: a tractor turns more or less with it)
                _next = Gap();
                Count++;
            }
            _left -= metres;
            LeanDeg = _deg * Math.Sin(Math.PI * Math.Clamp(_left / _long, 0, 1));
            TurnPerM = LeanDeg * _turns * Math.PI / 180;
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
