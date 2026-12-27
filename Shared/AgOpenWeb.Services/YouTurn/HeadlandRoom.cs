// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// Whether the headland is wide enough for the turns made in it. A turn needs its own depth: a radius when the
/// next pass is a turning circle over, and up to nearly three when it is close beside, where the tractor swings out and
/// comes round in a loop. In a headland narrower than that every turn begins in the work, and a wedge at the end of
/// every pass is left (field job scenarios: a 16 m headland, an 8 m radius on 5 m and 8 m passes, each turn leaving its
/// pass 8 to 12 m before the headland line, 0.5 to 2 % of the field).
/// <para><b>Thread.</b> Static and stateless.</para>
/// </summary>
internal static class HeadlandRoom
{
    /// <summary>The most passes the operator's skip button leaves out.</summary>
    public const int MostSkipped = 9;

    private const double LookStep = 0.5;

    /// <summary>
    /// How far before the end of the work a turn leaves its pass, metres, for want of room in the headland. 0 when it
    /// leaves at the end or beyond, where there is no headland line, and at an end which is an obstacle's: there it is not
    /// the headland that is narrow.
    /// </summary>
    public static double GivenUp(ITurnPlanner planner, StretchId from, Along way, double leavesAt)
    {
        if (planner.Inputs.Field.WorkArea is not { Count: >= 3 } area) return 0;
        var all = planner.Stretches(from.Pass);
        if (from.Index < 0 || from.Index >= all.Count) return 0;
        var s = all[from.Index];
        if ((way == Along.WithTrack ? s.High : s.Low).Cause == EndCause.Obstacle) return 0;
        var work = planner.WorkedPart(s);
        double dir = way == Along.WithTrack ? 1 : -1, end = way == Along.WithTrack ? work.To : work.From;
        if (!Inside(end)) return 0;   // none of it is ground to work
        // The worked part is known to its own spacing only: on from there to the headland line itself.
        for (double on = LookStep; on <= TurnPlanner.WorkedPartSpacing && Inside(end + dir * LookStep); on += LookStep) end += dir * LookStep;
        return Math.Max(0, (end - leavesAt) * dir);

        // The tool's line: the pass's own, which a tool to one side is beside the tractor's.
        bool Inside(double at)
        {
            double shift = planner.Inputs.PassOffset(from.Pass) - planner.Inputs.SteerOffset(from.Pass, way);
            var p = planner.PointOn(from.Pass, at, way);
            return GeometryMath.IsPointInPolygon(area,
                new Vec2(p.Easting + dir * Math.Cos(p.Heading) * shift, p.Northing - dir * Math.Sin(p.Heading) * shift));
        }
    }

    /// <summary>How deep the plain turn onto a pass <paramref name="apart"/> metres over reaches past where it leaves its pass:
    /// round, a radius; onto a pass nearer than a turning circle, a swing out to the far side and one bend all the way
    /// round, as the planner makes it (23 m deep onto a pass 5 m over with an 8 m radius).</summary>
    public static double Depth(double radius, double apart)
    {
        apart = Math.Abs(apart);
        if (apart >= 2 * radius) return radius;
        return radius + Math.Sqrt(4 * radius * radius - apart * apart);
    }

    /// <summary>
    /// The rows to skip (the number on the skip button) with which a turn that gives up <paramref name="givenUp"/> metres
    /// of its pass would have the room; null when no number of them does. The narrowest turn of the order is what
    /// counts: the alternate goes out by the rows skipped plus one and back by one less.
    /// </summary>
    /// <param name="over">How many passes over the turn goes now.</param>
    public static int? RowsToSkip(TurnMode mode, double radius, double spacing, int over, double givenUp)
    {
        double now = Depth(radius, Math.Abs(over) * spacing);
        // Off, the first tap of the skip button is the alternate.
        bool alternate = mode.Order == TurnOrder.Alternate || (mode.Order == TurnOrder.Normal && mode.SkipRows == 0);
        for (int rows = mode.SkipRows + 1; rows <= MostSkipped; rows++)
            if (givenUp - (now - Depth(radius, (alternate ? rows : rows + 1) * spacing)) <= Allowed) return rows;
        return null;
    }

    /// <summary>A turn that gives up no more of its pass than this has the room, metres: the tool is still working where the
    /// tractor begins to turn.</summary>
    public const double Allowed = 2.0;
}
