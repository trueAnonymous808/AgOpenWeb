// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// One message that cannot be true among good ones: the roll, the speed or the position somewhere else for a tenth of a second.
/// The steering jumped by 30 degrees at it, or AutoSteer went off ("above maximum steering speed"). The value from before is
/// kept for two fixes; what is still so on the third is taken for true.
/// </summary>
public sealed class FixGlitch
{
    public const int KeptFixes = 2;
    public const double RollDeg = 8, SpeedMs = 3, PlaceM = 0.5;
    private const double MaxGapS = 0.35;

    private double _t = double.NaN, _roll, _speed, _e, _n;
    private int _quality, _rollKept, _speedKept, _placeKept;

    /// <summary>This fix is somewhere else for good: nothing measured from the fixes before it says which way the tractor went.</summary>
    public bool Moved { get; private set; }

    public void Reset()
    {
        _t = double.NaN;
        Moved = false;
    }

    /// <summary>The next fix: what cannot be is put back to what was expected.</summary>
    /// <param name="headingRad">The way it points; the speed with its sign, as from the fix before.</param>
    public void Apply(double t, int quality, double headingRad, bool reverse, ref double roll, ref double speedMs, ref double e, ref double n)
    {
        double dt = t - _t;
        Moved = false;
        if (dt is > 0 and <= MaxGapS)
        {
            if (Math.Abs(roll - _roll) > RollDeg && _rollKept < KeptFixes) { roll = _roll; _rollKept++; } else _rollKept = 0;
            if (Math.Abs(speedMs - _speed) > SpeedMs && _speedKept < KeptFixes) { speedMs = _speed; _speedKept++; } else _speedKept = 0;
            double way = Math.Abs(_speed) * dt * (reverse ? -1 : 1);
            double toE = _e + way * Math.Sin(headingRad), toN = _n + way * Math.Cos(headingRad);
            bool elsewhere = Far(e - toE, n - toN, way);
            // Reversing is only what the last places said: a tractor that goes forwards again is not somewhere else. Kept out
            // for that, it stayed in reverse for good from half a metre a fix on (18 km/h at 10 Hz, 9 km/h at 5 Hz).
            if (elsewhere && reverse) elsewhere = Far(e - 2 * _e + toE, n - 2 * _n + toN, way);
            if (elsewhere && quality == _quality && _placeKept < KeptFixes) { e = toE; n = toN; _placeKept++; }
            else
            {
                Moved = elsewhere;
                _placeKept = 0;
            }
        }
        else
        {
            _rollKept = _speedKept = _placeKept = 0;
            // after a silence: further away than it can have driven
            if (dt > MaxGapS) Moved = Far(e - _e, n - _n, 2 * Math.Max(Math.Abs(_speed), Math.Abs(speedMs)) * dt);
        }
        _t = t;
        _roll = roll;
        _speed = speedMs;
        _e = e;
        _n = n;
        _quality = quality;
    }

    private static bool Far(double de, double dn, double way) => Math.Sqrt(de * de + dn * dn) > PlaceM + Math.Abs(way);
}
