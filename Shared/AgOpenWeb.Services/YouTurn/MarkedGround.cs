// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using Clipper2Lib;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// The turns' field, ending at the lines the operator marked as the land's edge (<see cref="Boundary.TurnLimits"/>). The
/// turns keep to such a line as they keep to the field's boundary: they stay as far inside it as its own distance says, or
/// the general one, and go that far over it where the distance is negative, over the field's boundary too.
/// <para>What makes the turns keeps <see cref="GuidanceConfig.UTurnInset"/> from the end of the field it is given, so the field
/// ends at the line moved out by that less the line's distance; a turn needs to know nothing of the lines.</para>
/// <para>A line that the passes do not cross (within 15 degrees of them) ends none of them and is left out.</para>
/// <para><b>Thread.</b> The GPS cycle's worker only.</para>
/// </summary>
public sealed class MarkedGround : Boundary
{
    private const double Far = 20000, LeastCrossing = 0.26, LeastArea = 1, OverlapM = 1;

    // Out: square to the line, to the turning side. Beyond: the field there. By: how far out of the line the turns' field ends.
    private sealed record Mark(double E, double N, double LineE, double LineN, double OutE, double OutN, Paths64 Beyond, double By);

    private readonly List<Mark> _marks;

    private MarkedGround(Boundary whole, List<Mark> marks) { Whole = whole; _marks = marks; }

    /// <summary>The field for the turns without the marked lines, longer where the turns at a line may go over its boundary.</summary>
    public Boundary Whole { get; }

    /// <summary>How far over the field's boundary the turns at one of these lines may have to go (m), however near it the line is.</summary>
    internal static double MostOver(IReadOnlyList<TurnLimit> limits) => Math.Max(0, limits.Max(l => -(l.Distance ?? 0)));

    /// <param name="whole">The field for the turns without the lines.</param>
    /// <param name="longer">The field as long as the turns at the lines may need it (<see cref="MostOver"/>).</param>
    internal static MarkedGround? Build(Boundary whole, Boundary longer, IReadOnlyList<TurnLimit> limits, IReadOnlyList<Vec3> track, GuidanceConfig guidance)
    {
        Paths64 field = Field(whole), most = ReferenceEquals(whole, longer) ? field : Field(longer);
        var marks = new List<Mark>();
        foreach (var l in limits)
        {
            double e = (l.A.Easting + l.B.Easting) / 2, n = (l.A.Northing + l.B.Northing) / 2;
            double lineE = l.B.Easting - l.A.Easting, lineN = l.B.Northing - l.A.Northing, length = Math.Sqrt(lineE * lineE + lineN * lineN);
            if (!(length > 0.5)) continue;
            lineE /= length; lineN /= length;
            double least = double.MaxValue, outE = 0, outN = 0;
            foreach (int side in new[] { 1, -1 })
            {
                double nE = lineN * side, nN = -lineE * side;
                var part = Beyond(field, e, n, lineE, lineN, nE, nN, 0);
                if (part.Count == 0) { least = double.MaxValue; break; }   // the line's middle is not in the field
                double area = part.Sum(p => Math.Abs(Clipper.Area(p))) / (TurnGround.Scale * TurnGround.Scale);
                if (area < least) (least, outE, outN) = (area, nE, nN);
            }
            if (least is double.MaxValue or < LeastArea) continue;
            var (alongE, alongN) = WayAt(track, e, n);
            if (Math.Abs(alongE * outE + alongN * outN) < LeastCrossing) continue;
            marks.Add(new Mark(e, n, lineE, lineN, outE, outN, Beyond(most, e, n, lineE, lineN, outE, outN, 0),
                guidance.UTurnInset - (l.Distance ?? guidance.UTurnDistanceFromBoundary)));
        }
        if (marks.Count == 0) return null;

        // Longer first, over the boundary behind a line; then cut at the lines.
        if (!ReferenceEquals(whole, longer))
        {
            var parts = new Paths64(field);
            foreach (var m in marks.Where(m => m.By > 0))
                parts.AddRange(Clipper.Difference(Beyond(most, m.E, m.N, m.LineE, m.LineN, m.OutE, m.OutN, -OverlapM), Out(m, m.By), FillRule.NonZero));
            field = Clipper.Union(parts, FillRule.NonZero);
            whole = Like(whole, field) ?? whole;
        }
        var cut = new Paths64();
        foreach (var m in marks)
            cut.AddRange(m.By < 0 ? Beyond(field, m.E, m.N, m.LineE, m.LineN, m.OutE, m.OutN, m.By) : Clipper.Intersect(m.Beyond, Out(m, m.By), FillRule.NonZero));
        var ground = new MarkedGround(whole, marks);
        if (Like(whole, Clipper.Difference(field, cut, FillRule.NonZero)) is not { } left) return null;
        ground.OuterBoundary = left.OuterBoundary;
        ground.InnerBoundaries = whole.InnerBoundaries;
        ground.HeadlandPolygon = whole.HeadlandPolygon;
        ground.IsActive = whole.IsActive;
        return ground;
    }

