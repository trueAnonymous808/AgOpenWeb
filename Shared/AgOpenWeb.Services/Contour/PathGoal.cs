// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.Contour;

/// <summary>Pure Pursuit's goal point on an open line (a contour strip).</summary>
public static class PathGoal
{
    /// <summary>
    /// The point <paramref name="distance"/> metres along the line from the place on it nearest the tractor
    /// (<paramref name="from"/>, between points a and b). Past the line's end it goes straight on: a goal that stopped
    /// there came under the wheels, and a few centimetres beside it were steered at with full lock.
    /// </summary>
    public static Vec2 Find(IReadOnlyList<Vec3> path, int a, int b, Vec2 from, bool forwards, double distance)
    {
        int count = path.Count, step = forwards ? 1 : -1, end = forwards ? count - 1 : 0;

        // the direction of the last half metre or so of the line (two points can lie on each other)
        var last = new Vec2(path[end].Easting, path[end].Northing);
        double de = 0, dn = 0;
        for (int i = end - step; i >= 0 && i < count; i -= step)
        {
            double length = Length(path[i].Easting, path[i].Northing, last);
            if (length < 0.5) continue;
            de = (last.Easting - path[i].Easting) / length;
            dn = (last.Northing - path[i].Northing) / length;
            break;
        }

        // already past the end: straight on from here
        bool onLastPiece = forwards ? b >= end : a <= end;
        if (onLastPiece && (from.Easting - last.Easting) * de + (from.Northing - last.Northing) * dn > 0)
            return new Vec2(from.Easting + de * distance, from.Northing + dn * distance);

        var at = from;
        double soFar = 0;
        for (int i = forwards ? b : a; i < count && i >= 0; i += step)
        {
            double length = Length(path[i].Easting, path[i].Northing, at);
            if (soFar + length > distance)
            {
                double j = (distance - soFar) / length;
                return new Vec2(at.Easting + j * (path[i].Easting - at.Easting), at.Northing + j * (path[i].Northing - at.Northing));
            }
            soFar += length;
            at = new Vec2(path[i].Easting, path[i].Northing);
        }
        return new Vec2(at.Easting + de * (distance - soFar), at.Northing + dn * (distance - soFar));
    }

    private static double Length(double easting, double northing, Vec2 to) =>
        Math.Sqrt((easting - to.Easting) * (easting - to.Easting) + (northing - to.Northing) * (northing - to.Northing));
}
