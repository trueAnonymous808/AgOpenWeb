// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Text;

namespace AgOpenWeb.Services.AutoSteer;

/// <summary>
/// Finds a steering runaway: AutoSteer on, the motor driving, and the wheels turning AWAY from
/// the angle the module is told to steer to. A correct loop always closes the gap, so that is
/// positive feedback: the motor wired the other way round, or the wheel angle sensor reading the
/// other way (Invert Motor / Invert WAS not set, the steer wizard skipped), and the wheels go to
/// the lock in a fraction of a second. Not in AgOpenGPS, which steers on.
/// <para>
/// Judged on the module's reported angle (PGN 253) against the set point sent (PGN 254), over
/// the last <see cref="WindowS"/>: the wheels moved at least <see cref="AwayDeg"/> further from
/// the set point, the gap grew as much, and the wheels were on the same side of the set point
/// all the while, at least <see cref="MinErrorDeg"/> from it at the end. A set point that moves
/// while the wheels stand still does not count.
/// </para>
/// <para>
/// A steering answers late: the wheels turn the way they were asked to go a few tenths of a second
/// ago (the way to the module and back, the motor's gears, the valve and the oil). They run past the
/// set point, and on when it turns back, and are sound. So only what they do <see cref="AnswerS"/>
/// after they were last asked to go that way counts as a movement away. A motor or WAS the wrong way
/// round drives them away from every set point, and one that does so from the start is found at once.
/// Engaged while a hand still turns the wheel, they go on that way for a moment too, and that counts as
/// asked for (<see cref="NotSteering(double, double)"/>).
/// </para>
/// <para>
/// It also keeps whether the steering has shown it turns the wheels the right way
/// (<see cref="HasSteeredWell"/>). Wired the wrong way round the loop never holds the wheels on
/// the set point and drives them away from every gap, so a runaway after that is the wheels
/// pushed away (a bump, a hand on the wheel, a loose wheel angle sensor), and the operator must
/// not be sent to Invert Motor or Invert WAS: set on steering that was right, they make a real
/// runaway of it. On a tractor in an olive grove (2026-12-04) the wheels moved away as it tipped
/// 9° beside a tree, after an hour of good steering, and the message said to check the motor and
/// WAS direction. When it fires it keeps its last <see cref="LookBackS"/> of readings
/// (<see cref="LastTrace"/>) for the log: a bug report dump has only the two angles of the
/// message, and the GPS log has no wheel angle.
/// </para>
/// <para>
/// So after steering well it takes twice the movement, over twice the time: a bump knocks the wheels
/// 2° away and the motor brings them back, and AutoSteer is not to go off for that, while a sensor
/// that came loose goes on and on.
/// </para>
/// <para>
/// Steering well is two things, both counted only while the motor drives. Time near the set
/// point: <see cref="SteeredWellS"/> in all, only the time between two readings both within
/// <see cref="WellErrorDeg"/> of it. And gaps closed: near a set point that never moves the
/// wheels show nothing of the way the steering turns them, so the wheels must also have closed
/// a gap of <see cref="GapDeg"/> or more to under <see cref="WellErrorDeg"/>,
/// <see cref="GapsClosedNeeded"/> times, by moving <see cref="ClosedByDeg"/> or more towards the
/// side the set point was on (a set point coming back to still wheels closes nothing). It is
/// forgotten at every runaway and when the steering is set up anew (<see cref="ForgetSteering"/>:
/// Invert Motor, Invert WAS, another vehicle profile), together with the readings kept for the
/// judging: another profile's sensor zero and counts move the angle read with the wheels still,
/// and judged against the readings from before, that jump is a movement away. A gap left open
/// when the steering stops (<see cref="NotSteering"/>) is forgotten, as what moves the wheels
/// then is not the steering; with the motor at rest (<see cref="AddAtRest"/>) a reading near
/// the set point still closes a gap, as the motor comes to rest where the wheels reach it.
/// </para>
/// </summary>
public sealed class SteerRunawayDetector
{
    /// <summary>The time the movement is judged over.</summary>
    public const double WindowS = 0.3;
    /// <summary>How far the wheels must have moved away from the set point within the window.</summary>
    public const double AwayDeg = 1.5;
    /// <summary>How far from the set point the wheels must be.</summary>
    public const double MinErrorDeg = 4.0;
    /// <summary>The longest a sound steering goes on the way it was asked to go before.</summary>
    public const double AnswerS = 0.5;
    /// <summary>A gap this wide moves the wheels noticeably; a smaller one, as while they are held on the set
    /// point, does not explain a movement away.</summary>
    public const double AskedDeg = 1.0;
    /// <summary>Wheels turning at least this fast (deg/s) as AutoSteer comes on were being turned.</summary>
    public const double TurnedDegS = 3.0;
    /// <summary>The readings kept for the log (<see cref="LastTrace"/>).</summary>
    public const double LookBackS = 0.6;
    /// <summary>How near the set point the wheels must be for the time to count as steering well.</summary>
    public const double WellErrorDeg = 2.0;
    /// <summary>How long, in all, the wheels must have followed the set point for
    /// <see cref="HasSteeredWell"/>.</summary>
    public const double SteeredWellS = 10.0;
    /// <summary>A longer wait between two readings is not counted as steering.</summary>
    public const double MaxGapS = 0.5;
    /// <summary>A gap to the set point this wide or wider, closed by the wheels, shows the
    /// steering turns them towards it.</summary>
    public const double GapDeg = 3.0;
    /// <summary>How far the wheels must have moved towards the set point for a gap closed to
    /// count (a set point coming back to the wheels closes it with the wheels still).</summary>
    public const double ClosedByDeg = 1.0;
    /// <summary>How long after it was last seen open a gap may still be closed.</summary>
    public const double CloseWithinS = 2.0;
    /// <summary>How many gaps the wheels must have closed for <see cref="HasSteeredWell"/>.</summary>
    public const int GapsClosedNeeded = 3;

