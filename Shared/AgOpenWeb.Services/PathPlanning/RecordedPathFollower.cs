// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.PathPlanning;

/// <summary>
/// Pure Pursuit along a recorded route, or along the Dubins approach to it (AgOpenGPS
/// CRecordedPath.PurePursuitRecPath / PurePursuitDubins). The GPS pipeline runs it every cycle
/// while a route plays, so AutoSteer steers along it like any line (P7: it used to steer only
/// the built-in simulator's wheel). Positions are the pivot, headings compass radians.
/// </summary>
public sealed class RecordedPathFollower
{
    private readonly IReadOnlyList<Vec3> _path;
    private readonly bool _approach;
    private int _closest;
    private const double SearchAheadM = 15, FarOffM = 5;

    /// <param name="path">The points to follow, in order.</param>
    /// <param name="startIndex">Where the search for the nearest point starts.</param>
    /// <param name="approach">The Dubins approach (a goal 5 points ahead) rather than the route (3).</param>
    public RecordedPathFollower(IReadOnlyList<Vec3> path, int startIndex, bool approach)
    {
        _path = path;
        _approach = approach;
        _closest = Math.Clamp(startIndex, 0, Math.Max(0, path.Count - 1));
    }

    public IReadOnlyList<Vec3> Path => _path;

    /// <summary>Adds the points from just behind the nearest one on; gives what is missing of the length at the path's end.</summary>
    public double Ahead(List<Vec3> into, double lengthM)
    {
        for (int i = Math.Max(0, _closest - 2); i < _path.Count && lengthM > 0; i++)
        {
            into.Add(_path[i]);
            if (i > _closest) lengthM -= Math.Sqrt((_path[i].Easting - _path[i - 1].Easting) * (_path[i].Easting - _path[i - 1].Easting) + (_path[i].Northing - _path[i - 1].Northing) * (_path[i].Northing - _path[i - 1].Northing));
        }
        return lengthM;
    }

    /// <summary>Steer angle (degrees, + right), cross-track error (m, + right of the path), the goal point.</summary>
    public readonly record struct Steer(double SteerAngleDegrees, double CrossTrackError, double GoalE, double GoalN);

    /// <summary>The steer for the pivot at (e, n) heading <paramref name="headingRad"/>; null at the
    /// end of the path, where there is nothing left ahead to steer to.</summary>
    public Steer? Follow(double e, double n, double headingRad, double wheelbase, double maxSteerDegrees)
    {
        int count = _path.Count;
        if (count < 2) return null;

        // The nearest point, searched forward from the last one (a little back, for tight curves). Only the stretch the tractor
        // can have come on by: a route that crosses itself or goes round twice has a later lap as near, and the end of the route
        // came laps early. Farther on only where that stretch is far away: driven by hand to another place.
        int from = Math.Max(0, _closest - (_approach ? 3 : 5));
        double best = double.MaxValue, along = 0;
        for (int i = from, last = _closest; i < count; i++)
        {
            if (i > last)
            {
                along += Math.Sqrt((_path[i].Easting - _path[i - 1].Easting) * (_path[i].Easting - _path[i - 1].Easting) + (_path[i].Northing - _path[i - 1].Northing) * (_path[i].Northing - _path[i - 1].Northing));
                if (along > SearchAheadM && best < FarOffM * FarOffM) break;
            }
            double dx = _path[i].Easting - e, dy = _path[i].Northing - n;
            double d = dx * dx + dy * dy;
            if (d < best) { best = d; _closest = i; }
        }
        if (_closest >= count - 2) return null;

        int ahead = _approach
            ? Math.Max(1, Math.Min(5, count - _closest - 1))
            : Math.Max(2, Math.Min(3, count - _closest - 1));
        var goal = _path[Math.Min(_closest + ahead, count - 1)];
        double gx = goal.Easting - e, gy = goal.Northing - n;
        double lookSq = gx * gx + gy * gy;

        double steerRad = 0;
        if (lookSq > 0.01)
        {
            double cosH = Math.Cos(headingRad), sinH = Math.Sin(headingRad);
            double right = gx * cosH - gy * sinH;   // across, + right
            double forward = gx * sinH + gy * cosH;
            double wb = Math.Max(wheelbase, 2.0);
            steerRad = forward > 0.1 ? Math.Atan2(2.0 * wb * right, lookSq) : (right > 0 ? 0.5 : -0.5);
            double max = maxSteerDegrees * Math.PI / 180.0;
            steerRad = Math.Clamp(steerRad, -max, max);
        }

        // Distance from the segment ahead of the nearest point, + when the pivot is right of it.
        var a = _path[_closest];
        var b = _path[_closest + 1];
        double sx = b.Easting - a.Easting, sy = b.Northing - a.Northing;
        double len = Math.Sqrt(sx * sx + sy * sy);
        double xte = len > 0.01 ? ((e - a.Easting) * sy - (n - a.Northing) * sx) / len : 0;

        return new Steer(steerRad * 180.0 / Math.PI, xte, goal.Easting, goal.Northing);
    }
}

