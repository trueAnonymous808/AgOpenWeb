// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// The operator moves the turn in or out with the two buttons beside the U-turn indicator while driving a pass. The turn
/// ahead is planned long before its place, and it kept the place it was planned for: the metres on the screen changed and
/// the turn on the map did not (reported from the tractor, 2026-12-27). It is planned again for the new distance, and the one
/// there was stays until the new one is found.
/// </summary>
[TestFixture]
public class TurnMovedTests
{
    private static PlannedTurnRig Rig(out ConfigurationStore cfg, int fixesToAnswer = 0)
    {
        ConfigurationStore? store = null;
        var rig = new PlannedTurnRig(PlannerCorpus.Cases().Single(c => c.Id == "Olival|AB 159 deg|6m-r6|soft|normal"),
            configure: c => store = c, fixesToAnswer: fixesToAnswer);
        cfg = store!;
        var start = rig.Planner!.Stretches(-6).MaxBy(s => s.Length)!;
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 20, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.TurnPath is { Count: > 2 }, 4000), Is.True, "a turn is planned");
        Assume.That(rig.Last!.YouTurn!.IsExecuting, Is.False);
        return rig;
    }

    private static double Nearest(PlannedTurnRig rig)
    {
        var judge = new TurnJudge(rig.Case.Inputs);
        return rig.Last!.YouTurn!.TurnPath!.Min(p => judge.FenceDistance(p.Easting, p.Northing));
    }

    [Test]
    public void The_turn_ahead_moves_with_the_distance_set_while_driving()
    {
        using var rig = Rig(out var cfg);
        double was = cfg.Guidance.UTurnDistanceFromBoundary, nearest = Nearest(rig);

        cfg.Guidance.UTurnDistanceFromBoundary = was + 4;
        for (int i = 0; i < 5; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn!.TurnPath, Is.Not.Null.And.Count.GreaterThan(2));
        Assert.That(Nearest(rig), Is.GreaterThan(was + 4 - 0.1), "the turn keeps the new distance");

        cfg.Guidance.UTurnDistanceFromBoundary = was;
        for (int i = 0; i < 5; i++) rig.Fix();
        Assert.That(Nearest(rig), Is.EqualTo(nearest).Within(0.2), "moved back, it is where it was");

        cfg.Guidance.UTurnDistanceFromBoundary = -4;
        for (int i = 0; i < 5; i++) rig.Fix();
        Assert.That(Nearest(rig), Is.LessThan(nearest - 1), "and further out");
        Assert.That(rig.Notices, Is.Empty);
    }

    [Test]
    public void The_turn_there_was_stays_until_the_new_one_is_found()
    {
        using var rig = Rig(out var cfg, fixesToAnswer: 8);
        var before = rig.Last!.YouTurn!.TurnPath;

        cfg.Guidance.UTurnDistanceFromBoundary += 4;
        int with = 0;
        for (int i = 0; i < 100 && ReferenceEquals(rig.Fix().YouTurn!.TurnPath, before); i++) with++;

        Assert.That(with, Is.InRange(4, 99), "driven on with the turn there was");
        Assert.That(rig.Last!.YouTurn!.TurnPath, Is.Not.Null.And.Count.GreaterThan(2), "and the new one after it, none between");
    }

    /// <summary>Moved in just before the turn begins, with no room left for one further in: the turn there was is driven, for
    /// with none the tractor would go on over the boundary.</summary>
    [Test]
    public void Moved_too_late_the_turn_there_was_is_driven()
    {
        using var rig = Rig(out var cfg);
        Assert.That(rig.DriveUntil(r => r.YouTurn!.DistanceToTrigger is > 0 and < 5, 20000), Is.True);

        cfg.Guidance.UTurnDistanceFromBoundary += 25;
        int told = 0;
        Assert.That(rig.DriveUntil(r =>
        {
            if (r.YouTurn?.IsExecuting == true) return true;
            told = rig.Notices.Count;
            return false;
        }, 100), Is.True, "a turn is driven");
        Assert.That(told, Is.Zero, "nothing to take over before it");
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting != true, 4000), Is.True);
        Assert.That(rig.Turns, Has.Count.EqualTo(1));
        Assert.That(rig.AutoSteerOn, Is.True);
    }

    /// <summary>Moved in so far that no turn fits, with the pass still long: that is said, and no turn is shown where none will be.</summary>
    [Test]
    public void Moved_in_so_far_that_none_fits_is_told()
    {
        using var rig = Rig(out var cfg);
        cfg.Guidance.UTurnDistanceFromBoundary = 100;
        for (int i = 0; i < 20; i++) rig.Fix();
        Assert.That(rig.Notices, Is.Not.Empty);
        Assert.That(rig.Last!.YouTurn!.TurnPath, Is.Null.Or.Empty);
    }
}
