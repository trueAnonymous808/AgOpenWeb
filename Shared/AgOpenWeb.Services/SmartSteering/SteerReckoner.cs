// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The heading carried on by the wheels' angle alone, for a tractor without a heading sensor. A tractor turns less than its
/// wheels say (0.56 to 0.77 of it on the recordings of Dec 2026) and its sensor's zero is not quite the middle (up to 1.9
/// degrees), so both are learnt while RTK is good: by least squares over stretches of three seconds, from a likely value on.
/// And it says how far off the way may be by now: taken at face value, half of the outages played on those recordings were
/// 28 cm off after 4 s on the line and 131 cm after 6 s in a turn, with the two learnt 12 and 108 cm.
/// </summary>
public sealed class SteerReckoner
{
    private const double Rad = Math.PI / 180;
    private const double StretchS = 3, KeepS = 300, MinSpeedMs = 0.6;
    private const double LikelyShare = 0.85, ShareSpread = 0.2, ZeroSpreadDeg = 1.5, StretchNoiseDeg = 1.2;
    // however long it learnt: the ground is not the same everywhere, nor is the heading it starts from
    private const double LeastShareSpread = 0.12, LeastZeroSpreadDeg = 0.3, StartSpreadDeg = 0.5;   // (the zero wanders by 0.3 to 0.7 from pass to pass)

    private double _xx, _xd, _dd, _xy, _dy;         // turning asked by the wheels (x), way per wheelbase (d), turning seen (y)
    private double _t = double.NaN, _startHeading, _x, _d, _startT;
    private double _turned, _rolled, _sideM, _sideOfTurnM;

    /// <summary>How much of what its wheels say it turns.</summary>
    public double Share { get; private set; } = LikelyShare;
    /// <summary>What the sensor reads less than it is, as turning (deg).</summary>
    public double ZeroDeg { get; private set; }
    private double _shareSpread = ShareSpread, _zeroSpread = ZeroSpreadDeg;

    /// <summary>How far to the side the way may be off since <see cref="Start"/> (cm).</summary>
    public double ErrorCm => 1 + 100 * _sideM;

    /// <summary>The part of it that comes from turning alone (cm).</summary>
    public double TurnErrorCm => 100 * _sideOfTurnM;

    /// <summary>One fix with a heading to trust.</summary>
    public void Learn(double t, double headingRad, double speedMs, double steerDeg, double wheelbase)
    {
        double dt = t - _t;
        _t = t;
        if (!(speedMs >= MinSpeedMs) || !double.IsFinite(headingRad + steerDeg) || !(wheelbase > 0.5) || !(dt > 0 && dt < 1))
        {
            Begin();
            return;
        }
        if (double.IsNaN(_startHeading)) { _startHeading = headingRad; _startT = t; return; }
        double way = speedMs * dt / wheelbase;
        _x += way * Tan(steerDeg);
        _d += way * Rad;
        if (t - _startT < StretchS) return;
        double y = Math.IEEERemainder(headingRad - _startHeading, 2 * Math.PI), keep = Math.Exp(-(t - _startT) / KeepS);
        _xx = _xx * keep + _x * _x; _xd = _xd * keep + _x * _d; _dd = _dd * keep + _d * _d;
        _xy = _xy * keep + _x * y; _dy = _dy * keep + _d * y;
        Begin();
        double noise = StretchNoiseDeg * Rad * StretchNoiseDeg * Rad;
        double a = _xx + noise / (ShareSpread * ShareSpread), c = _dd + noise / (ZeroSpreadDeg * ZeroSpreadDeg),
            p = _xy + LikelyShare * noise / (ShareSpread * ShareSpread), det = a * c - _xd * _xd;
        Share = Math.Clamp((p * c - _dy * _xd) / det, 0.3, 1.3);
        ZeroDeg = Math.Clamp((a * _dy - _xd * p) / det, -6, 6);
        _shareSpread = Math.Max(LeastShareSpread, Math.Sqrt(noise * c / det));
        _zeroSpread = Math.Max(LeastZeroSpreadDeg, Math.Sqrt(noise * a / det));
    }

    private void Begin() => (_startHeading, _x, _d) = (double.NaN, 0, 0);

    /// <summary>The heading is lost: carried on from here.</summary>
    public void Start()
    {
        _turned = _rolled = _sideM = _sideOfTurnM = 0;
        _t = double.NaN;
        Begin();
    }

    /// <summary>By how much it turned in this step (rad).</summary>
    public double Turned(double dt, double speedMs, double steerDeg, double wheelbase)
    {
        double way = speedMs * dt / wheelbase, asked = way * Tan(steerDeg);
        _turned += asked;
        _rolled += way;
        double ofTurn = _shareSpread * Math.Abs(_turned), off = StartSpreadDeg * Rad + ofTurn + _zeroSpread * Rad * Math.Abs(_rolled);
        _sideM += Math.Abs(speedMs) * dt * Math.Min(1, off);
        _sideOfTurnM += Math.Abs(speedMs) * dt * Math.Min(1, ofTurn);
        return Share * asked + ZeroDeg * Rad * way;
    }

    public void CopyFrom(SteerReckoner other)
    {
        (_xx, _xd, _dd, _xy, _dy) = (other._xx, other._xd, other._dd, other._xy, other._dy);
        (Share, ZeroDeg, _shareSpread, _zeroSpread) = (other.Share, other.ZeroDeg, other._shareSpread, other._zeroSpread);
    }

    /// <summary>Another vehicle.</summary>
    public void Forget()
    {
        CopyFrom(new SteerReckoner());
        _t = double.NaN;
        Begin();
    }

    private static double Tan(double steerDeg) => Math.Tan(Math.Clamp(steerDeg, -60, 60) * Rad);
}
