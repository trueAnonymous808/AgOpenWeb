// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.YouTurn.Planner;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>
/// A pass the planner passes over for the one after it (#1084, a drive of 2026-12-13, from its bug report dump): a
/// pond cuts the passes in two, the path round it lands on the short stretch behind, and from there no turn onto
/// the next pass is found in the time allowed, so the turn goes two passes over. The operator was told nothing: the
/// refusals were in the log only, since an end is told only when none of its candidates has a turn. With less
/// Extension the turn is there, which the operator was not told either.
/// </summary>
[TestFixture]
public class PassLeftOutToldTests
{
    // The field of the dump in its own metres: the fence, the pond, the curve drawn on the map.
    private static readonly (double E, double N)[] Fence =
    {
        (-298.55, -11.59), (-280.10, 126.89), (-212.88, 188.43), (2.86, 296.66), (46.60, -9.04),
    };

    private static readonly (double E, double N)[] Pond =
    {
        (-195.57, 154.58), (-207.97, 131.04), (-205.01, 115.03), (-174.09, 108.47), (-159.58, 126.40), (-161.67, 154.16),
    };

    private static readonly (double E, double N)[] Curve =
    {
        (19.36, -29.06), (19.07, -27.08), (18.78, -25.10), (18.49, -23.12), (18.20, -21.14), (17.92, -19.16), (17.63, -17.18),
        (17.34, -15.20), (17.05, -13.22), (16.76, -11.25), (16.48, -9.27), (14.98, 0.99), (13.88, 11.38), (13.01, 21.84),
        (12.19, 32.33), (11.26, 42.77), (10.04, 53.12), (8.38, 63.33), (6.11, 73.32), (3.04, 83.06), (-0.97, 92.47),
        (-6.10, 101.73), (-12.26, 110.98), (-19.25, 120.15), (-26.87, 129.15), (-34.91, 137.91), (-43.18, 146.37),
        (-51.47, 154.43), (-59.59, 162.02), (-67.33, 169.08), (-74.49, 175.52), (-81.19, 181.21), (-87.70, 186.15),
        (-94.06, 190.47), (-100.29, 194.31), (-106.44, 197.80), (-112.53, 201.06), (-118.61, 204.24), (-124.69, 207.47),
        (-130.82, 210.87), (-137.02, 214.57), (-138.77, 215.62), (-140.52, 216.67), (-142.27, 217.71), (-144.02, 218.76),
        (-145.77, 219.80), (-147.52, 220.85), (-149.27, 221.90), (-151.02, 222.94), (-152.77, 223.99), (-154.52, 225.03),
        (-156.27, 226.08), (-158.02, 227.13), (-159.77, 228.17), (-161.53, 229.22), (-163.28, 230.26), (-165.03, 231.31),
    };

    /// <summary>The dump's rig: a 4 m tool on the three-point hitch 1.8 m behind the axle, radius 8 m, 2 m from the
    /// boundary, the fence soft, every pass worked in turn; the Extension the 20 m it is installed with.</summary>
    private static CorpusCase Case() => new(
        new CorpusField("pond",
            Fence.Select(p => new Vec2(p.E, p.N)).ToList(),
            new[] { (IReadOnlyList<Vec2>)Pond.Select(p => new Vec2(p.E, p.N)).ToList() },
            new[] { ("curve", (IReadOnlyList<Vec3>)Curve.Select(p => new Vec3(p.E, p.N, 0)).ToList()) }),
        0, new CorpusRig("4m-r8", new ToolGeometry(ToolMount.RearFixed, 4, 0, -1.8, 0, 0, 0), 8, 2), false,
        new TurnMode(TurnOrder.Normal), "normal");

    [Test]
    public void A_pass_passed_over_for_the_one_after_it_is_told_with_the_setting_that_would_give_the_turn()
    {
        // The planner on a worker as slow as the Pi's (1,000 poses a fix), the table of turns filled ahead: the
        // paths round the pond are found by the filling, as in the drive.
        using var rig = new PlannedTurnRig(Case(), configure: cfg => cfg.Vehicle.ThreePointHitchLength = 1.8, fixesToAnswer: 1, fillPosesPerFix: 1000);
        // As driven: pass -22 towards the pond, the U-turn arrow to the left, so -23 and -24 follow. Which turn such a
        // slow worker finds no time for (the dump's was the one behind the pond, from -24) goes by where the passes
        // end to the metre: whichever it is, the operator is told.
        rig.PutOn(-22, 300, Along.WithTrack, arrowLeft: true);
        DrivenTurn? last = null;
        bool roundThePond = false;
        for (int i = 0; i < 12_000 && last == null && rig.AutoSteerOn; i++)
        {
            int turns = rig.Turns.Count;
            rig.Fix();
            if (rig.Turns.Count == turns) continue;
            var turn = rig.Turns[^1];
            if (turn.From == turn.To) roundThePond = true;
            else if (roundThePond && turn.To < -24) last = turn;
        }
        string told = string.Join(" | ", rig.Notices.Select(n => n.Text));
        Assert.That(rig.CycleErrors, Is.Empty);
        Assert.That(last, Is.Not.Null, "a pass was driven round the pond and the turns behind it made, to past pass -24: "
            + string.Join(", ", rig.Turns.Select(t => $"{t.From} to {t.To}")) + "; told: " + told);
        // Every pass worked in turn leaves nothing to tell.
        if (rig.Turns.Find(t => t.From - t.To > 1) is not { } over) return;
        Assert.That(rig.Notices.Select(n => n.Text), Has.Some.StartsWith("No U-turn onto the next pass").And.Contains("Settling distance"),
            $"the turn went from pass {over.From} to pass {over.To}, pass {over.From - 1} left out, and the operator was told: {(told.Length > 0 ? told : "nothing")}");
    }
}
