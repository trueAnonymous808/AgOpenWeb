// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The play between the steer angle sensor and the wheels: worn joints and track rods behind the place it is fitted at. The
/// sensor does not see it, so the reading looks right while the wheels stay where they were; a degree and a half of it swung
/// a tractor 10 cm to either side at 8 km/h where the same one without held 2. It shows in the turning only: with play the
/// tractor turns as the wheels behind it stand, not as the reading goes. So the wheels are worked out for several amounts of play
/// side by side, and the one that explains the turning best is it. A tractor without play is explained best without (as on
/// the field recordings of Dec 2026, each of four days), and then nothing is changed. A tractor turns a little after its wheels
/// too, which looks like play when it is not reckoned with: so both are looked for together.
/// </summary>
public sealed class HiddenPlay
{
    public const double StepDeg = 0.25, MostDeg = 2;
    private const int Many = (int)(MostDeg / StepDeg) + 1;
    /// <summary>The turning is taken over this long: shorter, the IMU's noise hides it; longer, the wheels' own movement goes.</summary>
    private const int Window = 8, Lags = 5;
    private const double TauS = 600, LeastS = 30, LeastMoveDeg = 0.25;
    // How sure it must be that the play is there (the logarithm of the odds): the unexplained part gets smaller by a tenth in the
    // first minute, or by a hundredth in ten. One window in ten counts, the ones between see the same movement.
    private const double Sure = 5, WindowsAlike = 10;

    private readonly double[] _wheels = new double[Many];             // where they stand now, for each amount
    private readonly double[,] _past = new double[Window + Lags, Many];
    private readonly double[] _heading = new double[Window + Lags], _time = new double[Window + Lags];
    private int _count, _at;
    private double _t = -1e9, _seconds, _n;
    private readonly double[] _y = new double[Many], _yy = new double[Many];   // the turning, less what each amount of play has bent of it
    private readonly double[] _x = new double[Many * Lags], _xx = new double[Many * Lags], _xy = new double[Many * Lags];
    private bool _standing;

    /// <summary>The play (degrees at the sensor); 0: none, or not known yet.</summary>
    public double PlayDeg { get; private set; }

    /// <summary>Where the wheels really stand for a reading: behind it by half the play at most.</summary>
    public double Wheels(double readingDeg) =>
        PlayDeg <= 0 || !_standing ? readingDeg : Math.Clamp(_real, readingDeg - PlayDeg / 2, readingDeg + PlayDeg / 2);
    private double _real;

    /// <summary>As the profile keeps it; it is measured on from there.</summary>
    public void Load(double playDeg)
    {
        Reset();
        PlayDeg = playDeg > 0 && playDeg <= MostDeg ? playDeg : 0;
    }

    public void Reset()
    {
        _standing = false;
        _count = 0;
        _t = -1e9;
        _seconds = _n = 0;
        Array.Clear(_y); Array.Clear(_yy); Array.Clear(_x); Array.Clear(_xx); Array.Clear(_xy);
        PlayDeg = 0;
    }

    /// <summary>An articulated tractor: its front half, the heading's, turns half as far as it bends, at once.</summary>
    public bool Bends { get; set; }

    /// <summary>One fix: the reading and the IMU's heading (degrees; NaN: none). <paramref name="good"/>: driving forwards on good data.</summary>
    public void Step(double t, double readingDeg, double headingDeg, double speedMs, double wheelbaseM, bool good)
    {
        // a receiver slower than 10 Hz: the steps in between (the window below is counted in tenths of a second)
        double since = t - _t, from = _reading, turned = Math.IEEERemainder(headingDeg - _headingBefore, 360);
        int parts = _standing && since < 0.35 && !double.IsNaN(turned) ? Math.Max(1, (int)Math.Round(since / 0.1)) : 1;
        for (int i = 1; i < parts; i++)
        {
            double left = 1 - (double)i / parts;
            OneStep(t - since * left, readingDeg + (from - readingDeg) * left, headingDeg - turned * left, speedMs, wheelbaseM, good);
        }
        OneStep(t, readingDeg, headingDeg, speedMs, wheelbaseM, good);
        _reading = readingDeg;
        _headingBefore = headingDeg;
    }

    private double _reading, _headingBefore = double.NaN;

