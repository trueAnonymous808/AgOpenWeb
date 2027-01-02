// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>What the front wheels do now and can do: where they stand (degrees, right positive), how fast they turn and how
/// late they begin to.</summary>
public readonly record struct WheelsNow(double Deg, double RateDegS, double DeadS);

/// <summary>
/// How far beside a turn's path the tractor comes when it is steered back onto it from where it has been driven to by hand.
/// Near the path is not enough: with the wheels turned the other way, or in an arc that already takes the full lock, it
/// runs metres out before they have come round. Driven ahead here with a tractor of the same wheels, steered at a point of
/// the path ahead of it.
/// </summary>
internal static class WayOntoPath
{
    private const double StepS = 0.1, MostS = 20;
    /// <summary>Back on the path: this near (m) and this well along it (rad).</summary>
    private const double OnM = 0.5, AlongRad = 0.15;

    /// <summary>The furthest it is from the path (m) until it is on it, or the path ends.</summary>
    /// <param name="from">The path's point it is at now: the nearest one is looked for from there on.</param>
    /// <param name="heading">Radians, clockwise from north.</param>
    public static double WidestM(IReadOnlyList<Vec3> path, int from, double easting, double northing, double heading, double speedMs,
        WheelsNow wheels, double wheelbaseM, double maxDeg)
    {
        double v = Math.Max(0.5, Math.Abs(speedMs)), wheel = Math.Clamp(wheels.Deg, -maxDeg, maxDeg), widest = 0;
        double ahead = Math.Clamp(wheelbaseM + v, 3, 10), most = Math.Max(1, wheels.RateDegS) * StepS;
        int at = from;
        for (double t = 0; t < MostS; t += StepS)
        {
            double off = Nearest(path, ref at, easting, northing);
            widest = Math.Max(widest, off);
            if (at >= path.Count - 1) break;
            double along = Math.Atan2(path[at + 1].Easting - path[at].Easting, path[at + 1].Northing - path[at].Northing);
            if (off < OnM && Math.Abs(Math.IEEERemainder(heading - along, 2 * Math.PI)) < AlongRad) break;
            int goal = at;
            for (double gone = 0; goal < path.Count - 1 && gone < ahead; goal++)
                gone += Math.Sqrt(Squared(path[goal], path[goal + 1].Easting, path[goal + 1].Northing));
            double de = path[goal].Easting - easting, dn = path[goal].Northing - northing, far = Math.Max(1, Math.Sqrt(de * de + dn * dn));
            double turn = Math.IEEERemainder(Math.Atan2(de, dn) - heading, 2 * Math.PI);
            double want = Math.Abs(turn) > Math.PI / 2 ? Math.Sign(turn) * maxDeg : Math.Atan(2 * wheelbaseM * Math.Sin(turn) / far) * 180 / Math.PI;
            if (t >= wheels.DeadS) wheel += Math.Clamp(Math.Clamp(want, -maxDeg, maxDeg) - wheel, -most, most);
            heading += v * StepS * Math.Tan(wheel * Math.PI / 180) / wheelbaseM;
            easting += v * StepS * Math.Sin(heading);
            northing += v * StepS * Math.Cos(heading);
        }
        return widest;
    }

    // The path's nearest point at most 15 m on from where it was: one that comes back beside itself is not jumped along.
    private static double Nearest(IReadOnlyList<Vec3> path, ref int at, double e, double n)
    {
        double best = double.MaxValue, gone = 0;
        int i = at, found = at;
        for (; i < path.Count && gone < 15; i++)
        {
            double d = Squared(path[i], e, n);
            if (d < best) { best = d; found = i; }
            if (i + 1 < path.Count) gone += Math.Sqrt(Squared(path[i], path[i + 1].Easting, path[i + 1].Northing));
        }
        at = found;
        return Math.Sqrt(best);
    }

    private static double Squared(Vec3 a, double e, double n) => (a.Easting - e) * (a.Easting - e) + (a.Northing - n) * (a.Northing - n);
}