    private const int Capacity = 128;  // LookBackS at up to 200 Hz
    private readonly double[] _t = new double[Capacity];
    private readonly double[] _actual = new double[Capacity];
    private readonly double[] _setPoint = new double[Capacity];
    private readonly int[] _pwm = new int[Capacity];
    private int _head, _count;
    private double _lastS = double.NaN;
    private bool _lastNear;
    private double _wellS;
    private const double FreeEveryS = 0.15;   // (over less than that the sensor's noise looks like turning)
    private double _freeS = double.NaN, _freeDeg, _freeBeforeS = double.NaN, _freeBeforeDeg;   // the wheels before the steering came on
    private double _askedRightS = double.NaN, _askedLeftS = double.NaN;   // when the wheels were last asked to go right, and left
    private int _gapSide;                 // the side of the set point the wheels were on when a gap opened, 0 none
    private double _gapFromDeg, _gapSeenS;
    private int _gapsClosed;

    /// <summary>The angles when the runaway was found (for the message).</summary>
    public double LastActualDeg { get; private set; }
    public double LastSetPointDeg { get; private set; }

    /// <summary>The readings of the last <see cref="LookBackS"/> before the runaway was found,
    /// oldest first: the seconds before it, the wheels and the set point, and the PWM.</summary>
    public string LastTrace { get; private set; } = "";

    /// <summary>Whether the steering had steered well (<see cref="HasSteeredWell"/>) when the
    /// runaway was found.</summary>
    public bool HadSteeredWell { get; private set; }

    /// <summary>The time near the set point and the gaps closed when the runaway was found
    /// (for the log).</summary>
    public double HadSteeredWellSeconds { get; private set; }
    public int HadGapsClosed { get; private set; }

    /// <summary>The wheels have been within <see cref="WellErrorDeg"/> of the set point for
    /// <see cref="SteeredWellS"/> in all and have closed <see cref="GapsClosedNeeded"/> gaps to
    /// it, since <see cref="ForgetSteering"/> or the last runaway. A motor or WAS the wrong way
    /// round runs away within a second of every engage and drives the wheels away from every
    /// gap, so it never gets here.</summary>
    public bool HasSteeredWell => _wellS >= SteeredWellS && _gapsClosed >= GapsClosedNeeded;

    /// <summary>The time, in seconds, the wheels have been near the set point (for the log).</summary>
    public double SteeredWellSeconds => _wellS;

    /// <summary>The gaps to the set point the wheels have closed (for the log).</summary>
    public int GapsClosed => _gapsClosed;

    /// <summary>Starts the judging again: the readings kept and the time between two of them.
    /// What the wheels did before still counts for <see cref="HasSteeredWell"/>, and a gap left
    /// open stays open (<see cref="NotSteering"/> forgets it).</summary>
    public void Reset() { _count = 0; _lastS = double.NaN; _lastNear = false; }

