// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// How far to the side the antenna stands from where the settings have it, measured while driving. The guidance cannot see it: the
/// antenna is on the line and the tractor runs beside it. But an antenna right of the middle goes slower than the tractor turning
/// right and faster turning left, by the offset times the turning speed. A tractor's speed wanders by more than that, only slowly:
/// both the way driven and the heading go through one filter that takes out what a speed does by itself, and what is left of the
/// way is set against what is left of the heading. Three minutes of swinging 20 degrees either way every five seconds tell it
/// within about a centimetre (over the speed of 73 real three-minute stretches); turns alone need days.
/// </summary>
public sealed class AntennaSide
{
    public const double MinSpeedMs = 0.7;
    private const double StepS = 0.1, MostTurnRad = 0.15, MostWayM = 0.8;
    private const double SpeedWanders = 1e-3, FixM2 = 2.5e-5, Fades = 0.95;   // the filter: how the speed changes, how a fix scatters
    private const int Settle = 30, BlockSteps = 100, MostBlocks = 6000;

    private static readonly double[] _gain = Gain(out _spread);
    private static readonly double _spread;
    private readonly double[] _way = new double[3], _turn = new double[3], _swing = new double[3];
    private double _s, _h, _a;
    private double _lastT = double.NaN, _lastE, _lastN, _lastHeading, _lastImu;
    private int _steps;
    private readonly double[] _block = new double[5];
    private int _inBlock;
    private readonly Queue<double[]> _blocks = new();

    /// <summary>The antenna's place right of the one set (m); NaN: nothing seen yet.</summary>
    public double OffM { get; private set; } = double.NaN;

    /// <summary>95 times of 100 it is within this (m).</summary>
    public double WithinM { get; private set; } = double.NaN;

    public void Forget()
    {
        _blocks.Clear();
        OffM = WithinM = double.NaN;
        Break();
    }

    /// <summary>One fix: the place, the way it points (rad), and the IMU's own heading (rad; it need not know where north is), by
    /// which it turns. Usable: RTK, forwards.</summary>
    public void Add(double t, double east, double north, double headingRad, double imuRad, double speedMs, bool usable)
    {
        double dt = t - _lastT, de = east - _lastE, dn = north - _lastN, turned = Math.IEEERemainder(imuRad - _lastImu, 2 * Math.PI), from = _lastHeading;
        if (!usable || !double.IsFinite(east + north + headingRad + imuRad) || speedMs < MinSpeedMs)
        {
            Break();
            return;
        }
        (_lastT, _lastE, _lastN, _lastHeading, _lastImu) = (t, east, north, headingRad, imuRad);
        if (double.IsNaN(dt)) return;
        if (!(dt > 0.5 * StepS && dt < 1.5 * StepS) || Math.Abs(turned) > MostTurnRad || de * de + dn * dn > MostWayM * MostWayM)
        {
            Restart();
            return;
        }
        double along = from + Math.IEEERemainder(headingRad - from, 2 * Math.PI) / 2;
        _s += de * Math.Sin(along) + dn * Math.Cos(along);
        _h += turned;
        _a += Math.Abs(turned);
        double way = New(_way, _s), turn = New(_turn, _h), swing = New(_swing, _a);
        if (++_steps <= Settle) return;
        _block[0] += turn * turn;
        _block[1] += turn * swing;
        _block[2] += swing * swing;
        _block[3] -= turn * way;
        _block[4] -= swing * way;
        if (++_inBlock < BlockSteps) return;
        _blocks.Enqueue((double[])_block.Clone());
        if (_blocks.Count > MostBlocks) _blocks.Dequeue();
        ClearBlock();
        Solve();
    }

    private void Break()
    {
        _lastT = double.NaN;
        Restart();
    }

    private void Restart()
    {
        Array.Clear(_way);
        Array.Clear(_turn);
        Array.Clear(_swing);
        _s = _h = _a = 0;
        _steps = 0;
        ClearBlock();
    }

    private void ClearBlock()
    {
        Array.Clear(_block);
        _inBlock = 0;
    }

    // What the blocks say together. (Slowing down in a turn, whichever way it goes, is taken out as a second unknown.) How sure:
    // by how the blocks differ, which needs no guess of what else moves the speed.
    private void Solve()
    {
        if (_blocks.Count < 5) return;
        double hh = 0, ha = 0, aa = 0, hs = 0, sa = 0;
        foreach (var b in _blocks) { hh += b[0]; ha += b[1]; aa += b[2]; hs += b[3]; sa += b[4]; }
        double det = hh * aa - ha * ha;
        if (!(det > 1e-9 * hh * aa) || hh <= 0) return;
        double off = (hs * aa - sa * ha) / det, slows = (hh * sa - ha * hs) / det, sum = 0;
        foreach (var b in _blocks)
        {
            double score = (aa * (b[3] - off * b[0] - slows * b[1]) - ha * (b[4] - off * b[1] - slows * b[2])) / det;
            sum += score * score;
        }
        OffM = off;
        WithinM = 2 * Math.Sqrt(sum * _blocks.Count / (_blocks.Count - 2)) + 0.004;
    }

    // what of a value the filter did not expect: a place, its speed and its change of speed
    private double New(double[] x, double seen)
    {
        x[0] += StepS * x[1];
        x[1] += StepS * x[2];
        x[2] *= Fades;
        double miss = seen - x[0];
        for (int i = 0; i < 3; i++) x[i] += _gain[i] * miss;
        return miss / _spread;
    }

    // the filter's steady gain, worked out once
    private static double[] Gain(out double spread)
    {
        double[,] f = { { 1, StepS, 0 }, { 0, 1, StepS }, { 0, 0, Fades } }, p = { { 1, 0, 0 }, { 0, 9, 0 }, { 0, 0, 1 } };
        var k = new double[3];
        spread = 1;
        for (int n = 0; n < 400; n++)
        {
            var next = new double[3, 3];
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++)
                for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++) next[i, j] += f[i, a] * p[a, b] * f[j, b];
            next[2, 2] += SpeedWanders;
            double s = next[0, 0] + FixM2;
            for (int i = 0; i < 3; i++) k[i] = next[i, 0] / s;
            for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) p[i, j] = next[i, j] - k[i] * next[0, j];
            spread = Math.Sqrt(s);
        }
        return k;
    }
}
