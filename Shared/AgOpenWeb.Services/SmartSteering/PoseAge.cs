// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// How old the receiver's messages are when they come in. The wheels' angle comes straight from the module, the turning it makes
/// is seen as much later as the receiver (and the network) takes: measured by which shift of time fits the two together best.
/// </summary>
public sealed class PoseAge
{
    /// <summary>A tractor answers its wheels about this late by itself, and the plan bears it: only what is above it is carried on.</summary>
    public const double UsualS = 0.15;
    public const double MostS = 0.3;

    private const double LeastS = 0.1;           // less is within what tractors differ by: left to the plan
    private const double StepS = 0.05, WindowS = 0.4, KeepPerS = 1 / 240.0;
    private const int Shifts = 11;               // 0 to 0.5 s
    private const double EnoughS = 20;           // so long seen turning before anything is said: the first swing alone told of a lateness that was none
    private const double ClearShare = 0.15;      // and the best shift leaves this much less unexplained than the usual one

    private readonly List<(double T, double Wheels, double Heading)> _seen = new();   // turned by the wheels, and by the heading (deg)
    private readonly double[] _xx = new double[Shifts], _xy = new double[Shifts];
    private double _yy, _heading, _rate, _turnedS;

    /// <summary>How much older than usual the messages are (s); 0 as long as it is not known.</summary>
    public double LateS { get; private set; }

    public void Forget()
    {
        _seen.Clear();
        Array.Clear(_xx);
        Array.Clear(_xy);
        _yy = _turnedS = LateS = 0;
    }

    /// <summary>One fix. <paramref name="wheelsDeg"/>: as the turning they make (0 straight ahead); usable: driving forwards on good data.</summary>
    public void Learn(double t, double wheelsDeg, double headingDeg, double speedMs, double wheelbaseM, bool usable)
    {
        if (!usable || !double.IsFinite(wheelsDeg) || !double.IsFinite(headingDeg) || wheelbaseM < 0.5)
        {
            _seen.Clear();
            return;
        }
        double rate = speedMs * Math.Tan(wheelsDeg * Math.PI / 180) / wheelbaseM * 180 / Math.PI, middle = (rate + _rate) / 2;
        _rate = rate;
        if (_seen.Count == 0) { _seen.Add((t, 0, 0)); _heading = headingDeg; return; }
        var last = _seen[^1];
        double dt = t - last.T;
        double turned = Math.IEEERemainder(headingDeg - _heading, 360);
        _heading = headingDeg;
        if (dt <= 0 || dt > 0.35 || Math.Abs(turned) > 60 * dt + 3) { _seen.Clear(); return; }
        _seen.Add((t, last.Wheels + middle * dt, last.Heading + turned));
        while (t - _seen[0].T > 1.3) _seen.RemoveAt(0);
        if (t - _seen[0].T < WindowS + (Shifts - 1) * StepS) return;

        double keep = 1 - dt * KeepPerS, y = last.Heading + turned - At(t - WindowS).Heading;
        _yy = _yy * keep + y * y;
        for (int i = 0; i < Shifts; i++)
        {
            double x = At(t - i * StepS).Wheels - At(t - i * StepS - WindowS).Wheels;
            _xx[i] = _xx[i] * keep + x * x;
            _xy[i] = _xy[i] * keep + x * y;
        }
        if (Math.Abs(y) > WindowS) _turnedS += dt;   // (a degree a second)
        if (_turnedS < EnoughS) return;
        int best = 0;
        for (int i = 1; i < Shifts; i++) if (Left(i) < Left(best)) best = i;
        double at = best;
        if (best > 0 && best < Shifts - 1)
        {
            double a = Left(best - 1), b = Left(best), c = Left(best + 1), bow = a - 2 * b + c;
            if (bow > 0) at += Math.Clamp((a - c) / (2 * bow), -0.5, 0.5);
        }
        double late = Left(best) < Left((int)Math.Round(UsualS / StepS)) * (1 - ClearShare) ? Math.Clamp(at * StepS - UsualS, 0, MostS) : 0;
        if (late < LeastS) late = 0;
        LateS += (late - LateS) * Math.Min(1, dt / 5);   // (never a jump in the plan)
    }

    // what the wheels, that much earlier, leave unexplained of the turning
    private double Left(int i) => _xx[i] > 0 && _xy[i] > 0 ? _yy - _xy[i] * _xy[i] / _xx[i] : _yy;

    private (double Wheels, double Heading) At(double t)
    {
        int i = _seen.Count - 1;
        while (i > 1 && _seen[i - 1].T > t) i--;
        var (a, b) = (_seen[i - 1], _seen[i]);
        double f = Math.Clamp((t - a.T) / (b.T - a.T), 0, 1);
        return (a.Wheels + (b.Wheels - a.Wheels) * f, a.Heading + (b.Heading - a.Heading) * f);
    }
}
