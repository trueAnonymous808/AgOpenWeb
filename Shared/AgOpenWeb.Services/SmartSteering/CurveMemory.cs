// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The line's curvature close in front of the tractor. The path starts beside the tractor, and its curvature is measured
/// over a few metres of it: nearer than <see cref="MiddleM"/> it cannot be. A slow tractor's wheels answer within half a
/// metre, so it turned in two metres early into every bend (20 cm beside a bend of 15 m radius, whatever the speed). What
/// was measured that far ahead is therefore kept, and used when the tractor gets there.
/// </summary>
public sealed class CurveMemory
{
    public const double MiddleM = 2.5;
    public const double PauseS = 1, JumpM = 0.5, TurnedRad = 0.35;

    private readonly List<(double Run, double Curvature)> _kept = new();   // metres driven then, curvature MiddleM ahead
    private double _run, _lastT = double.NaN, _lastHeading;
    private Vec2 _lastStart;

    /// <summary>One fix, before asking: another line, another way along it or a pause starts it anew.</summary>
    public void Step(double t, double speedMs, IList<Vec2> path)
    {
        double heading = PathAhead.StartHeading(path);
        double dt = t - _lastT, gone = speedMs * dt;
        double de = path[0].Easting - _lastStart.Easting, dn = path[0].Northing - _lastStart.Northing;
        if (!(dt >= 0 && dt <= PauseS) || Math.Sqrt(de * de + dn * dn) > gone + JumpM || Math.Abs(PathAhead.Wrap(heading - _lastHeading)) > TurnedRad)
        {
            _kept.Clear();
            gone = 0;
        }
        _run += gone;
        _lastT = t;
        _lastStart = path[0];
        _lastHeading = heading;
        _kept.Add((_run, Measured(path, MiddleM)));
        while (_kept.Count > 2 && _run - _kept[1].Run > MiddleM) _kept.RemoveAt(0);
    }

    /// <summary>The curvature <paramref name="aheadM"/> along the path (1/m, + turning right).</summary>
    public double At(IList<Vec2> path, double aheadM)
    {
        if (aheadM >= MiddleM || _kept.Count == 0) return Measured(path, aheadM);
        double when = _run - (MiddleM - Math.Max(0, aheadM));
        int i = _kept.Count - 1;
        while (i > 0 && _kept[i].Run > when) i--;
        if (i == _kept.Count - 1 || _kept[i].Run >= when) return _kept[i].Curvature;
        double f = (when - _kept[i].Run) / Math.Max(1e-9, _kept[i + 1].Run - _kept[i].Run);
        return _kept[i].Curvature + (_kept[i + 1].Curvature - _kept[i].Curvature) * f;
    }

    /// <summary>
    /// How much later than the measured dead time (s) the wheels have come round to a changing angle: the dead time is
    /// measured with about half of the way they lag behind in it. answerPerS: how firmly they close in on the angle asked
    /// (deg/s per degree to go; not known: a common one).
    /// </summary>
    public static double LagS(double answerPerS) =>
        double.IsNaN(answerPerS) || answerPerS <= 0 ? 0.15 : Math.Min(0.35, 0.45 / answerPerS);

    private static double Measured(IList<Vec2> path, double aheadM)
    {
        double at = Math.Max(1, aheadM - 1.5);
        return PathAhead.MeanCurvature(path, at, at + 3);
    }
}