/// <summary>A path AutoSteer follows in the place of the track: a recorded route, a road route.</summary>
public interface IPathGuide
{
    /// <summary>The steer for the pivot at (e, n); null where it cannot be followed (any more).</summary>
    RecordedPathFollower.Steer? Follow(double e, double n, double headingRad, double wheelbase, double maxSteerDegrees);

    /// <summary>The points ahead of where the last <see cref="Follow"/> was, for the model to plan along; false: none to give.</summary>
    bool Ahead(List<Vec3> into, double lengthM) => false;

    /// <summary>Why AutoSteer goes off when <see cref="Follow"/> gives null.</summary>
    string EndReason { get; }
}

/// <summary>
/// A played route as the GPS pipeline follows it: the Dubins approach, then the route from the
/// point the approach leads to, handed over in the same cycle (no gap where AutoSteer has no
/// line). The search starts there, not at the route's nearest point: a lap's two ends can lie
/// side by side.
/// </summary>
public sealed class RecordedRouteGuide : IPathGuide
{
    public string EndReason => Pipeline.GpsPipelineService.RecordedPathEndReason;

    private readonly IReadOnlyList<Vec3> _route;
    private readonly int _routeStart;
    private RecordedPathFollower _current;
    private bool _onRoute;

    public RecordedRouteGuide(IReadOnlyList<Vec3>? approach, IReadOnlyList<Vec3> route, int routeStartIndex)
    {
        route = _route = SmartSteering.PathAhead.Smoothed(route);
        _routeStart = routeStartIndex;
        _onRoute = approach is not { Count: >= 2 };
        _current = _onRoute ? new RecordedPathFollower(route, routeStartIndex, approach: false) : new RecordedPathFollower(approach!, 0, approach: true);
    }

    public bool Ahead(List<Vec3> into, double lengthM)
    {
        bool some = PointsAhead(into, lengthM);
        if (some) SmartSteering.PathAhead.Densify(into);
        return some;
    }

    private bool PointsAhead(List<Vec3> into, double lengthM)
    {
        into.Clear();
        double left = _current.Ahead(into, lengthM);
        if (_onRoute || into.Count == 0) return into.Count > 2;
        // On to the route, from its first point beyond the approach's end. Taken from two points before that, 12 m back where the
        // route has few points, the path folded back on itself, and the tractor swerved 28 degrees off a straight route.
        for (int i = _routeStart; i < _route.Count && left > 0; i++)
        {
            var last = into[^1];
            double de = _route[i].Easting - last.Easting, dn = _route[i].Northing - last.Northing;
            if (de * Math.Sin(last.Heading) + dn * Math.Cos(last.Heading) < 0.1 && i < _routeStart + 5 && Math.Sqrt(de * de + dn * dn) < 5) continue;
            into.Add(_route[i]);
            left -= Math.Sqrt(de * de + dn * dn);
        }
        return into.Count > 2;
    }

    /// <summary>The steer along the approach or the route; null at the route's end.</summary>
    public RecordedPathFollower.Steer? Follow(double e, double n, double headingRad, double wheelbase, double maxSteerDegrees)
    {
        if (_current.Follow(e, n, headingRad, wheelbase, maxSteerDegrees) is { } s) return s;
        if (_onRoute) return null;
        _onRoute = true;
        _current = new RecordedPathFollower(_route, _routeStart, approach: false);
        return _current.Follow(e, n, headingRad, wheelbase, maxSteerDegrees);
    }
}
