// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.ViewModels;

/// <summary>One line as the Draw AB window leaves it. <paramref name="Was"/> is the name of a line
/// the field had and <paramref name="At"/> its place in the list; null for a new one, which <paramref name="Kind"/> tells how to make: "ab" and
/// "curve" from the taps in <paramref name="Points"/> (aE,aN,bE,bN and for a curve a point of the
/// way round picked), "ring" from the whole of boundary <paramref name="Ring"/> (0 the outer one).</summary>
public sealed record TrackEditLine(string? Was, int At, string Name, bool Visible, bool Active, bool Deleted, int LongerA, int LongerB,
    string? Kind, int Ring, double[] Points);

/// <summary>What the Draw AB window sends when it closes with OK: nothing before that changes the field.</summary>
public sealed record TrackEdit(IReadOnlyList<TrackEditLine> Lines)
{
    /// <summary>The page's JSON, or null when any of it is not as it should be.</summary>
    public static TrackEdit? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var lines = new List<TrackEditLine>();
            foreach (var x in root.GetProperty("lines").EnumerateArray())
            {
                string? Text(string key) => x.TryGetProperty(key, out var v) ? v.GetString() : null;
                int Number(string key) => x.TryGetProperty(key, out var v) ? v.GetInt32() : 0;
                bool Yes(string key) => x.TryGetProperty(key, out var v) && v.GetBoolean();
                var pts = x.TryGetProperty("p", out var p) ? p.EnumerateArray().Select(v => v.GetDouble()).ToArray() : Array.Empty<double>();
                string name = (Text("name") ?? "").Trim();
                if (name.Length > 100) name = name[..100];
                var line = new TrackEditLine(Text("was"), Number("at"), name, Yes("vis"), Yes("active"), Yes("del"),
                    Math.Clamp(Number("a"), 0, 50), Math.Clamp(Number("b"), 0, 50), Text("kind"), Number("ring"), pts);
                if (!pts.All(double.IsFinite)) return null;
                bool whole = line.Was != null || line.Kind switch
                {
                    "ab" => pts.Length >= 4,
                    "curve" => pts.Length is 4 or 6,
                    "ring" => true,
                    _ => false,
                };
                if (!whole) return null;
                lines.Add(line);
            }
            return new TrackEdit(lines);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }
}

/// <summary>Carries out what the Draw AB window sends (<see cref="TrackEdit"/>) on the field's
/// lines, and makes the lines along the boundary. It has no state; called on the UI thread, which
/// owns the lines.</summary>
public static class TrackEditor
{
    /// <summary>How much a press of "longer" adds to a curve's end (AgOpenGPS FormABDraw btnALength).</summary>
    private const double LongerStepMeters = 49;

