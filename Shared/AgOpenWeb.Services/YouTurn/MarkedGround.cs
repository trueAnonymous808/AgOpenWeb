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

    // The search planner makes many turns of one field, and keeps each inside the ground it is given: it gets the ground
    // with each line as far out as the turns at it have been seen to need (Aim).
    private const double Near = 0.25;
    private const int MostAims = 5;
    private double[] _outs = Array.Empty<double>();
    private Boundary? _planned;
    private (object? End, int Mark, int Aims, double Ahead) _aimed;

    /// <summary>The field for the planner's turns, the same object until a line is moved (<see cref="Aim"/>).
    /// <paramref name="first"/>: how far out a line lies before a turn at it is known.</summary>
    internal Boundary ForPlanner(double first)
    {
        if (_planned != null) return _planned;
        if (_outs.Length != _marks.Count) { _outs = new double[_marks.Count]; Array.Fill(_outs, first); }
        var moved = new Boundary();
        Take(i => _outs[i], moved);
        return _planned = moved.OuterBoundary is { IsValid: true } ? moved : Whole;
    }

    /// <summary>What the turns needed at the lines before these: a line moved a little is much the same end.</summary>
    internal void LearnFrom(MarkedGround? before)
    {
        if (before != null && before._outs.Length == _marks.Count) _outs = (double[])before._outs.Clone();
    }

    /// <summary>A turn planned in <see cref="ForPlanner"/>'s field leaves its pass at <paramref name="start"/>: the line there
    /// is moved by what it is off, so that the next one leaves at the line. False when it does already, no line is at that
    /// end, or moving it is no use (the field ends sooner). <paramref name="end"/>: which pass and way.
    /// <paramref name="passEnds"/>: where what is driven of the pass ends; before the line (at an obstacle), the turn is
    /// not the line's.</summary>
    internal bool Aim(object end, Vec3 start, Vec3 passEnds)
    {
        if (_outs.Length != _marks.Count) return false;
        if (At(passEnds, Math.Sin(passEnds.Heading), Math.Cos(passEnds.Heading)) is not { Ahead: <= Near }) return false;
        if (At(start, Math.Sin(start.Heading), Math.Cos(start.Heading)) is not { } at || Math.Abs(at.Ahead) <= Near) return false;
        var was = _aimed;
        if (!Equals(was.End, end) || was.Mark != at.Mark) was = (end, at.Mark, 0, double.MaxValue);
        // Moved out, and the turn did not follow: the field's own end holds it.
        if (was.Aims >= MostAims || (at.Ahead > 0 && was.Ahead - at.Ahead < 0.1)) return false;
        double to = Math.Max(0, _outs[at.Mark] + at.Ahead);
        if (to == _outs[at.Mark]) return false;
        _aimed = (end, at.Mark, was.Aims + 1, at.Ahead > 0 ? at.Ahead : double.MaxValue);
        _outs[at.Mark] = to;
        _planned = null;
        return true;
    }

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
        ground.Take(_ => 0, ground);
        return ground.OuterBoundary is { IsValid: true } ? ground : null;
    }

    /// <summary>The field with the lines <paramref name="out"/> metres further out along the passes.</summary>
    internal Boundary Moved(double @out)
    {
        var moved = new Boundary();
        Take(_ => @out, moved);
        return moved.OuterBoundary is { IsValid: true } ? moved : Whole;
    }

    /// <summary>How far ahead of <paramref name="at"/> on its way (<paramref name="wayE"/>, <paramref name="wayN"/>, a unit
    /// vector) the turns are to start; null when no marked line is at this end of the pass.</summary>
    internal double? Ahead(Vec3 at, double wayE, double wayN) => At(at, wayE, wayN)?.Ahead;

    private (int Mark, double Ahead)? At(Vec3 at, double wayE, double wayN)
    {
        (int Mark, double Ahead)? nearest = null;
        for (int i = 0; i < _marks.Count; i++)
        {
            var m = _marks[i];
            double crossing = wayE * m.OutE + wayN * m.OutN;
            if (crossing < LeastCrossing) continue;
            double s = ((m.E - at.Easting) * m.OutE + (m.N - at.Northing) * m.OutN) / crossing;
            double e = at.Easting + wayE * (s + 0.3), n = at.Northing + wayN * (s + 0.3);
            if (m.Beyond.Any(p => Inside(p, e, n)) && (nearest == null || s < nearest.Value.Ahead)) nearest = (i, s);
        }
        return nearest;
    }

    private void Take(Func<int, double> outs, Boundary into)
    {
        var beyond = new Paths64();
        for (int i = 0; i < _marks.Count; i++)
        {
            var m = _marks[i];
            double @out = outs(i);
            beyond.AddRange(Clipper.Intersect(m.Beyond, new Paths64 {
                HalfPlane(m.E + m.AlongE * @out, m.N + m.AlongN * @out, m.LineE, m.LineN, m.OutE, m.OutN) }, FillRule.NonZero));
        }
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
