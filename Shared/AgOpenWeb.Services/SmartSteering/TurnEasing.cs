// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// A planned U-turn as wheels can drive it. It is drawn as arcs and straights, and where one goes over into the other the wheels
/// would have to be somewhere else at once. The mean of the path over the way driven while they turn has the same arcs, with the
/// wheels going over evenly in between, half before the arc begins and half after; it lies inside an arc by the way squared / 24
/// radii (4 cm at 9 km/h), never outside, and leaves and comes onto a pass on the pass's own line. Towards the turn's end the way
/// grows to 2.5 times as much: the wheels need that much room to come straight again without running over the pass.
/// </summary>
public sealed class TurnEasing
{
    private const double StepM = 0.25, PointsApartM = 0.5;   // the eased path's points, and the planner's
    private const double LeastWayM = 1;                      // (two of the planner's points: from one to the next it is a chord)
    private const double ChangeWithinM = 3, CornerRad = 1;
    // The wheels let go of the arc at their full speed came straight too late whenever anything was a little other than reckoned
    // (a motor slower to that side, its delay, the driver speeding up again): the implement 8.3 cm beside the pass on the average
    // of 70 machines with half as much again, 7.6 with twice and 6.7 with this. An arc of a quarter round (1.57 radii) keeps
    // some of its full bend.
    private const double RoomAtEnd = 2.5, MostRadiiAtEnd = 1.4, MostOfLastArc = 0.9;

    private readonly List<double> _along = new(), _sumE = new(), _sumN = new();
    private readonly List<Vec2> _points = new(), _before = new(), _after = new();
    private readonly List<Vec3> _once = new(), _eased = new();
    private readonly List<double> _bendAt = new(), _bendDeg = new();

    // the turn it was worked out for
    private Vec3 _first, _middle, _last;
    private TurnEnds _ends;
    private int _count;
    private double _wheelbaseM, _wayM, _wayOutM;
    private double _lengthM, _changeDeg, _tightest, _lastArcM;
    private bool _corner;

    /// <summary>The way (m) the turn returned last is eased over; 0: it is the planner's own.</summary>
    public double WayM => _wayM;

    /// <summary>How far beyond the planner's last point the turn returned last goes on along the pass (m).</summary>
    public double BeyondEndM => _wayM > 0 ? _wayOutM / 2 : 0;

    /// <summary>A place on the turn returned last, as a part of it (0 to 1), as a part of the planner's.</summary>
    public double OfPlanned(double part) =>
        _wayM > 0 ? (part * (_lengthM + (_wayM + _wayOutM) / 2) - _wayM / 2) / _lengthM : part;

    /// <summary>
    /// The turn eased for this speed (m/s) and these wheels (degrees a second), a point every quarter of a metre, on along
    /// the passes by half the way at both <paramref name="ends"/>; worked out anew for another turn, or once the way is
    /// another by a quarter of a metre. It has the same number of points at any speed, so a place on it stays the same
    /// place. A path with a corner in it comes back as it is.
    /// </summary>
    public IReadOnlyList<Vec3> Eased(IReadOnlyList<Vec3> turn, double wheelbaseM, double speedMs, double rateDegS, TurnEnds ends = default)
    {
        bool same = turn.Count == _count && wheelbaseM == _wheelbaseM && turn[0].Equals(_first) && turn[^1].Equals(_last) && turn[_count / 2].Equals(_middle) && ends.Equals(_ends);
        if (!same)
        {
            (_count, _wheelbaseM, _first, _middle, _last, _ends) = (turn.Count, wheelbaseM, turn[0], turn[turn.Count / 2], turn[^1], ends);
            Look(turn, wheelbaseM);
        }
        // the way driven while the wheels turn as far as the turn's largest change asks for, no more than the tightest arc's radius
        double way = _corner || _tightest < 1e-4 || _lengthM < 1 ? 0
            : Math.Max(LeastWayM, Math.Min(1 / _tightest, Math.Max(0, speedMs) * _changeDeg / Math.Max(1, rateDegS)));
        double wayOut = Math.Max(way, Math.Min(RoomAtEnd * way, Math.Min(MostRadiiAtEnd / _tightest, MostOfLastArc * _lastArcM)));
        if (way == 0) { _wayM = 0; return turn; }
        if (same && _wayM > 0 && Math.Abs(way - _wayM) < 0.25 && Math.Abs(wayOut - _wayOutM) < 0.25) return _eased;
        _wayM = 0;   // (nothing is worked out until it is done: the turn before is never returned for this one)
        int steps = Math.Max(1, (int)Math.Ceiling(_lengthM / StepM));
        Mean(turn, ends, way, wayOut, steps, _once);
        // Once over the way between the planner's points as well: they are joined by chords, and a mean that holds now four of
        // their corners, now five, bends more and less in turn, with the wheels after it
        Mean(_once, default, PointsApartM, PointsApartM, steps, _eased);
        (_wayM, _wayOutM) = (way, wayOut);
        return _eased;
    }