    private void OneStep(double t, double readingDeg, double headingDeg, double speedMs, double wheelbaseM, bool good)
    {
        double dt = t - _t;
        _t = t;
        if (!_standing || dt > 5) { for (int k = 0; k < Many; k++) _wheels[k] = readingDeg; _real = readingDeg; _standing = true; }
        for (int k = 0; k < Many; k++) _wheels[k] = Math.Clamp(_wheels[k], readingDeg - k * StepDeg / 2, readingDeg + k * StepDeg / 2);
        _real = Math.Clamp(_real, readingDeg - PlayDeg / 2, readingDeg + PlayDeg / 2);
        if (!good || double.IsNaN(headingDeg) || speedMs < 1 || dt > 0.3) { _count = 0; return; }
        if (_count > 0 && t - _time[(_at + _past.GetLength(0) - 1) % _past.GetLength(0)] < 0.08) return;   // (ten times a second is enough)

        int size = _past.GetLength(0);
        for (int k = 0; k < Many; k++) _past[_at, k] = _wheels[k];
        _heading[_at] = headingDeg;
        _time[_at] = t;
        _at = (_at + 1) % size;
        if (++_count < size) return;
        // from the oldest to the newest: the turning over the last Window steps, the wheels up to Lags - 1 steps before it
        int newest = (_at + size - 1) % size, first = (_at + Lags - 1) % size;
        double over = _time[newest] - _time[first];
        if (over < 0.5 || over > 1.5) return;
        double turned = Math.IEEERemainder(_heading[newest] - _heading[first], 360);
        double Turning(int k) => Math.Atan((turned - (Bends ? (_past[newest, k] - _past[first, k]) / 2 : 0)) * Math.PI / 180 / over * wheelbaseM / speedMs) * 180 / Math.PI;
        double y = Turning(0);
        double now = 0;
        for (int i = 0; i < Window; i++) now += _past[(_at + i) % size, 0] / Window;
        if (Math.Abs(now) > 6 || Math.Abs(y) > 12) return;     // on the line, not in a turn: there the tyres decide

        double keep = Math.Exp(-0.1 / TauS);
        _seconds = _seconds * keep + 0.1;
        _n = _n * keep + 1;
        Span<double> turns = stackalloc double[Many];
        for (int k = 0; k < Many; k++)
        {
            turns[k] = Bends ? Turning(k) : y;
            _y[k] = _y[k] * keep + turns[k]; _yy[k] = _yy[k] * keep + turns[k] * turns[k];
        }
        for (int c = 0; c < Many * Lags; c++)
        {
            int k = c / Lags, from = _at + Lags - 1 - c % Lags;
            double x = 0;
            for (int i = 0; i < Window; i++) x += _past[(from + i) % size, k];
            x /= Window;
            _x[c] = _x[c] * keep + x; _xx[c] = _xx[c] * keep + x * x; _xy[c] = _xy[c] * keep + x * turns[k];
        }
        if (_seconds < LeastS) return;
        double none = Told(0), best = none, before = 0, after = 0;
        int found = 0;
        for (int k = 1; k < Many; k++)
        {
            double told = Told(k);
            if (told > best) { best = told; found = k; }
        }
        if (_xx[0] / _n - _x[0] / _n * (_x[0] / _n) < LeastMoveDeg * LeastMoveDeg) return;   // the wheels hardly moved: keeps what it knew
        double play = 0;
        if (found > 0 && _n / WindowsAlike * Math.Log((1 - none) / Math.Max(1e-6, 1 - best)) > Sure)
        {
            before = Told(found - 1);
            after = found + 1 < Many ? Told(found + 1) : before;
            double bend = before - 2 * best + after;
            play = (found + (bend < -1e-12 ? Math.Clamp(0.5 * (before - after) / bend, -0.5, 0.5) : 0)) * StepDeg;
        }
        PlayDeg += (play - PlayDeg) * 0.02;       // (over seconds: the angle does not jump)
        if (PlayDeg < 0.05 && play == 0) PlayDeg = 0;
    }

    // how much of the turning the wheels tell with this much play (the part of its variance; what is left over counts against
    // the turning as without play, or a play that makes the turning itself smaller would pass for a good one)
    private double Told(int play)
    {
        double most = 0;
        for (int lag = 0; lag < Lags; lag++) most = Math.Max(most, ToldAt(play * Lags + lag));
        return most;
    }

    private double ToldAt(int k)
    {
        int play = k / Lags;
        double xx = _xx[k] - _x[k] * _x[k] / _n, yy = _yy[play] - _y[play] * _y[play] / _n, xy = _xy[k] - _x[k] * _y[play] / _n;
        if (!Bends) return xx > 1e-9 && yy > 1e-9 && xy > 0 ? xy * xy / (xx * yy) : 0;
        double plain = _yy[0] - _y[0] * _y[0] / _n;
        return xx > 1e-9 && yy > 1e-9 && plain > 1e-9 ? 1 - (xy > 0 ? yy - xy * xy / xx : yy) / plain : 0;
    }

    /// <summary>The angle to send so that the wheels, and not only the reading, come to the one asked.</summary>
    public double ToSend(double askedDeg, double readingDeg) =>
        PlayDeg <= 0 ? askedDeg : askedDeg + PlayDeg / 2 * Math.Clamp((askedDeg - Wheels(readingDeg)) / TakenUpDeg, -1, 1);
    private const double TakenUpDeg = 0.4;
}
