// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.State;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The RTK guard: once an RTK fix has been seen, losing it (float, DGPS, no fix) or corrections getting old makes the
/// position jump 10-50 cm. The guard tells the state, why, how long it has lasted and when AutoSteer should go off, and marks
/// the way driven without RTK. A receiver that never had RTK is losing nothing: it stays quiet.
/// <para><b>Thread.</b> The GPS cycle's worker; <see cref="Marks"/> is a new list at every change.</para>
/// </summary>
public sealed class RtkGuard
{
    public const int RtkFix = 4;
    /// <summary>The receiver itself says RTK fix: corrections up to this old are good. (On a UM982 the position moved no more
    /// at 400 refreshes of 8-12 s old corrections than between any two fixes, median 0.8 cm; and when new ones came after 17, 38
    /// and 272 s it sprang by 0.5, 1.9 and 1.0 cm. With 15 s here a short hole in the mobile network switched AutoSteer off.
    /// A receiver gives its fix up by itself, after a minute as a rule: then this is a loss at once.)</summary>
    public const double OldCorrectionS = 60;
    /// <summary>The fix is gone and the corrections were this late: it was the link, not the sky.</summary>
    public const double LateCorrectionS = 5;
    /// <summary>The marks are handed on this often along the way (m): the page gets the whole field's lines anew each time.</summary>
    public const double MarkEveryM = 10;
    private const double StraightM = 0.05, LongestM = 200;

    public enum State { Off, Good, Degraded }

    private bool _seenRtk, _linkDown, _switchedOff;
    private int _quality;
    private double _since = double.NaN;
    private readonly List<List<Vec2>> _marks = new();
    private bool _marking;
    private double _shownM;

    public State Now { get; private set; } = State.Off;
    public double DegradedForS { get; private set; }

    /// <summary>The receiver holds an RTK fix that can be relied on.</summary>
    public static bool IsGood(int fixQuality, double correctionAgeS) => fixQuality == RtkFix && correctionAgeS <= OldCorrectionS;

    public void Reset()
    {
        _seenRtk = _switchedOff = false;
        _since = double.NaN;
        Now = State.Off;
        DegradedForS = 0;
        EndMark();
    }

    /// <summary>One fix. Returns true at the moment the signal turns bad.</summary>
    public bool Update(double timeS, int fixQuality, double correctionAgeS)
    {
        _quality = fixQuality;
        if (IsGood(fixQuality, correctionAgeS))
        {
            _seenRtk = true;
            Now = State.Good;
            _since = double.NaN;
            DegradedForS = 0;
            return false;
        }
        if (!_seenRtk)
        {
            Now = State.Off;
            return false;
        }
        bool turned = Now != State.Degraded;
        if (turned)
        {
            _since = timeS;
            _switchedOff = false;
            _linkDown = correctionAgeS > LateCorrectionS;
        }
        Now = State.Degraded;
        DegradedForS = Math.Max(0, timeS - _since);
        return turned;
    }

    /// <summary>
    /// Whether AutoSteer goes off now: bad for longer than the given seconds (0: never), with no bridge to hold the position.
    /// Once for each loss: who switches it on again after that means it.
    /// </summary>
    public bool ShouldDisengage(double afterS, bool bridged)
    {
        if (_switchedOff || bridged || !(afterS > 0) || Now != State.Degraded || DegradedForS < afterS) return false;
        return _switchedOff = true;
    }

    /// <summary>What to show while the fix is lost; null: nothing.</summary>
    public RtkLost? Shown(bool bridged, double bridgeErrorCm) => Now != State.Degraded ? null
        : new RtkLost(_quality, (int)DegradedForS, _linkDown, bridged, bridged && double.IsFinite(bridgeErrorCm) ? (int)Math.Round(bridgeErrorCm) : 0);

    /// <summary>The ways driven without RTK in this field, each a line; the same list while unchanged.</summary>
    public IReadOnlyList<IReadOnlyList<Vec2>> Marks { get; private set; } = Array.Empty<IReadOnlyList<Vec2>>();

    /// <summary>One fix, after <see cref="Update"/>: where the tractor is. The way is marked while the fix is lost and not bridged.</summary>
    public void Mark(bool fieldOpen, bool bridged, double easting, double northing)
    {
        if (!fieldOpen)
        {
            Clear();
            return;
        }
        if (Now != State.Degraded || bridged)
        {
            EndMark();
            return;
        }
        if (!double.IsFinite(easting) || !double.IsFinite(northing)) return;
        var here = new Vec2(easting, northing);
        if (!_marking)
        {
            _marking = true;
            _shownM = 0;
            _marks.Add(new List<Vec2> { here });
            return;
        }
        var line = _marks[^1];
        double step = Apart(line[^1], here);
        if (step < 1) return;
        // on a straight way the last point moves along: a day without RTK stays a short list
        if (line.Count > 1 && Apart(line[^2], here) < LongestM && Beside(line[^2], here, line[^1]) < StraightM) line[^1] = here;
        else line.Add(here);
        if ((_shownM += step) < MarkEveryM) return;
        Publish();
    }

    /// <summary>Another field, or another local plane: the marks are in the old one.</summary>
    public void Clear()
    {
        _marking = false;
        if (_marks.Count == 0) return;
        _marks.Clear();
        Publish();
    }

    private void EndMark()
    {
        if (!_marking) return;
        _marking = false;
        if (_marks[^1].Count < 2) _marks.RemoveAt(_marks.Count - 1);
        else Publish();
    }

    private void Publish()
    {
        _shownM = 0;
        Marks = _marks.Where(m => m.Count > 1).Select(m => (IReadOnlyList<Vec2>)m.ToArray()).ToArray();
    }

    private static double Apart(Vec2 a, Vec2 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));

    // how far p lies beside the line from a to b
    private static double Beside(Vec2 a, Vec2 b, Vec2 p)
    {
        double e = b.Easting - a.Easting, n = b.Northing - a.Northing, len = Math.Sqrt(e * e + n * n);
        if (len < 1e-6 || (p.Easting - a.Easting) * e + (p.Northing - a.Northing) * n > len * len) return double.MaxValue;   // turned back
        return Math.Abs((p.Easting - a.Easting) * n - (p.Northing - a.Northing) * e) / len;
    }
}
