// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The planner's turns keep to the operator's marked line as they keep to the field's boundary: as far inside it as the line's
/// own distance says, or the general one, and over it where that is negative.
/// </summary>
[TestFixture]
public class PlannedTurnAtMarkTests
{
    private const double InFromEnd = 60, General = 2;
    private const Along Way = Along.AgainstTrack;   // to the end at the field's edge: the other is in its middle

    private static PlannedTurnRig Rig(out ITurnPlanner whole, out double at, int fixesToAnswer = 0, double from = 90)
    {
        var rig = new PlannedTurnRig(PlannerCorpus.Cases().Single(c => c.Id == "Olival|AB 159 deg|6m-r6|soft|normal"), fixesToAnswer: fixesToAnswer);
        whole = rig.Planner!;   // of the field without a line: the planner after it knows the pass only up to the line
        var stretch = whole.Stretches(-6).MaxBy(s => s.Length)!;
        at = stretch.Exit(Way) + InFromEnd;
        rig.MarkTurnLimits(Line(whole, at));
        rig.PutOn(-6, from, Way);   // an obstacle's edge is at 101 m
        return rig;
    }

    // Square to the pass, at s metres along it.
    private static TurnLimit Line(ITurnPlanner whole, double s, double? distance = null)
    {
        var p = whole.PointOn(-6, s, Way);
        double e = Math.Cos(p.Heading) * 5, n = -Math.Sin(p.Heading) * 5;
        return new TurnLimit(new Vec2(p.Easting - e, p.Northing - n), new Vec2(p.Easting + e, p.Northing + n), distance);
    }

    // How far inside the line the turn planned stays, metres.
    private static double Inside(PlannedTurnRig rig, ITurnPlanner whole, double s)
    {
        var line = whole.PointOn(-6, s, Way);
        return rig.Last!.YouTurn!.TurnPath!.Min(p => (line.Easting - p.Easting) * Math.Sin(line.Heading) + (line.Northing - p.Northing) * Math.Cos(line.Heading));
    }

    [Test]
    public void The_turn_keeps_to_the_marked_line()
    {
        using var rig = Rig(out var whole, out double at);
        for (int i = 0; i < 20; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn!.TurnPath, Is.Not.Null.And.Count.GreaterThan(2));
        Assert.That(Inside(rig, whole, at), Is.InRange(General - 0.1, General + 1));
        Assert.That(rig.Notices, Is.Empty);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 6000), Is.True, "and it is driven");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True);
        Assert.That(rig.Turns, Has.Count.EqualTo(1));
        Assert.That(rig.AutoSteerOn, Is.True);
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [TestCase(8)]
    [TestCase(0)]
    [TestCase(-3)]
    [TestCase(-12)]
    public void Pushed_in_or_out_at_the_line_it_goes_with_it_and_one_is_there_all_the_time(double distance)
    {
        using var rig = Rig(out var whole, out double at, fixesToAnswer: 3);
        for (int i = 0; i < 60; i++) rig.Fix();
        Assert.That(Inside(rig, whole, at), Is.InRange(General - 0.1, General + 1));

        rig.MarkTurnLimits(Line(whole, at, distance));
        for (int i = 0; i < 60; i++) Assert.That(rig.Fix().YouTurn!.TurnPath, Is.Not.Null.And.Count.GreaterThan(2), "a turn is there");
        Assert.That(Inside(rig, whole, at), Is.InRange(distance - 0.1, distance + 1));
    }

    [Test]
    public void Pushed_out_at_a_line_near_the_edge_it_goes_over_the_fields_boundary()
    {
        using var rig = Rig(out var whole, out double at);
        rig.MarkTurnLimits(Line(whole, at - InFromEnd + 5, -12));
        for (int i = 0; i < 30; i++) rig.Fix();
        var judge = new TurnJudge(rig.Case.Inputs);
        Assert.That(rig.Last!.YouTurn!.TurnPath!.Min(p => judge.FenceDistance(p.Easting, p.Northing)), Is.InRange(-12.0, -3.0));
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 12000), Is.True, "and it is driven");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True);
        Assert.That(rig.AutoSteerOn, Is.True, "with the steering on");
        Assert.That(rig.Turns, Has.Count.EqualTo(1));
    }

    [Test]
    public void An_obstacle_before_the_line_is_gone_round_and_the_turn_is_at_the_line_after_it()
    {
        using var rig = Rig(out var whole, out double at, from: 170);
        for (int i = 0; i < 40; i++) rig.Fix();
        Assert.That(rig.DriveUntil(r => r.Guidance?.HowManyPathsAway != -6 || r.YouTurn is { IsExecuting: false, TurnPath: { Count: > 2 } }
            && Inside(rig, whole, at) is > General - 0.1 and < General + 1, 6000), Is.True);
        Assert.That(rig.Last!.Guidance!.HowManyPathsAway, Is.EqualTo(-6), "the turn is at the line");
    }
}