    // how long the turn is, how tight, and how far the wheels have to go where it changes most
    private void Look(IReadOnlyList<Vec3> turn, double wheelbaseM)
    {
        _bendAt.Clear(); _bendDeg.Clear();
        (_lengthM, _changeDeg, _tightest, _lastArcM, _corner) = (0, 0, 0, 0, false);
        double before = 0;
        int since = 0;
        for (int i = 1; i < turn.Count; i++)
        {
            double e1 = turn[i].Easting - turn[i - 1].Easting, n1 = turn[i].Northing - turn[i - 1].Northing, len = Math.Sqrt(e1 * e1 + n1 * n1);
            _lengthM += len;
            if (i + 1 == turn.Count) break;
            double e2 = turn[i + 1].Easting - turn[i].Easting, n2 = turn[i + 1].Northing - turn[i].Northing, next = Math.Sqrt(e2 * e2 + n2 * n2);
            if (len < 0.05 || next < 0.05) continue;
            double corner = PathAhead.Wrap(Math.Atan2(e2, n2) - Math.Atan2(e1, n1)), bend = corner / ((len + next) / 2);
            if (Math.Abs(corner) > CornerRad) { _corner = true; continue; }
            // (of two bends beside each other the lesser: a single kink between two points is no arc)
            double both = bend * before <= 0 ? 0 : Math.Abs(bend) < Math.Abs(before) ? bend : before;
            before = bend;
            _tightest = Math.Max(_tightest, Math.Abs(both));
            _bendAt.Add(_lengthM);
            _bendDeg.Add(Math.Atan(wheelbaseM * both) * 180 / Math.PI);
            while (_lengthM - _bendAt[since] > ChangeWithinM) since++;
            for (int k = since; k < _bendDeg.Count; k++) _changeDeg = Math.Max(_changeDeg, Math.Abs(_bendDeg[^1] - _bendDeg[k]));
        }
        // the last arc: from where it lets go back to where it began, at more than half of the tightest bend
        double full = Math.Atan(wheelbaseM * _tightest) * 180 / Math.PI / 2;
        int end = _bendDeg.Count - 1;
        while (end > 0 && Math.Abs(_bendDeg[end]) < full) end--;
        int begin = end;
        while (begin > 0 && _bendDeg[begin - 1] * Math.Sign(_bendDeg[end]) >= full) begin--;
        if (end >= 0) _lastArcM = _bendAt[end] - _bendAt[begin];
        // (an arc that begins with the turn's first point: the pass before it is straight)
        if (_bendDeg.Count > 0) _changeDeg = Math.Max(_changeDeg, Math.Max(Math.Abs(_bendDeg[Math.Min(1, _bendDeg.Count - 1)]), Math.Abs(_bendDeg[^1])));
    }