    /// <summary>The steering is not steering (AutoSteer off or paused): the judging starts
    /// again, and a gap left open is forgotten. What moves the wheels now is not the steering
    /// (a hand, the tyres on the ground), so wheels found near the set point when it steers
    /// again have not shown which way it turns them. What the wheels did before still counts
    /// for <see cref="HasSteeredWell"/>.</summary>
    public void NotSteering() { Reset(); _gapSide = 0; _askedRightS = _askedLeftS = double.NaN; _freeS = _freeBeforeS = double.NaN; }

    /// <summary>The same with the wheels' angle at <paramref name="tS"/>: which way they are being turned when the steering
    /// comes on.</summary>
    public void NotSteering(double tS, double actualDeg)
    {
        double s = _freeS, before = _freeBeforeS;
        NotSteering();
        (_freeS, _freeBeforeS) = (s, before);
        if (double.IsNaN(actualDeg)) { _freeS = _freeBeforeS = double.NaN; return; }
        if (tS - _freeS < FreeEveryS) return;
        (_freeBeforeS, _freeBeforeDeg) = (_freeS, _freeDeg);
        (_freeS, _freeDeg) = (tS, actualDeg);
    }

    // The first reading with the steering on: the way the wheels were being turned until then is as good as asked for.
    private void ComesOn(double tS, double actualDeg)
    {
        if (double.IsNaN(_freeS)) return;
        bool longer = !double.IsNaN(_freeBeforeS) && tS - _freeS < FreeEveryS;   // (the last one too fresh to tell by: the one before it)
        double since = tS - (longer ? _freeBeforeS : _freeS), moved = actualDeg - (longer ? _freeBeforeDeg : _freeDeg);
        _freeS = _freeBeforeS = double.NaN;
        if (since <= 0 || since > MaxGapS || Math.Abs(moved) < TurnedDegS * since) return;
        if (moved > 0) _askedRightS = tS; else _askedLeftS = tS;
    }

    /// <summary>
    /// AutoSteer on and the motor at rest (the module reports PWM 0) at <paramref name="tS"/>:
    /// no runaway to judge, so the judging starts again. The motor comes to rest as the wheels
    /// reach the set point, so a reading near it closes a gap left open, by the rule of every
    /// gap (within <see cref="CloseWithinS"/> of it last seen open, the wheels moved towards
    /// the set point); left for the next reading with the motor driving, a gap the wheels closed
    /// would be lost when that reading comes later than that. A reading away from the set point
    /// with the motor at rest is a module that is not steering (its switch off, a kickout), and
    /// the gap is forgotten as in <see cref="NotSteering"/>.
    /// </summary>
    public void AddAtRest(double tS, double actualDeg, double setPointDeg)
    {
        Reset();
        double err = actualDeg - setPointDeg;
        ComesOn(tS, actualDeg);
        Asked(tS, err);
        if (Math.Abs(err) < WellErrorDeg) NoteGap(tS, actualDeg, err, near: true);
        else _gapSide = 0;   // away from the set point, or a reading that is no number
    }

    /// <summary>The steering is set up anew (Invert Motor or Invert WAS changed, another vehicle
    /// profile): what the wheels did before says nothing about it now, nor does the time from
    /// the last reading before the change to the first after it, nor the readings kept for the
    /// judging (another profile's sensor zero and counts move the angle read with the wheels
    /// still, and across the change that jump would be a movement away).</summary>
    public void ForgetSteering()
    {
        _wellS = 0;
        _gapsClosed = 0;
        _gapSide = 0;
        _askedRightS = _askedLeftS = _freeS = _freeBeforeS = double.NaN;
        Reset();
    }

