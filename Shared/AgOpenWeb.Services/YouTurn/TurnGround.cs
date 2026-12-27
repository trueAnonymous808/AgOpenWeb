// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using Clipper2Lib;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// The ground the turns may use. With a U-turn distance from the boundary of nothing or more it is the field; with a
/// negative one the operator lets the turns go that far over the boundary, and the field is longer by it at both ends of
/// the passes. Only there: no wider, so that no pass beside the field is taken for one to turn onto.
/// <para>
/// All kinds of turn get this field and a distance of nothing (<see cref="GuidanceConfig.UTurnInset"/>), so none of them has to know of it.
/// The sections, the coverage and the drawing keep to the field itself. A hard boundary (a wall, a ditch) is not
/// crossed, and obstacles are kept <see cref="GuidanceConfig.DefaultUTurnDistanceFromBoundary"/> away.
/// </para>
/// <para>
/// Where the operator marked the line the turns start at (<see cref="Boundary.TurnStarts"/>), it ends there
/// (<see cref="MarkedGround"/>).
/// </para>
/// <para><b>Thread.</b> The GPS cycle's worker only.</para>
/// </summary>
public sealed class TurnGround
{
    internal const double Scale = 1000;

    private readonly record struct Key(object Boundary, object Points, int Count, bool Hard, int Inner, long DriveThrough,
        double Over, object? Track, int TrackCount, double First, double Last);
    private Key _key;
    private Boundary? _ground;
    private (Boundary? Whole, object? Marks, object? Track, int TrackCount) _markedKey;
    private Boundary? _marked;

    /// <summary>The field for the turns; <paramref name="boundary"/> itself where the turns stay in it.</summary>
    public Boundary? For(Boundary? boundary, Models.Track.Track? track, GuidanceConfig guidance)
    {
        var whole = Longer(boundary, track, guidance);
        var marks = boundary?.TurnStarts;
        if (marks is not { Count: > 0 } || whole?.OuterBoundary is not { IsValid: true }
            || track is not { Points.Count: >= 2, IsClosed: false, IsPivot: false })
            return whole;
        var key = (whole, (object)marks, (object)track.Points, track.Points.Count);
        if (_marked == null || !ReferenceEquals(whole, _markedKey.Whole) || !ReferenceEquals(marks, _markedKey.Marks)
            || !ReferenceEquals(track.Points, _markedKey.Track) || track.Points.Count != _markedKey.TrackCount)
        {
            _markedKey = key;
            var before = _marked as MarkedGround;
            var built = MarkedGround.Build(whole, marks, track.Points);
            built?.LearnFrom(before);
            _marked = built ?? whole;
        }
        return _marked;
    }

    private Boundary? Longer(Boundary? boundary, Models.Track.Track? track, GuidanceConfig guidance)
    {
        double over = guidance.UTurnOverBoundary;
        if (over <= 0 || boundary?.OuterBoundary is not { IsValid: true, IsHard: false } outer
            || track is not { Points.Count: >= 2, IsClosed: false, IsPivot: false })
            return boundary;
        long driveThrough = 0;
        foreach (var b in boundary.InnerBoundaries) driveThrough = driveThrough * 31 + (b.IsDriveThrough ? 1 : 2);
        var p = track.Points;
        double first = Heading(p[0], p[1]), last = Heading(p[^2], p[^1]);
        var key = new Key(boundary, outer.Points, outer.Points.Count, outer.IsHard, boundary.InnerBoundaries.Count, driveThrough, over, p, p.Count, first, last);
        if (_ground == null || key != _key)
        {
            _key = key;
            _ground = Build(boundary, outer, over, first, last) ?? boundary;
        }
        return _ground;
    }

    private static double Heading(Models.Base.Vec3 a, Models.Base.Vec3 b) => Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing);

    private static Boundary? Build(Boundary boundary, BoundaryPolygon outer, double over, double first, double last)
    {
        var field = ToPath(outer);
        if (!Clipper.IsPositive(field)) field.Reverse();
        var parts = new Paths64 { field };
        foreach (double heading in Math.Abs(Math.Sin(first - last)) < 1e-3 ? new[] { first } : new[] { first, last })
        {
            long de = (long)(Math.Sin(heading) * over * Scale), dn = (long)(Math.Cos(heading) * over * Scale);
            // What each side of the field sweeps when the field is moved along the pass, both ways.
            for (int i = 0; i < field.Count; i++)
            {
                Point64 a = field[i], b = field[(i + 1) % field.Count];
                var side = new Path64 { new(a.X - de, a.Y - dn), new(b.X - de, b.Y - dn), new(b.X + de, b.Y + dn), new(a.X + de, a.Y + dn) };
                if (Clipper.Area(side) == 0) continue;
                if (!Clipper.IsPositive(side)) side.Reverse();
                parts.Add(side);
            }
        }
        var joined = Clipper.Union(parts, FillRule.NonZero);
        if (joined.Count == 0) return null;
        var ground = new Boundary
        {
            OuterBoundary = ToPolygon(joined.OrderByDescending(Clipper.Area).First(), outer),
            HeadlandPolygon = boundary.HeadlandPolygon,
            IsActive = boundary.IsActive,
        };
        foreach (var inner in boundary.InnerBoundaries)
        {
            var wider = inner is { IsValid: true, IsDriveThrough: false }
                ? Clipper.InflatePaths(new Paths64 { ToPath(inner) }, GuidanceConfig.DefaultUTurnDistanceFromBoundary * Scale, JoinType.Miter, EndType.Polygon)
                : null;
            ground.InnerBoundaries.Add(wider is { Count: > 0 } ? ToPolygon(wider.OrderByDescending(Clipper.Area).First(), inner) : inner);
        }
        return ground.OuterBoundary.IsValid ? ground : null;
    }

    internal static Path64 ToPath(BoundaryPolygon polygon) =>
        new(polygon.Points.Select(p => new Point64((long)Math.Round(p.Easting * Scale), (long)Math.Round(p.Northing * Scale))));

    internal static BoundaryPolygon ToPolygon(Path64 path, BoundaryPolygon like)
    {
        var points = new List<BoundaryPoint>(path.Count);
        for (int i = 0; i < path.Count; i++)
        {
            Point64 a = path[i], b = path[(i + 1) % path.Count];
            double heading = Math.Atan2(b.X - a.X, b.Y - a.Y);
            points.Add(new BoundaryPoint(a.X / Scale, a.Y / Scale, heading < 0 ? heading + 2 * Math.PI : heading));
        }
        return new BoundaryPolygon { Points = points, IsHard = like.IsHard, IsDriveThrough = like.IsDriveThrough };
    }
}
