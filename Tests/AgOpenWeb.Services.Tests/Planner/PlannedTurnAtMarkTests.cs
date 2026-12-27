// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The operator's marked line is where the planner's turns leave the pass, as the older method's do. The planner kept its turns
/// inside the ground up to the line, so they began a turn's depth before it (23 m with a 6 m implement), and moving the
/// line or the distance did not bring them to it (found 2026-12-27).
/// </summary>
[TestFixture]
public class PlannedTurnAtMarkTests
{
    private const double InFromEnd = 60;
    private const Along Way = Along.AgainstTrack;   // to the end at the field's edge: the other is in its middle

    private static PlannedTurnRig Rig(out double at, int fixesToAnswer = 0, double from = 90)
    {
        var rig = new PlannedTurnRig(PlannerCorpus.Cases().Single(c => c.Id == "Olival|AB 159 deg|6m-r6|soft|normal"), fixesToAnswer: fixesToAnswer);
        var stretch = rig.Planner!.Stretches(-6).MaxBy(s => s.Length)!;
        at = stretch.Exit(Way) + InFromEnd;
        rig.MarkTurnStarts(Line(rig, at));
        rig.PutOn(-6, from, Way);   // an obstacle's edge is at 101 m
        return rig;
    }

    // Square to the pass, at s metres along it.
    private static TurnStart Line(PlannedTurnRig rig, double s)
    {
        var p = rig.Planner!.PointOn(-6, s, Way);
        double e = Math.Cos(p.Heading) * 5, n = -Math.Sin(p.Heading) * 5;
        return new TurnStart(new Vec2(p.Easting - e, p.Northing - n), new Vec2(p.Easting + e, p.Northing + n));
    }

    // How far past the line the turn planned leaves the pass, metres.
    private static double Off(PlannedTurnRig rig, double s)
    {
        var line = rig.Planner!.PointOn(-6, s, Way);
        var start = rig.Last!.YouTurn!.TurnPath![0];
        return (start.Easting - line.Easting) * Math.Sin(line.Heading) + (start.Northing - line.Northing) * Math.Cos(line.Heading);
    }

    [Test]
    public void The_turn_leaves_the_pass_at_the_marked_line()
    {
        using var rig = Rig(out double at);
        for (int i = 0; i < 20; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn!.TurnPath, Is.Not.Null.And.Count.GreaterThan(2));
        Assert.That(Off(rig, at), Is.EqualTo(0).Within(0.6));
        Assert.That(rig.Notices, Is.Empty);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 6000), Is.True, "and it is driven");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True);
        Assert.That(rig.Turns, Has.Count.EqualTo(1));
        Assert.That(rig.AutoSteerOn, Is.True);
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [TestCase(-3)]
    [TestCase(5)]
    public void The_turn_goes_with_the_line_moved_and_one_is_there_all_the_time(double by)
    {
        using var rig = Rig(out double at, fixesToAnswer: 3);
        for (int i = 0; i < 60; i++) rig.Fix();
        Assert.That(Off(rig, at), Is.EqualTo(0).Within(0.6));

        rig.MarkTurnStarts(Line(rig, at - by));
        for (int i = 0; i < 60; i++) Assert.That(rig.Fix().YouTurn!.TurnPath, Is.Not.Null.And.Count.GreaterThan(2), "a turn is there");
        Assert.That(Off(rig, at - by), Is.EqualTo(0).Within(0.6));
    }

    [Test]
    public void An_obstacle_before_the_line_is_gone_round_and_the_turn_is_at_the_line_after_it()
    {
        using var rig = Rig(out double at, from: 170);
        for (int i = 0; i < 40; i++) rig.Fix();
        var planner = rig.Planner;
        for (int i = 0; i < 40; i++) rig.Fix();
        Assert.That(rig.Planner, Is.SameAs(planner), "the way round moves no line");
        Assert.That(rig.DriveUntil(r => r.Guidance?.HowManyPathsAway != -6 || r.YouTurn is { IsExecuting: false, TurnPath: { Count: > 2 } }
            && Math.Abs(Off(rig, at)) < 0.6, 6000), Is.True);
        Assert.That(rig.Last!.Guidance!.HowManyPathsAway, Is.EqualTo(-6), "the turn is at the line");
    }

    [Test]
    public void With_too_little_field_beyond_the_line_the_turn_starts_before_it_and_the_search_rests()
    {
        using var rig = Rig(out double at);
        rig.MarkTurnStarts(Line(rig, at - InFromEnd + 5));
        for (int i = 0; i < 30; i++) rig.Fix();
        var turn = rig.Last!.YouTurn!.TurnPath;
        var planner = rig.Planner;
        Assert.That(turn, Is.Not.Null.And.Count.GreaterThan(2));
        Assert.That(Off(rig, at - InFromEnd + 5), Is.LessThan(-1));
        for (int i = 0; i < 30; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn!.TurnPath, Is.SameAs(turn));
        Assert.That(rig.Planner, Is.SameAs(planner), "not planned over and over");
    }
}