    /// <summary>The Draw AB window closed with OK (AgOpenGPS FormABDraw): lines deleted, renamed,
    /// shown or hidden, made longer, new ones made, and the chosen one active. AutoSteer and the
    /// U-turn go off when another line than the one followed is chosen, as there.</summary>
    public static void Apply(MainViewModel vm, TrackEdit edit)
    {
        if (!vm.IsFieldOpen) { vm.ReportFailure("Open a field first"); return; }
        // By name, since the list can have changed while the window was open; its place tells two of one name apart.
        var found = new Dictionary<TrackEditLine, Track>(ReferenceEqualityComparer.Instance);
        foreach (var line in edit.Lines)
        {
            if (line.Was == null) continue;
            var was = line.At >= 0 && line.At < vm.SavedTracks.Count && vm.SavedTracks[line.At].Name == line.Was
                ? vm.SavedTracks[line.At] : vm.SavedTracks.FirstOrDefault(t => t.Name == line.Was);
            if (was != null && !found.ContainsValue(was)) found[line] = was;
        }
        foreach (var line in found.Keys.Where(l => l.Deleted).ToList())
        {
            vm.DeleteTrack(found[line]);
            found.Remove(line);
        }

        // A name another line is about to give up is free once that one has its new name.
        var renames = found.Where(f => f.Key.Name.Length > 0 && f.Key.Name != f.Value.Name).ToList();
        while (renames.FindIndex(r => vm.SavedTracks.All(t => t.Name != r.Key.Name)) is >= 0 and var free)
        {
            vm.RenameTrackAt(vm.SavedTracks.IndexOf(renames[free].Value), renames[free].Key.Name);
            renames.RemoveAt(free);
        }

        foreach (var line in edit.Lines)
        {
            if (line.Was != null || MakeLine(vm, line) is not { } made) continue;
            if (line.Name.Length > 0) made.Name = line.Name;
            vm.AddSavedTrack(made);
            found[line] = made;
        }

        foreach (var (line, track) in found)
        {
            if (track.IsClosed || !track.IsCurve) continue;
            var pts = track.Points;
            if (line.LongerA > 0) pts = Models.Guidance.CurveProcessing.MoveTrackEnd(pts, true, line.LongerA * LongerStepMeters) ?? pts;
            if (line.LongerB > 0) pts = Models.Guidance.CurveProcessing.MoveTrackEnd(pts, false, line.LongerB * LongerStepMeters) ?? pts;
            if (ReferenceEquals(pts, track.Points)) continue;
            track.Points = pts;
            if (track == vm.SelectedTrack) vm.OnSelectedTrackGeometryChanged();
        }

        // The chosen line, or the next one that is shown.
        var order = edit.Lines.Where(found.ContainsKey).ToList();
        int at = Math.Max(0, order.FindIndex(l => l.Active));
        var chosen = Enumerable.Range(0, order.Count).Select(i => order[(at + i) % order.Count])
            .Where(l => l.Visible).Select(l => found[l]).FirstOrDefault();
        if (vm.SelectedTrack != null && chosen != vm.SelectedTrack)
            vm.StopGuidanceOnActiveTrack("another track", "Guidance stopped: another line was chosen");

        foreach (var (line, track) in found) track.IsVisible = line.Visible;
        vm.OnTrackVisibilityChanged(); // saves, too: before selecting, so the last line keeps its own pass and nudge
        if (chosen != null && chosen != vm.SelectedTrack)
        {
            vm.IsAutoTrackEnabled = false;
            vm.SelectedTrack = chosen;
        }
        vm.StatusMessage = chosen == null ? "No line is shown" : $"Active track: {chosen.Name}";
    }

    private static Track? MakeLine(MainViewModel vm, TrackEditLine line)
    {
        var p = line.Points;
        if (line.Kind == "ab")
        {
            var (dE, dN) = (p[2] - p[0], p[3] - p[1]);
            if (dE * dE + dN * dN < 1.0) { vm.ReportFailure("A and B must be at least 1 m apart"); return null; }
            double heading = Math.Atan2(dE, dN);
            var (a, b) = vm.ExtendABLinePastBoundary(new Vec3(p[0], p[1], heading), new Vec3(p[2], p[3], heading));
            return Track.FromABLine("AB", a, b);
        }

        var field = vm.State.Field.CurrentBoundary;
        var ring = line.Ring == 0 ? field?.OuterBoundary
            : line.Ring > 0 && line.Ring <= (field?.InnerBoundaries.Count ?? 0) ? field!.InnerBoundaries[line.Ring - 1] : null;
        if (ring?.Points is not { Count: >= 3 } points) { vm.ReportFailure("Load a field with a boundary first"); return null; }
        if (line.Kind == "curve")
            return EdgeCurve(vm, ring, p[0], p[1], p[2], p[3], p.Length == 6 ? new Vec2(p[4], p[5]) : null);
        return new Track
        {
            Name = "Boundary Curve",
            Points = Models.Guidance.CurveProcessing.DensifyLoop(points.Select(q => new Vec3(q.Easting, q.Northing, 0)).ToList()),
            Type = TrackType.Curve,
            IsVisible = true,
            IsClosed = true,
        };
    }

    /// <summary>The curve along <paramref name="boundary"/> from A to B, or null (and the reason
    /// told) when they are one spot.</summary>
    internal static Track? EdgeCurve(MainViewModel vm, Models.BoundaryPolygon boundary, double aE, double aN, double bE, double bN, Vec2? via)
    {
        // The fence itself between A and B, as AgOpenGPS's FormABDraw: passes lie half a width
        // either side of it (PassGeometry), so the first one inside has the tool's edge on the
        // fence, and the pass shown follows the tractor. A corner too tight for the rig is rounded
        // on each pass (the U-turn radius, OffsetPassCache), not on this line (#450).
        var ring = new List<Vec2>(boundary.Points.Count);
        foreach (var p in boundary.Points) ring.Add(new Vec2(p.Easting, p.Northing));
        if (ring.Count > 3 && ring[0].Easting == ring[^1].Easting && ring[0].Northing == ring[^1].Northing)
            ring = ring.GetRange(0, ring.Count - 1); // a closing duplicate would be a zero-length side
        int n = ring.Count;

        // Where a tap lands on the ring: the side (vertex i → i+1) and the point on it. A tap
        // anywhere along a side counts, not just at a corner, so a boundary with few vertices
        // (a rectangle) can still give a segment of one side.
        (int side, double t, Vec2 pt) Project(double e, double north)
        {
            (int, double, Vec2) best = (0, 0, ring[0]); double bd = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                var a = ring[i]; var b = ring[(i + 1) % n];
                double dx = b.Easting - a.Easting, dy = b.Northing - a.Northing, l2 = dx * dx + dy * dy;
                double t = l2 > 0 ? Math.Clamp(((e - a.Easting) * dx + (north - a.Northing) * dy) / l2, 0, 1) : 0;
                var q = new Vec2(a.Easting + t * dx, a.Northing + t * dy);
                double d = (q.Easting - e) * (q.Easting - e) + (q.Northing - north) * (q.Northing - north);
                if (d < bd) { bd = d; best = (i, t, q); }
            }
            return best;
        }

