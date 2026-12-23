// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering.AutoTune;

/// <summary>
/// The steer angle sensor's zero: the median of its readings while the tractor drives straight along a line. The caller
/// feeds it only then (<see cref="StraightPath"/>); on a curve the median would be the curve's own angle.
/// </summary>
public sealed class WasZeroTune
{
    public const int MaxSamples = 2000, MinSamples = 200;
    public const double MaxAngleDeg = 15, MaxOffLineM = 0.5, MinSpeedKmh = 2;
    /// <summary>How far the middle half of the readings may spread for the median to be trusted.</summary>
    public const double MaxSpreadDeg = 3;

    private readonly List<double> _angles = new();
    private double[] _sorted = Array.Empty<double>();
    private int _sinceAnalysis;

    public int Count => _angles.Count;
    /// <summary>Enough readings, close together.</summary>
    public bool Known { get; private set; }
    /// <summary>What the sensor reads straight ahead (degrees), once <see cref="Known"/>.</summary>
    public double ReadsDeg { get; private set; }

    public void Reset()
    {
        _angles.Clear();
        _sinceAnalysis = 0;
        Known = false;
        ReadsDeg = 0;
    }

    public void Add(double wheelsDeg, double offLineM, double speedKmh)
    {
        if (!(Math.Abs(wheelsDeg) <= MaxAngleDeg) || !(Math.Abs(offLineM) <= MaxOffLineM) || speedKmh < MinSpeedKmh) return;
        _angles.Add(wheelsDeg);
        if (_angles.Count > MaxSamples) _angles.RemoveAt(0);
        if (_angles.Count < MinSamples || ++_sinceAnalysis < 10) return;
        _sinceAnalysis = 0;
        Analyze();
    }

    /// <summary>The zero moved: the readings so far turned over to the new one.</summary>
    public void Moved(double byDeg)
    {
        for (int i = 0; i < _angles.Count; i++) _angles[i] += byDeg;
        if (_angles.Count >= MinSamples) Analyze();
    }

    /// <summary>
    /// Whether the older and the newer half of the readings both ask for a step to this side, at least half as big: else it
    /// is the last minutes' noise, and the next ones would take it back.
    /// </summary>
    public bool HalvesAgree()
    {
        int half = _angles.Count / 2;
        return Known && half >= 2 && Agrees(0, half) && Agrees(half, _angles.Count - half);

        bool Agrees(int from, int count)
        {
            var part = _angles.GetRange(from, count);
            part.Sort();
            return part[count / 2] * Math.Sign(ReadsDeg) >= Math.Abs(ReadsDeg) / 2;
        }
    }

    private void Analyze()
    {
        int n = _angles.Count;
        if (_sorted.Length < n) _sorted = new double[MaxSamples + 1];
        _angles.CopyTo(_sorted);
        Array.Sort(_sorted, 0, n);
        ReadsDeg = n % 2 == 0 ? (_sorted[n / 2 - 1] + _sorted[n / 2]) / 2 : _sorted[n / 2];
        Known = Math.Abs(ReadsDeg) < 10 && _sorted[n * 3 / 4] - _sorted[n / 4] <= MaxSpreadDeg;
    }
}
