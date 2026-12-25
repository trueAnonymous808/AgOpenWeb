// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using Clipper2Lib;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// The turns' field, ending at the lines where the operator wants the turns to start. The state machine works with it
/// as it is: the end of a pass is at the line. A turn needs the ground beyond the line, so the turn builder asks for
/// the lines moved out by the turn's depth (<see cref="Moved"/>), never past the field itself (<see cref="Whole"/>):
/// where the room beyond a line is less than the turn needs, the turn starts before the line.
/// <para>A line that the passes do not cross (within 15 degrees of them) ends none of them and is left out.</para>
/// <para><b>Thread.</b> The GPS cycle's worker only.</para>
/// </summary>
public sealed class MarkedGround : Boundary
{
    private const double Far = 20000, LeastCrossing = 0.26, LeastArea = 1;

    // Along: the way the passes run out over the line. Out: square to the line. Beyond: the field on the turning side.
    private sealed record Mark(double E, double N, double OutE, double OutN, double AlongE, double AlongN, double LineE, double LineN, Paths64 Beyond);

    private readonly List<Mark> _marks;

    private MarkedGround(Boundary whole, List<Mark> marks) { Whole = whole; _marks = marks; }

    /// <summary>The field for the turns without the marked lines.</summary>
    public Boundary Whole { get; }

    /// <summary>How far the lines were moved out for the last turn that started at one: the next is much the same.</summary>
    internal double? LastMove { get; set; }

    internal static MarkedGround? Build(Boundary whole, IReadOnlyList<TurnStart> starts, IReadOnlyList<Vec3> track)
    {
        var field = Field(whole);
        var marks = new List<Mark>();
        foreach (var s in starts)
        {
            double e = (s.A.Easting + s.B.Easting) / 2, n = (s.A.Northing + s.B.Northing) / 2;
            double lineE = s.B.Easting - s.A.Easting, lineN = s.B.Northing - s.A.Northing, length = Math.Sqrt(lineE * lineE + lineN * lineN);
            if (!(length > 0.5)) continue;
            lineE /= length; lineN /= length;
            Paths64? beyond = null;
            double least = double.MaxValue, outE = 0, outN = 0;
            foreach (int side in new[] { 1, -1 })
            {
                double nE = lineN * side, nN = -lineE * side;
                var part = Clipper.Intersect(field, new Paths64 { HalfPlane(e, n, lineE, lineN, nE, nN) }, FillRule.NonZero)
                    .Where(p => Inside(p, e + nE * 0.05, n + nN * 0.05)).ToList();
                if (part.Count == 0) { beyond = null; break; }   // the line's middle is not in the field
                double area = part.Sum(p => Math.Abs(Clipper.Area(p))) / (TurnGround.Scale * TurnGround.Scale);
                if (area >= least) continue;
                (least, beyond, outE, outN) = (area, new Paths64(part), nE, nN);
            }
            if (beyond == null || least < LeastArea) continue;
            var (alongE, alongN) = WayAt(track, e, n);
            double crossing = alongE * outE + alongN * outN;
            if (Math.Abs(crossing) < LeastCrossing) continue;
            if (crossing < 0) (alongE, alongN) = (-alongE, -alongN);
            marks.Add(new Mark(e, n, outE, outN, alongE, alongN, lineE, lineN, beyond));
        }
        if (marks.Count == 0) return null;
        var ground = new MarkedGround(whole, marks);
        ground.Take(0, ground);
        return ground.OuterBoundary is { IsValid: true } ? ground : null;
    }

    /// <summary>The field with the lines <paramref name="out"/> metres further out along the passes.</summary>
    internal Boundary Moved(double @out)
    {
        var moved = new Boundary();
        Take(@out, moved);
        return moved.OuterBoundary is { IsValid: true } ? moved : Whole;
    }

    /// <summary>How far ahead of <paramref name="at"/> on its way (<paramref name="wayE"/>, <paramref name="wayN"/>, a unit
    /// vector) the turns are to start; null when no marked line is at this end of the pass.</summary>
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

    private void Take(double @out, Boundary into)
    {
        var beyond = new Paths64();
        foreach (var m in _marks)
            beyond.AddRange(Clipper.Intersect(m.Beyond, new Paths64 {
                HalfPlane(m.E + m.AlongE * @out, m.N + m.AlongN * @out, m.LineE, m.LineN, m.OutE, m.OutN) }, FillRule.NonZero));
        var left = Clipper.Difference(Field(Whole), beyond, FillRule.NonZero);
        into.OuterBoundary = left.Count > 0 ? TurnGround.ToPolygon(left.OrderByDescending(Clipper.Area).First(), Whole.OuterBoundary!) : null;
        into.InnerBoundaries = Whole.InnerBoundaries;
        into.HeadlandPolygon = Whole.HeadlandPolygon;
        into.IsActive = Whole.IsActive;
    }

    private static Paths64 Field(Boundary whole)
    {
        var field = TurnGround.ToPath(whole.OuterBoundary!);
        if (!Clipper.IsPositive(field)) field.Reverse();
        return new Paths64 { field };
    }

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
