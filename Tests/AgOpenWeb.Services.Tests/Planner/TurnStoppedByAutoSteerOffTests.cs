// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// AutoSteer off half way round a turn and on again (a touch on the wheel, a bump of the button): the turn is taken up
/// where the tractor is, and lands on its pass. Dropped, the line was the pass the tractor happened to be nearest:
/// back onto the one it had left and out of the field, or onto the one two over (AgOpenWeb issue 1077).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class TurnStoppedByAutoSteerOffTests
{
    private static CorpusCase Case(string id) => PlannerCorpus.Cases().Single(c => c.Id == id);

    /// <summary>On pass -6 of Olival, driven until the turn at its end is being driven, and <paramref name="into"/> fixes more.</summary>
    private static (PlannedTurnRig Rig, int Target) InTheTurn(int into, bool stanley = false, string rows = "6m-r6")
    {
        var rig = new PlannedTurnRig(Case($"Olival|AB 159 deg|{rows}|soft|normal"), stanley: stanley);
        var start = rig.Planner!.Stretches(-6)[^1];
        rig.PutOn(-6, start.Entry(Along.WithTrack) + 5, Along.WithTrack);
        Assert.That(rig.DriveUntil(r => r.YouTurn?.IsExecuting == true, 40000), Is.True, "the turn at the end of the pass is driven");
        for (int i = 0; i < into; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn!.IsExecuting, Is.True, "still in the turn");
        return (rig, rig.Last.YouTurn.ReturnPassTargetPath!.Value);
    }

    private static void ByHand(PlannedTurnRig rig, int fixes)
    {
        rig.Pipeline.SetAutoSteerEngaged(false);
        for (int i = 0; i < fixes; i++)
            Assert.That(rig.Fix().YouTurn?.IsExecuting ?? false, Is.False, "AutoSteer off stops the turn");
    }

    private static void LandsOn(PlannedTurnRig rig, int target)
    {
        double worst = 0;
        Assert.That(rig.DriveUntil(r => { worst = Math.Max(worst, -rig.FenceDistance); return rig.Turns.Count > 0; }, 4000), Is.True, "the turn is driven to its end");
        Assert.That(rig.Turns[0].To, Is.EqualTo(target), "it lands on the pass it was made for");
        for (int i = 0; i < 150; i++) rig.Fix();
        Assert.That(rig.Last!.Guidance!.HowManyPathsAway, Is.EqualTo(target), "and the line is that pass");
        Assert.That(Math.Abs(rig.Last.Guidance.CrossTrackError), Is.LessThan(0.3));
        Assert.That(worst, Is.LessThan(0.5), "no way round outside the field");
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [Test]
    public void Engaged_again_on_the_turn_it_lands_on_its_pass([Values(10, 40, 80)] int into, [Values] bool stanley)
    {
        var (rig, target) = InTheTurn(into, stanley);
        using var _rig = rig;

        ByHand(rig, 30); // three seconds, the wheel where it was
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.True, "kept while the tractor is on it");
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Not.Null, "and stays on the map");

        rig.Pipeline.SetAutoSteerEngaged(true);
        LandsOn(rig, target);
    }

    /// <summary>The follower looked for the tractor where AutoSteer went off, not where it had been driven to by hand since:
    /// it was "too far beside the U-turn" a hand's width from it.</summary>
    [Test]
    public void Driven_on_along_it_by_hand_it_is_taken_up_where_the_tractor_is([Values] bool stanley, [Values("6m-r6", "3m-r6")] string rows)
    {
        var (rig, target) = InTheTurn(30, stanley, rows);
        using var _rig = rig;

        rig.Pipeline.SetAutoSteerEngaged(false);
        for (int i = 0; i < 100; i++)
        {
            rig.Fix();
            rig.OntoTurn(); // by hand, the path kept to
        }
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.True);
        rig.Pipeline.SetAutoSteerEngaged(true);
        rig.Fix();
        Assert.That(rig.AutoSteerOn, Is.True, rig.Last!.DisengageReason);
        LandsOn(rig, target);
    }

    /// <summary>Given up at 4 or 6 m from its path, it was let go again at once, and the operator told to drive slower.</summary>
    [Test]
    public void Taken_up_from_beside_it_the_tractor_comes_round_onto_it([Values(-5, 5)] double metresRight, [Values] bool stanley)
    {
        var (rig, target) = InTheTurn(15, stanley);
        using var _rig = rig;

        ByHand(rig, 5);
        rig.Displace(metresRight);
        rig.Fix();
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.True);
        rig.Pipeline.SetAutoSteerEngaged(true);
        LandsOn(rig, target);
        Assert.That(rig.AutoSteerOn, Is.True);
    }

    [Test]
    public void Stopped_twice_it_is_taken_up_twice()
    {
        var (rig, target) = InTheTurn(10);
        using var _rig = rig;

        ByHand(rig, 15);
        rig.Pipeline.SetAutoSteerEngaged(true);
        for (int i = 0; i < 20; i++) rig.Fix();
        Assert.That(rig.Last!.YouTurn?.IsExecuting, Is.True, "taken up");
        ByHand(rig, 15);
        rig.Pipeline.SetAutoSteerEngaged(true);
        LandsOn(rig, target);
    }

    /// <summary>Many drive with the automatic turns off and turn with the buttons: their turn is taken up too.</summary>
    [Test]
    public void With_the_automatic_turns_off_it_is_taken_up_too()
    {
        var (rig, target) = InTheTurn(20);
        using var _rig = rig;
        rig.Pipeline.SetYouTurnEnabled(false);
        for (int i = 0; i < 20; i++) rig.Fix();

        ByHand(rig, 20);
        rig.Pipeline.SetAutoSteerEngaged(true);
        LandsOn(rig, target);
    }

    [Test]
    public void Driven_away_by_hand_the_turn_is_dropped()
    {
        var (rig, _) = InTheTurn(20);
        using var _rig = rig;

        ByHand(rig, 5);
        rig.Displace(metresRight: 8); // the operator goes their own way: off the turn by more than its radius
        rig.Fix();
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.False);
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Null, "gone from the map");
        rig.Pipeline.SetAutoSteerEngaged(true);
        Assert.That(rig.Fix().YouTurn?.IsExecuting ?? false, Is.False);
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    /// <summary>Near the turn and along it, but with slow wheels turned away: it ran 6 m beside it, and AutoSteer went off again.</summary>
    [Test]
    public void Where_the_tractor_cannot_come_back_onto_it_the_turn_is_dropped([Values] bool slow)
    {
        var (rig, _) = InTheTurn(15);
        using var _rig = rig;

        ByHand(rig, 5);
        var turn = rig.Last!.YouTurn!;
        double away = turn.IsTurnLeft ? 1 : -1;
        rig.Displace(metresRight: 1.5 * away, turned: 0.4 * away);
        rig.Fix();
        var drive = rig.Pipeline.PlannerDrive!;
        Assert.That(drive.TurnKept, Is.True, "by hand it is kept: the wheels may yet come round");
        drive.Wheels = () => slow ? new WheelsNow(25 * away, 8, 0.5) : new WheelsNow(0, 40, 0.1);
        rig.Pipeline.SetAutoSteerEngaged(true);
        Assert.That(rig.Fix().YouTurn?.IsExecuting ?? false, Is.EqualTo(!slow));
        Assert.That(drive.TurnKept, Is.EqualTo(false));
        Assert.That(rig.AutoSteerOn, Is.True);
        Assert.That(rig.CycleErrors, Is.Empty);
    }

    [Test]
    public void Turned_back_by_hand_the_turn_is_dropped()
    {
        var (rig, _) = InTheTurn(20);
        using var _rig = rig;

        ByHand(rig, 5);
        rig.Displace(0, turned: Math.PI * 0.75);
        rig.Fix();
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.False);
    }

    [Test]
    public void Another_track_forgets_it()
    {
        var (rig, _) = InTheTurn(20);
        using var _rig = rig;

        ByHand(rig, 5);
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.True);
        rig.Pipeline.SetActiveTrack(null, 0, 0);
        rig.Fix();
        Assert.That(rig.Pipeline.PlannerDrive!.TurnKept, Is.False);
        Assert.That(rig.Last!.YouTurn?.TurnPath, Is.Null);
    }
}
