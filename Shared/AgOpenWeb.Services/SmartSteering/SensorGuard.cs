// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The wheel angle sensor against how the tractor turns, while AutoSteer steers. The module turns the motor until the sensor
/// says the angle asked for: one that stands still, or whose cable is off, lets it turn the wheels to the stop, and the tractor
/// went 2.5 to 19 m off its line. Here that is seen within a second. A tractor that turns less than the sensor says is no
/// fault (soft ground), nor one that turns somewhat more (the scale not measured yet): the turn must lie well beyond both.
/// </summary>
public sealed class SensorGuard
{
    /// <summary>So far beyond what the sensor says (degrees), and with a reading that stands still though another angle is asked.</summary>
    public const double BeyondDeg = 8, BeyondStillDeg = 4;
    public const double ScaleOff = 1.7;      // the wheels may be worth so many times the reading
    public const double HeldS = 0.4;         // for so long
    public const double LeastMs = 0.8;       // slower, the heading says too little
    // The turn is taken over half a second, slowly over longer: BeyondDeg must be this much of heading. At 3.5 km/h it was 1.2 degrees
    // in half a second, and a hand on the box with the IMU, which gave way by 1.5, switched AutoSteer off on a tractor that was well.
    private const double LeastTurnRad = 3 * Math.PI / 180, MostTurnS = 1.5;
    private static double TurnTime(double speedMs, double wheelbaseM) =>
        Math.Clamp(LeastTurnRad * wheelbaseM / (Math.Tan(BeyondDeg * Math.PI / 180) * speedMs), TurnS, MostTurnS);
    private const double TurnS = 0.5, ReadingS = 1.2, StillDeg = 0.15, AskedApartDeg = 1.5;
    private const double JumpDeg = 5;        // a heading that jumps in one fix is no turn

    private readonly List<(double T, double Heading, double Reading, double Speed, bool Apart, double Bent)> _last = new();
    private double _since = double.NaN;

    // a module without a sensor says the same angle for ever: there is nothing to judge until it was seen to move
    private const double MovesDeg = 2;
    private double _lowest = double.NaN, _highest = double.NaN;

    /// <summary>Every fix, whoever steers: the angle as the module says it.</summary>
    public void Seen(double readingDeg)
    {
        if (!double.IsFinite(readingDeg)) return;
        _lowest = double.IsNaN(_lowest) ? readingDeg : Math.Min(_lowest, readingDeg);
        _highest = double.IsNaN(_highest) ? readingDeg : Math.Max(_highest, readingDeg);
    }
    /// <summary>The angle was seen to move: there is a sensor behind it.</summary>
    public bool HasSensor => _highest - _lowest > MovesDeg;

    // the reading stands still, far from the angle asked for, and not at the wheels' stop: nothing follows
    private const double NotFollowingDeg = 8, NotFollowingS = 1.5, MovingMs = 0.3;
    private double _stillAt = double.NaN, _stillSince;

    /// <summary>
    /// One fix with AutoSteer steering: the reading does not move at all, though it is asked back from where it stands. At any
    /// speed: a cable that comes off reads the end of the range at once, and the wheels go to the other stop.
    /// </summary>
    public bool NotFollowing(double t, double readingDeg, double askedDeg, double speedMs)
    {
        bool atStop = Math.Sign(askedDeg) == Math.Sign(readingDeg) && Math.Abs(askedDeg) > Math.Abs(readingDeg);
        if (!HasSensor || !double.IsFinite(readingDeg) || atStop || speedMs < MovingMs || Math.Abs(askedDeg - readingDeg) < NotFollowingDeg
            || !(Math.Abs(readingDeg - _stillAt) < StillDeg) || t - _stillSince < 0)
        {
            _stillAt = readingDeg;
            _stillSince = t;
            return false;
        }
        return t - _stillSince >= NotFollowingS;
    }

    public void Reset()
    {
        _last.Clear();
        _since = double.NaN;
        _stillAt = double.NaN;
    }

    /// <summary>One fix with AutoSteer steering forwards. True: the sensor is wrong.</summary>
    /// <param name="readingDeg">The sensor's angle, with the learnt offset in it.</param>
    /// <param name="askedDeg">The angle last sent, with the same offset in it.</param>
    /// <param name="bentDeg">An articulated tractor: how far its front half is turned by the bending alone, as the sensor has it.
    /// Its joint has play and the heading its own delay, so the turn lies somewhere between with and without that.</param>
    public bool Step(double t, double readingDeg, double askedDeg, double headingRad, double speedMs, double wheelbaseM, double bentDeg = 0)
    {
        if (!HasSensor || !double.IsFinite(readingDeg) || !double.IsFinite(headingRad) || speedMs < LeastMs || wheelbaseM < 0.5)
        {
            _last.Clear();
            _since = double.NaN;
            return false;
        }
        if (_last.Count > 0 && (t - _last[^1].T is < 0 or > 0.6
            || Math.Abs(PathAhead.Wrap(headingRad - _last[^1].Heading)) * 180 / Math.PI > JumpDeg))
        {
            _last.Clear();
            _since = double.NaN;
        }
        double turnS = TurnTime(speedMs, wheelbaseM);
        _last.Add((t, headingRad, readingDeg, speedMs, Math.Abs(askedDeg - readingDeg) > AskedApartDeg, bentDeg));
        while (_last.Count > 2 && t - _last[1].T >= Math.Max(ReadingS, turnS + ReadingS - TurnS)) _last.RemoveAt(0);

        int from = _last.Count - 1;
        while (from > 0 && t - _last[from].T < turnS) from--;
        double span = t - _last[from].T;
        if (span < turnS * 0.8) return false;
        double low = 0, high = 0, least = double.MaxValue, most = double.MinValue, speed = 0;
        bool apart = true;
        for (int i = 0; i < _last.Count; i++)
        {
            double r = _last[i].Reading;
            least = Math.Min(least, r);
            most = Math.Max(most, r);
            low = Math.Min(low, r * ScaleOff);
            high = Math.Max(high, r * ScaleOff);
            if (i < from) continue;
            speed += _last[i].Speed / (_last.Count - from);
            apart &= _last[i].Apart;
        }
        bool still = apart && most - least < StillDeg && t - _last[0].T > ReadingS * 0.8;
        double turned = PathAhead.Wrap(headingRad - _last[from].Heading), bent = (bentDeg - _last[from].Bent) * Math.PI / 180;
        double Turns(double rad) => Math.Atan(rad / span * wheelbaseM / speed) * 180 / Math.PI;
        double beyond = Math.Max(Turns(Math.Min(turned, turned - bent)) - high, low - Turns(Math.Max(turned, turned - bent)));
        if (beyond < (still ? BeyondStillDeg : BeyondDeg))
        {
            _since = double.NaN;
            return false;
        }
        if (double.IsNaN(_since)) _since = t;
        return t - _since >= HeldS;
    }
}