    // every place the mean of the path from half the way before it to half the way after it
    private void Mean(IReadOnlyList<Vec3> path, TurnEnds ends, double wayM, double wayOutM, int steps, List<Vec3> into)
    {
        _points.Clear(); _along.Clear(); _sumE.Clear(); _sumN.Clear();
        foreach (var p in path)
            if (_points.Count == 0 || Dist(_points[^1], p.Easting, p.Northing) > 0.01) _points.Add(new Vec2(p.Easting, p.Northing));
        Beyond(0, 1, ends.Before, wayM, _before);
        Beyond(_points.Count - 1, -1, ends.After, wayOutM, _after);
        _before.Reverse();
        _points.InsertRange(0, _before);
        _points.AddRange(_after);
        double s = 0, e = 0, n = 0;
        _along.Add(0); _sumE.Add(0); _sumN.Add(0);
        for (int i = 1; i < _points.Count; i++)
        {
            Vec2 a = _points[i - 1], b = _points[i];
            double len = Dist(a, b.Easting, b.Northing);
            s += len;
            e += len * (a.Easting + b.Easting) / 2;
            n += len * (a.Northing + b.Northing) / 2;
            _along.Add(s); _sumE.Add(e); _sumN.Add(n);
        }
        into.Clear();
        int lo = 0, hi = 0;
        for (int i = 0; i <= steps; i++)
        {
            double at = (s - wayOutM) * i / steps, way = wayM + (wayOutM - wayM) * i / steps;
            var (e1, n1) = Upto(at, ref lo);
            var (e2, n2) = Upto(at + way, ref hi);
            into.Add(new Vec3((e2 - e1) / way, (n2 - n1) / way, 0));
        }
        for (int i = 0; i < into.Count; i++)
        {
            var (a, b) = i + 1 < into.Count ? (into[i], into[i + 1]) : (into[i - 1], into[i]);
            into[i] = new Vec3(into[i].Easting, into[i].Northing, Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing));
        }
    }

    // The pass beyond an end, so that the mean there is the pass's own line, and straight on where it is not known (any further);
    // way: to the next point inwards. Straight on from a curve, the eased turn began 35 cm beside the pass and 7 degrees across
    // it, and the wheels went to one stop and to the other for it.
    private void Beyond(int end, int way, IReadOnlyList<Vec3>? pass, double byM, List<Vec2> into)
    {
        into.Clear();
        Vec2 at = _points[end];
        double heading = Heading(end + way, end);
        for (int i = 0; pass != null && i < pass.Count; i++)
        {
            double e = pass[i].Easting - at.Easting, n = pass[i].Northing - at.Northing, len = Math.Sqrt(e * e + n * n);
            if (len < 0.05) continue;
            heading = Math.Atan2(e, n);
            if (len >= byM) break;
            byM -= len;
            into.Add(at = new Vec2(pass[i].Easting, pass[i].Northing));
        }
        // An arc from the end on: it is reached by its tangent. (The first chord is half a corner round already: 2 degrees)
        if (pass is not { Count: > 0 } && _points.Count > 3)
        {
            double last = PathAhead.Wrap(heading - Heading(end + 2 * way, end + way));
            double other = PathAhead.Wrap(Heading(end + 2 * way, end + way) - Heading(end + 3 * way, end + 2 * way));
            if (Math.Abs(last - other) < Math.Abs(last) / 4) heading += last / 2;
        }
        // (nothing left over but the rounding, when the way ends on a point of the pass: a stretch without a length has no places)
        if (byM > 1e-6 || into.Count == 0) into.Add(new Vec2(at.Easting + Math.Sin(heading) * byM, at.Northing + Math.Cos(heading) * byM));
    }

    private double Heading(int from, int to) => Math.Atan2(_points[to].Easting - _points[from].Easting, _points[to].Northing - _points[from].Northing);

    // the sum of the places up to a distance along the path
    private (double E, double N) Upto(double at, ref int i)
    {
        while (i + 2 < _along.Count && _along[i + 1] < at) i++;
        double gone = at - _along[i], len = _along[i + 1] - _along[i], f = len > 0 ? gone / len : 0;
        Vec2 a = _points[i], b = _points[i + 1];
        return (_sumE[i] + gone * (a.Easting + f / 2 * (b.Easting - a.Easting)), _sumN[i] + gone * (a.Northing + f / 2 * (b.Northing - a.Northing)));
    }

    /// <summary>The wheels' angle (degrees) that follows a path, at places <paramref name="stepM"/> apart from
    /// <paramref name="fromM"/> on; <paramref name="straightDeg"/>: the angle the tractor drives straight with.</summary>
    public static void WheelsAlong(IReadOnlyList<Vec2> path, double fromM, double stepM, double wheelbaseM, double straightDeg, double[] into)
    {
        int i = 0;
        double start = 0, len = path.Count > 1 ? Dist(path[0], path[1].Easting, path[1].Northing) : 0;
        for (int k = 0; k < into.Length; k++)
        {
            double at = fromM + (k + 0.5) * stepM;
            while (i + 2 < path.Count && at > start + len)
            {
                start += len;
                i++;
                len = Dist(path[i], path[i + 1].Easting, path[i + 1].Northing);
            }
            double f = len > 0 ? Math.Clamp((at - start) / len, 0, 1) : 0;
            into[k] = Math.Atan(wheelbaseM * ((1 - f) * BendAt(path, i) + f * BendAt(path, i + 1))) * 180 / Math.PI + straightDeg;
        }
    }

    // how the path bends at one of its points (1/m, + right). The first stretch, from beside the tractor to the next point, is only
    // a piece of one: what it says of the bend is left out, and it bends as the next one does
    private static double BendAt(IReadOnlyList<Vec2> path, int i)
    {
        if (path.Count < 3 || i > path.Count - 2) return 0;
        i = Math.Max(Math.Min(2, path.Count - 2), i);
        double e1 = path[i].Easting - path[i - 1].Easting, n1 = path[i].Northing - path[i - 1].Northing;
        double e2 = path[i + 1].Easting - path[i].Easting, n2 = path[i + 1].Northing - path[i].Northing;
        double l1 = Math.Sqrt(e1 * e1 + n1 * n1), l2 = Math.Sqrt(e2 * e2 + n2 * n2);
        return l1 < 1e-6 || l2 < 1e-6 ? 0 : PathAhead.Wrap(Math.Atan2(e2, n2) - Math.Atan2(e1, n1)) / ((l1 + l2) / 2);
    }

    private static double Dist(Vec2 a, double e, double n) => Math.Sqrt((a.Easting - e) * (a.Easting - e) + (a.Northing - n) * (a.Northing - n));
}