    /// <summary>
    /// Adds the module's reading at <paramref name="tS"/> seconds (any steady clock), with the
    /// module's PWM when known (for the trace only). Returns true when the wheels are running
    /// away; the history then starts again, and the steering is forgotten.
    /// </summary>
    public bool Add(double tS, double actualDeg, double setPointDeg, int pwm = -1)
    {
        if (double.IsNaN(actualDeg) || double.IsNaN(setPointDeg)) { Reset(); return false; }
        _head = (_head + 1) % Capacity;
        _t[_head] = tS; _actual[_head] = actualDeg; _setPoint[_head] = setPointDeg; _pwm[_head] = pwm;
        if (_count < Capacity) _count++;

        double err = actualDeg - setPointDeg;
        bool near = Math.Abs(err) < WellErrorDeg;
        if (near && _lastNear && !double.IsNaN(_lastS) && tS > _lastS && tS - _lastS <= MaxGapS)
            _wellS += tS - _lastS;
        _lastS = tS;
        _lastNear = near;
        NoteGap(tS, actualDeg, err, near);
        ComesOn(tS, actualDeg);
        Asked(tS, err);
        if (Math.Abs(err) < MinErrorDeg) return false;
        double side = Math.Sign(err);

        // From then on nothing asked for this movement any more; never asked for: from the first reading on.
        double asked = side > 0 ? _askedRightS : _askedLeftS;
        double from = double.IsNaN(asked) ? double.NegativeInfinity : asked + AnswerS;
        int times = HasSteeredWell ? 2 : 1;   // (pushed, not driven: the class comment)
        for (int k = 1; k < _count; k++)
        {
            int i = (_head - k + Capacity) % Capacity;
            double dt = tS - _t[i];
            if (dt < 0 || dt > times * WindowS || _t[i] < from) break;
            double e = _actual[i] - _setPoint[i];
            double away = (actualDeg - _actual[i]) * side;
            double grew = Math.Abs(err) - Math.Abs(e);
            if (away >= times * AwayDeg && grew >= times * AwayDeg)
            {
                LastActualDeg = actualDeg; LastSetPointDeg = setPointDeg;
                LastTrace = Trace(tS);
                HadSteeredWell = HasSteeredWell;
                HadSteeredWellSeconds = _wellS;
                HadGapsClosed = _gapsClosed;
                // Its moments near the set point before each runaway must not add up: a motor
                // the wrong way round would be told as pushed after enough engages.
                ForgetSteering();
                return true;
            }
        }
        return false;
    }

    /// <summary>Which way the set point asks the wheels to go now, if it does.</summary>
    private void Asked(double tS, double err)
    {
        if (err <= -AskedDeg) _askedRightS = tS;
        else if (err >= AskedDeg) _askedLeftS = tS;
    }

    /// <summary>A gap of <see cref="GapDeg"/> or more opens (or stays open on the same side),
    /// and is closed when the wheels come within <see cref="WellErrorDeg"/> of the set point
    /// within <see cref="CloseWithinS"/> of it last being seen open; it counts only when the
    /// wheels moved <see cref="ClosedByDeg"/> or more towards the side the set point was on.</summary>
    private void NoteGap(double tS, double actualDeg, double err, bool near)
    {
        if (Math.Abs(err) >= GapDeg)
        {
            int side = Math.Sign(err);
            if (_gapSide != side) { _gapSide = side; _gapFromDeg = actualDeg; }
            _gapSeenS = tS;
            return;
        }
        if (_gapSide == 0 || !near) return;
        double dt = tS - _gapSeenS;
        if (dt >= 0 && dt <= CloseWithinS && (_gapFromDeg - actualDeg) * _gapSide >= ClosedByDeg)
            _gapsClosed++;
        _gapSide = 0;
    }

    /// <summary>The readings of the last <see cref="LookBackS"/> up to <paramref name="tS"/>,
    /// oldest first: "-0.30 s -1.2/-1.0 PWM 45". Built only when a runaway is found.</summary>
    private string Trace(double tS)
    {
        var ci = CultureInfo.InvariantCulture;
        int n = 0;
        while (n < _count - 1)
        {
            int i = (_head - (n + 1) + Capacity) % Capacity;
            double dt = tS - _t[i];
            if (dt < 0 || dt > LookBackS) break;
            n++;
        }
        var sb = new StringBuilder();
        for (int k = n; k >= 0; k--)
        {
            int i = (_head - k + Capacity) % Capacity;
            if (sb.Length > 0) sb.Append(", ");
            sb.Append((_t[i] - tS).ToString("0.00", ci)).Append(" s ")
              .Append(_actual[i].ToString("0.0", ci)).Append('/')
              .Append(_setPoint[i].ToString("0.0", ci));
            if (_pwm[i] >= 0) sb.Append(" PWM ").Append(_pwm[i].ToString(ci));
        }
        return sb.ToString();
    }
}