    /// <summary>How far ahead of <paramref name="at"/> on its way (<paramref name="wayE"/>, <paramref name="wayN"/>, a unit
    /// vector) the marked line at this end of the pass is; null when there is none.</summary>
    internal double? Ahead(Vec3 at, double wayE, double wayN)
    {
        double? nearest = null;
        foreach (var m in _marks)
        {
            double crossing = wayE * m.OutE + wayN * m.OutN;
            if (crossing < LeastCrossing) continue;
            double s = ((m.E - at.Easting) * m.OutE + (m.N - at.Northing) * m.OutN) / crossing;
            double e = at.Easting + wayE * (s + 0.3), n = at.Northing + wayN * (s + 0.3);
            if (m.Beyond.Any(p => Inside(p, e, n)) && (nearest == null || s < nearest)) nearest = s;
        }
        return nearest;
    }

    private static Boundary? Like(Boundary whole, Paths64 paths)
    {
        if (paths.Count == 0) return null;
        var made = new Boundary
        {
            OuterBoundary = TurnGround.ToPolygon(paths.OrderByDescending(Clipper.Area).First(), whole.OuterBoundary!),
            InnerBoundaries = whole.InnerBoundaries, HeadlandPolygon = whole.HeadlandPolygon, IsActive = whole.IsActive,
        };
        return made.OuterBoundary.IsValid ? made : null;
    }

    private static Paths64 Field(Boundary whole)
    {
        var field = TurnGround.ToPath(whole.OuterBoundary!);
        if (!Clipper.IsPositive(field)) field.Reverse();
        return new Paths64 { field };
    }

    // The parts of the field on the turning side of a line moved out by so many metres, those where the line's own middle is
    // or, moved out, would be.
    private static Paths64 Beyond(Paths64 field, double e, double n, double lineE, double lineN, double outE, double outN, double by) =>
        new(Clipper.Intersect(field, new Paths64 { HalfPlane(e + outE * by, n + outN * by, lineE, lineN, outE, outN) }, FillRule.NonZero)
            .Where(p => Inside(p, e + outE * 0.05, n + outN * 0.05)));

    private static Paths64 Out(Mark m, double by) =>
        new() { HalfPlane(m.E + m.OutE * by, m.N + m.OutN * by, m.LineE, m.LineN, m.OutE, m.OutN) };

    private static Path64 HalfPlane(double e, double n, double lineE, double lineN, double outE, double outN)
    {
        Point64 At(double along, double away) => new((long)Math.Round((e + lineE * along + outE * away) * TurnGround.Scale),
            (long)Math.Round((n + lineN * along + outN * away) * TurnGround.Scale));
        var path = new Path64 { At(-Far, 0), At(Far, 0), At(Far, Far), At(-Far, Far) };
        if (!Clipper.IsPositive(path)) path.Reverse();
        return path;
    }

    private static bool Inside(Path64 path, double e, double n) => Clipper.PointInPolygon(
        new Point64((long)Math.Round(e * TurnGround.Scale), (long)Math.Round(n * TurnGround.Scale)), path) != PointInPolygonResult.IsOutside;

    // The track's own way where it comes nearest to a point.
    private static (double E, double N) WayAt(IReadOnlyList<Vec3> track, double e, double n)
    {
        double best = double.MaxValue, wayE = 0, wayN = 1;
        for (int i = 1; i < track.Count; i++)
        {
            double dE = track[i].Easting - track[i - 1].Easting, dN = track[i].Northing - track[i - 1].Northing, l2 = dE * dE + dN * dN;
            if (l2 < 1e-6) continue;
            double t = Math.Clamp(((e - track[i - 1].Easting) * dE + (n - track[i - 1].Northing) * dN) / l2, 0, 1);
            double oE = track[i - 1].Easting + t * dE - e, oN = track[i - 1].Northing + t * dN - n, d = oE * oE + oN * oN;
            if (d >= best) continue;
            double l = Math.Sqrt(l2);
            (best, wayE, wayN) = (d, dE / l, dN / l);
        }
        return (wayE, wayN);
    }
}
