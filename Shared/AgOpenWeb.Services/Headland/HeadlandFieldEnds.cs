// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Headland;

namespace AgOpenWeb.Services.Headland;

/// <summary>
/// The strip at the field ends where the U-turns are made (AgOpenGPS's U-turn strip): a headland only along the boundary that
/// runs across the lines. The passes along the sides are worked as usual, and the strip is worked round afterwards.
/// </summary>
public static class HeadlandFieldEnds
{
    /// <summary>A boundary edge at least this steep to the lines is a field end (degrees).</summary>
    public const double EndEdgeMinDeg = 45;
    /// <summary>A stretch shorter than this is a kink in the boundary: it goes with what is on both sides of it (m).</summary>
    public const double KinkM = 5;

    /// <summary>One segment for each field end, <paramref name="offset"/> m deep, for lines with this heading (radians); no
    /// end found (or nothing but ends): none.</summary>
    public static List<HeadlandSegment> Segments(BoundaryPolygon boundary, double lineHeading, double offset, int numberFrom)
    {
        var ring = boundary.Points;
        var closed = ring.Select(p => new Vec3(p.Easting, p.Northing, p.Heading)).ToList();
        if (closed.Count > 0) closed.Add(closed[0]);
        var result = new List<HeadlandSegment>();
        foreach (var (start, count) in Runs(ring, lineHeading))
        {
            var points = new List<Vec3>(count + 1);
            for (int i = 0; i <= count; i++)
            {
                var p = ring[(start + i) % ring.Count];
                points.Add(new Vec3(p.Easting, p.Northing, p.Heading));
            }
            // the cut line reaches the sides beside it (up to 45 degrees off square), not the other ends of the field
            double reach = offset * 1.5 + 5;
            var segment = new HeadlandSegment
            {
                Name = $"End {numberFrom + result.Count}",
                Type = points.Count == 2 ? HeadlandSegmentType.Line : HeadlandSegmentType.Curve,
                Offset = offset,
                BoundaryStartIndex = start,
                BoundaryEndIndex = (start + count) % ring.Count,
                BoundaryIndex = 0,
                BoundaryPoints = points,
                StartExtension = reach,
                EndExtension = reach,
            };
            HeadlandSegmentBuilder.ComputeSegmentOffset(segment, boundary);
            var line = HeadlandGeometry.BuildOffsetLineWithExtensions(segment);
            if (line.Count < 2) continue;   // deeper than this end can be
            segment.StartToBoundary = HeadlandGeometry.FindLineHeadlandIntersection(line[1], line[0], closed, out _) < 0;
            segment.EndToBoundary = HeadlandGeometry.FindLineHeadlandIntersection(line[^2], line[^1], closed, out _) < 0;
            result.Add(segment);
        }
        return result;
    }

    // the field ends as stretches of the ring: the first point's index and how many edges
    private static List<(int Start, int Count)> Runs(IReadOnlyList<BoundaryPoint> ring, double lineHeading)
    {
        int n = ring.Count;
        var runs = new List<(int, int)>();
        if (n < 3) return runs;
        var end = new bool[n];
        var length = new double[n];
        double steep = Math.Sin(EndEdgeMinDeg * Math.PI / 180);
        for (int i = 0; i < n; i++)
        {
            var a = ring[i];
            var b = ring[(i + 1) % n];
            double de = b.Easting - a.Easting, dn = b.Northing - a.Northing;
            length[i] = Math.Sqrt(de * de + dn * dn);
            // (how much of the edge runs across the lines)
            end[i] = length[i] > 1e-6 && Math.Abs(de * Math.Cos(lineHeading) - dn * Math.Sin(lineHeading)) >= steep * length[i];
        }

        // the shortest kink goes with its neighbours, until none is left
        while (true)
        {
            var stretches = Stretches(end);
            if (stretches.Count < 2) return runs;   // nothing but ends, or none
            var shortest = stretches.Select(s => (s, m: Enumerable.Range(s.Start, s.Count).Sum(k => length[k % n]))).MinBy(x => x.m);
            if (shortest.m >= KinkM)
            {
                foreach (var s in stretches) if (end[s.Start]) runs.Add(s);
                return runs;
            }
            for (int k = 0; k < shortest.s.Count; k++) end[(shortest.s.Start + k) % n] ^= true;
        }
    }

    // the ring cut where an end begins or stops
    private static List<(int Start, int Count)> Stretches(bool[] end)
    {
        int n = end.Length;
        var starts = Enumerable.Range(0, n).Where(i => end[i] != end[(i + n - 1) % n]).ToList();
        if (starts.Count == 0) return new List<(int, int)> { (0, n) };
        return starts.Select((s, k) => (s, (starts[(k + 1) % starts.Count] - s + n - 1) % n + 1)).ToList();
    }
}
