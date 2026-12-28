// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A headland narrower than the turns made in it: every turn begins in the work and leaves a wedge at the end of its
/// pass (field job scenarios J2, J18, T1, T2 and C11: a 16 m headland, an 8 m radius on 5 m and 8 m passes, 0.5 to 2 %
/// of the field). The operator is told before the first of them, with how many rows to skip for the turn to have the
/// room, and only once.
/// </summary>
[TestFixture]
public class NarrowHeadlandToldTests
{
    // 200 m by 300 m, the AB line north at 50 m east. The rig's headland is 16 m.
    private static readonly IReadOnlyList<Vec2> Fence = new List<Vec2> { new(0, 0), new(200, 0), new(200, 300), new(0, 300) };
    private static readonly IReadOnlyList<Vec3> Ab = new List<Vec3> { new(50, 50, 0), new(50, 150, 0) };
    private const double Headland = 16;

    private static CorpusCase Case(double width, double radius, TurnMode mode) =>
        new(new CorpusField("narrow headland", Fence, Array.Empty<IReadOnlyList<Vec2>>(), new[] { ("AB", Ab) }), 0,
            new CorpusRig($"{width}m-r{radius}", new ToolGeometry(ToolMount.RearFixed, width, 0, -1, 0, 0, 0), radius, 2), true, mode, "narrow");

    private static List<string> Narrow(PlannedTurnRig rig) => rig.Notices.Select(n => n.Text).Where(t => t.StartsWith("Headland too narrow")).ToList();

    /// <summary>Drives on from pass 1 until so many turns are made.</summary>
    private static PlannedTurnRig Drive(CorpusCase c, int turns)
    {
        var rig = new PlannedTurnRig(c, paint: true);
        rig.PutOn(1, 200, Along.AgainstTrack, arrowLeft: true);
        for (int i = 0; i < 9000 && rig.Turns.Count < turns && rig.AutoSteerOn; i++) rig.Fix();
        Assert.That(rig.CycleErrors, Is.Empty);
        Assert.That(rig.Turns, Has.Count.EqualTo(turns), string.Join(" | ", rig.Notices.Select(n => n.Text)));
        return rig;
    }

    [Test]
    public void A_headland_too_narrow_for_the_turns_is_told_before_the_first_of_them_and_only_once()
    {
        using var rig = new PlannedTurnRig(Case(5, 8, new TurnMode(TurnOrder.Normal)), paint: true);
        rig.PutOn(1, 200, Along.AgainstTrack, arrowLeft: true);
        for (int i = 0; i < 3000 && Narrow(rig).Count == 0 && rig.Turns.Count == 0; i++) rig.Fix();
        Assert.That(rig.Turns, Is.Empty, "told while there is time to do something about it");
        Assert.That(Narrow(rig), Has.Count.EqualTo(1), string.Join(" | ", rig.Notices.Select(n => n.Text)));
        string told = Narrow(rig)[0];
        Assert.That(told, Does.Contain("Widen the headland or reduce the U-turn radius.").And.Contain("Skipping passes gives room to turn: "));

        for (int i = 0; i < 9000 && rig.Turns.Count < 3 && rig.AutoSteerOn; i++) rig.Fix();
        Assert.That(rig.Turns, Has.Count.EqualTo(3));
        Assert.That(Narrow(rig), Has.Count.EqualTo(1), "the same is not told at every end");
    }

    [Test]
    public void What_is_told_is_what_the_turn_gives_up()
    {
        var c = Case(5, 8, new TurnMode(TurnOrder.Normal));
        using var rig = Drive(c, 1);
        double told = double.Parse(Regex.Match(Narrow(rig)[0], @"(\d+) m before").Groups[1].Value, CultureInfo.InvariantCulture);
        var planner = TurnPlanner.Make(c.Inputs with { Field = c.Inputs.Field with { WorkArea = Inner(Headland) } });
        var from = planner.Stretches(1)[0];
        var turn = planner.Turn(new TurnRequest(from.Id, Along.AgainstTrack, new StretchId(rig.Turns[0].To, 0), Along.WithTrack));
        Assert.That(turn.Path, Is.Not.Null);
        // Driven to the south: the headland line lies at 16 m north, and the turn leaves above it.
        Assert.That(told, Is.EqualTo(planner.PointOn(1, turn.LeavesAt, Along.AgainstTrack).Northing - Headland).Within(1.1));
    }

    // A round turn, and a loop, that the headland holds.
    [TestCase(12, 6)]
    [TestCase(3, 4)]
    public void A_headland_wide_enough_says_nothing(double width, double radius)
    {
        using var rig = Drive(Case(width, radius, new TurnMode(TurnOrder.Normal)), 1);
        Assert.That(Narrow(rig), Is.Empty);
    }

    /// <summary>The advice is worked out from the plain turn's depth: with that many rows skipped the planner's own turns
    /// have the room, one row less and they have not.</summary>
    [Test]
    public void With_the_rows_told_skipped_the_turns_no_longer_begin_in_the_work([Values(3, 5, 8)] double width, [Values(6, 8, 10)] double radius)
    {
        var plain = Case(width, radius, new TurnMode(TurnOrder.Normal));
        var planner = TurnPlanner.Make(plain.Inputs with { Field = plain.Inputs.Field with { WorkArea = Inner(Headland) } });
        double given = GivenUp(planner, 1);
        int? rows = HeadlandRoom.RowsToSkip(new TurnMode(TurnOrder.Normal), radius, width, 1, given);
        TestContext.Out.WriteLine($"{width} m, radius {radius} m: gives up {given:F1} m, rows {rows}, then {(rows is { } n ? GivenUp(planner, n) : double.NaN):F1} m");
        if (given <= 5) { Assert.Pass("room enough as it is"); return; }
        Assert.That(rows, Is.Not.Null, "round, the turn fits a 16 m headland");
        // The alternate comes back by the rows skipped.
        Assert.That(GivenUp(planner, rows!.Value), Is.LessThanOrEqualTo(5), "room with the rows told");
    }

    private static List<Vec2> Inner(double by) => new() { new(by, by), new(200 - by, by), new(200 - by, 300 - by), new(by, 300 - by) };

    private static double GivenUp(TurnPlanner planner, int over)
    {
        var from = planner.Stretches(3)[0].Id;
        var turn = planner.Turn(new TurnRequest(from, Along.WithTrack, new StretchId(3 + over, 0), Along.AgainstTrack));
        Assert.That(turn.Path, Is.Not.Null, $"a turn {over} over");
        return HeadlandRoom.GivenUp(planner, from, Along.WithTrack, turn.LeavesAt);
    }
}