        var pa = Project(aE, aN);
        var pb = Project(bE, bN);
        if (GeometryMath.Distance(pa.pt, pb.pt) < 1.0) { vm.ReportFailure("Pick two different points on the boundary"); return null; }

        // A → B around the ring either way, keeping the shorter (mirrors FormABDraw's wrap check).
        List<Vec2> Walk(int dir)
        {
            var path = new List<Vec2> { pa.pt };
            bool sameSide = pa.side == pb.side && (dir > 0 ? pa.t <= pb.t : pb.t <= pa.t);
            if (!sameSide)
            {
                int k = dir > 0 ? (pa.side + 1) % n : pa.side;
                int last = dir > 0 ? pb.side : (pb.side + 1) % n;
                while (true)
                {
                    path.Add(ring[k]);
                    if (k == last) break;
                    k = (k + dir + n) % n;
                }
            }
            path.Add(pb.pt);
            return path;
        }
        double Length(List<Vec2> path)
        {
            double len = 0;
            for (int i = 1; i < path.Count; i++) len += GeometryMath.Distance(path[i - 1], path[i]);
            return len;
        }
        double Reach(List<Vec2> path, Vec2 p)
        {
            double best = double.MaxValue;
            for (int i = 1; i < path.Count; i++)
                best = Math.Min(best, GeometryMath.PointToSegmentDistance(p, path[i - 1], path[i]));
            return best;
        }
        var fwd = Walk(1); var back = Walk(-1);
        var arc = via is { } v
            ? (Reach(fwd, v) <= Reach(back, v) ? fwd : back)
            : (Length(fwd) <= Length(back) ? fwd : back);
        var seg = new List<Vec3>(arc.Count + 1);
        foreach (var p in arc)
        {
            // A tap on a boundary vertex projects onto it, repeating that vertex: a zero-length
            // end segment has no heading (atan2(0,0) = north), so the end ran on due north.
            if (seg.Count > 0 && Math.Abs(seg[^1].Easting - p.Easting) < 0.01 && Math.Abs(seg[^1].Northing - p.Northing) < 0.01)
                continue;
            seg.Add(new Vec3(p.Easting, p.Northing, 0));
        }
        if (seg.Count == 2) // both taps on one side: a straight run, still a curve track
            seg.Insert(1, new Vec3((seg[0].Easting + seg[1].Easting) / 2, (seg[0].Northing + seg[1].Northing) / 2, 0));

        // A point every metre or so, as the fence line has in AgOpenGPS, with a heading per point
        // (guidance's forward test keys off it): the inner passes are offset point by point, and
        // along a bare side they cut across the corner (#450).
        var headed = Models.Guidance.CurveProcessing.Densify(seg, Models.Guidance.CurveProcessing.FenceSpacing(boundary.AreaSquareMeters));
        // Extend both ends past the field boundary along their tangents — exactly like the
        // hand-drawn curve tool (ExtendCurvePastBoundary) and an AB line. Without this the curve
        // stops inside the field and the U-turn generator has no boundary crossing to anchor the
        // turn at each pass end; with it, the ends run past the fence and turns fire normally.
        // An end facing the other one (the curve the long way round) stays where it was tapped:
        // the line ends there, and AutoSteer stops at it (#694).
        var curvePoints = vm.ExtendCurvePastBoundary(headed, keepEndsApart: true);
        return new Track
        {
            Name = "Boundary Curve",
            Points = curvePoints,
            Type = TrackType.Curve,
            IsVisible = true,
            IsClosed = false,
        };
    }
}
