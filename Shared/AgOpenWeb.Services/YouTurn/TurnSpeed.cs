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

    public static bool ShouldSlowDown(double speedMs, double limitMs, double aheadM) =>
        speedMs > limitMs + MarginMs && aheadM <= Math.Max(AheadM, speedMs * AheadS);

    private static double Distance(Vec3 a, Vec3 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting)
        + (a.Northing - b.Northing) * (a.Northing - b.Northing));
}
