// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// How fast a planned U-turn can be driven (AgOpenGPS CTurnSpeed). A turn is drawn as arcs, but the wheels need
/// time to turn in: at speed the tractor swings wide of the arc's start, towards the boundary. And above some
/// sideways pull the front tyres slide on. The operator is told before the turn, once; it is never refused.
/// </summary>
public static class TurnSpeed
{
    /// <summary>How far beside the arc's start the tractor may swing (m).</summary>
    public const double SwingM = 0.3;
    /// <summary>The sideways pull the front tyres still hold on a field (m/s²).</summary>
    public const double SideMs2 = 1.5;
    /// <summary>No warning for less than this above the limit (m/s).</summary>
    public const double MarginMs = 0.3;
    /// <summary>Told this long before the turn (s), and at the least this far (m).</summary>
    public const double AheadS = 6, AheadM = 20;
    /// <summary>How far ahead of a turn, or of an end without one, the operator is told (m).</summary>
    public static double AheadOf(double speedMs) => Math.Max(AheadM, Math.Abs(speedMs) * AheadS);
    /// <summary>Nobody is told to go slower than this (m/s).</summary>
    public const double LeastMs = 1;

    /// <summary>The tightest radius of the path, over some metres (a single kink is no arc); infinite when straight.</summary>
    public static double TightestRadius(IReadOnlyList<Vec3> path)
    {
        const double Leg = 2;
        double tightest = double.PositiveInfinity;
        for (int b = 1; b < path.Count - 1; b++)
        {
            int a = b, c = b;
            double before = 0, after = 0;
            while (a > 0 && before < Leg) { before += Distance(path[a], path[a - 1]); a--; }
            while (c < path.Count - 1 && after < Leg) { after += Distance(path[c], path[c + 1]); c++; }
            if (before < Leg || after < Leg) continue;
            // the circle through the three points
            double ab = Distance(path[a], path[b]), bc = Distance(path[b], path[c]), ca = Distance(path[c], path[a]);
            double cross = Math.Abs((path[b].Easting - path[a].Easting) * (path[c].Northing - path[a].Northing)
                - (path[b].Northing - path[a].Northing) * (path[c].Easting - path[a].Easting));
            if (cross > 1e-6) tightest = Math.Min(tightest, ab * bc * ca / (2 * cross));
        }
        return tightest;
    }

    /// <summary>
    /// The highest speed (m/s) for an arc of this radius. Turning in over a length s, half of it before the arc,
    /// leaves the tractor s² / 24R beside it; s is the speed times the time the wheels need to the arc's angle.
    /// </summary>
    public static double LimitMs(double radiusM, double wheelbaseM, double wheelRateDegS)
    {
        if (!(radiusM > 0) || double.IsInfinity(radiusM)) return double.PositiveInfinity;
        double turnInS = Math.Atan(Math.Max(0.5, wheelbaseM) / radiusM) * 180 / Math.PI / Math.Max(1, wheelRateDegS);
        return Math.Max(LeastMs, Math.Min(Math.Sqrt(24 * SwingM * radiusM) / turnInS, Math.Sqrt(SideMs2 * radiusM)));
    }

    /// <summary>How far beside the path it may swing where one arc goes over into the other way round (m).</summary>
    public const double ReversalSwingM = 0.5;

    /// <summary>
    /// The highest speed for this path: its tightest arc, and where it goes from one side straight over to the other (a turn
    /// that swings out first) the wheels' way from side to side - with a slow motor that takes twice the arc's time, and at
    /// the speed the arc alone allows the tractor ran metres out of the turn.
    /// </summary>
    public static double LimitMs(IReadOnlyList<Vec3> path, double wheelbaseM, double wheelRateDegS)
    {
        double limit = LimitMs(TightestRadius(path), wheelbaseM, wheelRateDegS);
        double change = SharpestReversal(path);
        if (change < 0.05) return limit;
        // (each side's angle; the change of curvature k over a time T leaves k (vT)² / 24 beside the path)
        double swingS = 2 * Math.Atan(Math.Max(0.5, wheelbaseM) * change / 2) * 180 / Math.PI / Math.Max(1, wheelRateDegS);
        return Math.Max(LeastMs, Math.Min(limit, Math.Sqrt(24 * ReversalSwingM / change) / swingS));
    }

    /// <summary>The largest change of curvature (1/m) where the path bends one way and within a few metres the other; 0: nowhere.</summary>
    public static double SharpestReversal(IReadOnlyList<Vec3> path)
    {
        const double Leg = 3;
        double most = 0;
        for (int b = 1; b < path.Count - 1; b++)
        {
            double before = Bend(path, b, -1, Leg), after = Bend(path, b, 1, Leg);
            if (before * after < 0) most = Math.Max(most, Math.Abs(after - before));
        }
        return most;
    }

    // the mean curvature (1/m, + right) of the path over the leg before (-1) or after (1) a point; 0 without that much path
    private static double Bend(IReadOnlyList<Vec3> path, int at, int way, double leg)
    {
        double gone = 0, first = double.NaN, last = 0;
        for (int i = at; i + way >= 0 && i + way < path.Count && gone < leg; i += way)
        {
            Vec3 a = path[way > 0 ? i : i - 1], b = path[way > 0 ? i + 1 : i];
            double len = Distance(a, b);
            if (len < 0.01) continue;
            double heading = Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);
            if (double.IsNaN(first)) first = last = heading;
            last += Math.IEEERemainder(heading - last, 2 * Math.PI);
            gone += len;
        }
        return gone < leg ? 0 : way * (last - first) / gone;
    }

    public static bool ShouldSlowDown(double speedMs, double limitMs, double aheadM) =>
        speedMs > limitMs + MarginMs && aheadM <= Math.Max(AheadM, speedMs * AheadS);

    private static double Distance(Vec3 a, Vec3 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting)
        + (a.Northing - b.Northing) * (a.Northing - b.Northing));
}
