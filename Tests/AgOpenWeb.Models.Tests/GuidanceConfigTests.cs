// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Models.Tests;

/// <summary>
/// #99: the AutoSteer panel edits GuidanceConfig's steering-tuning values directly.
/// </summary>
[TestFixture]
public class GuidanceConfigTests
{
    [TestCase(1.0, 0.0)]
    [TestCase(0.2, -80.0)]  // AgOpenGPS slider minimum
    [TestCase(2.0, 100.0)]  // AgOpenGPS slider maximum
    [TestCase(1.25, 25.0)]
    public void UTurnCompensation_PercentRoundTrips(double multiplier, double percent)
    {
        Assert.That(GuidanceConfig.UTurnCompensationToPercent(multiplier), Is.EqualTo(percent).Within(1e-9));
        Assert.That(GuidanceConfig.UTurnCompensationFromPercent(percent), Is.EqualTo(multiplier).Within(1e-9));
    }

    // A lap's corners: as tight as the tractor can be steered with some lock in hand, so that less of the field's corners is left.
    [TestCase(2.9, 40, 8, "rear", 5.18)]
    [TestCase(2.9, 40, 8, "front", 5.18)]
    [TestCase(2.9, 40, 4, "rear", 4)]        // the operator turns tighter than that
    [TestCase(3.8, 25, 8, "rear", 8)]        // a long tractor with little lock: never wider than its U-turns
    [TestCase(2.9, 40, 8, "trailing", 8)]    // a drawbar takes no tighter bend than the U-turn's
    [TestCase(2.9, 40, 8, "tbt", 8)]
    public void The_corner_of_a_pass_is_what_the_rig_can_turn(double wheelbase, double lock_, double turn, string tool, double radius)
    {
        var store = new ConfigurationStore();
        store.Vehicle.Wheelbase = wheelbase;
        store.Vehicle.MaxSteerAngle = lock_;
        store.Guidance.UTurnRadius = turn;
        store.Tool.SetToolType(tool);
        Assert.That(store.PassCornerRadius(lap: true), Is.EqualTo(radius).Within(0.01));
        Assert.That(store.PassCornerRadius(lap: false), Is.EqualTo(turn), "a curve driven to and fro");
    }

    [Test]
    public void The_distance_from_the_boundary_may_go_some_way_over_it_and_is_always_a_number()
    {
        var store = new ConfigurationStore();
        var g = store.Guidance;
        g.UTurnDistanceFromBoundary = -3;
        Assert.That((g.UTurnDistanceFromBoundary, g.UTurnInset, g.UTurnOverBoundary), Is.EqualTo((-3.0, 0.0, 3.0)));
        g.UTurnDistanceFromBoundary = 4.5;
        Assert.That(g.UTurnDistanceFromBoundary, Is.EqualTo(4.5));

        using (var sent = SettingSource.Command(store, "test"))
        {
            g.UTurnDistanceFromBoundary = -GuidanceConfig.MostUTurnOverBoundary - 1;
            g.UTurnDistanceFromBoundary = double.NaN;
            g.UTurnDistanceFromBoundary = double.NegativeInfinity;
            Assert.That(sent.Refused, Has.Count.EqualTo(3));
        }
        Assert.That(g.UTurnDistanceFromBoundary, Is.EqualTo(4.5), "the value before is kept");
    }

    [Test]
    public void ResetSteeringTuning_RestoresNewProfileDefaults_AndLeavesUTurnGeometry()
    {
        var g = new GuidanceConfig
        {
            IsPurePursuit = false,
            GoalPointLookAheadHold = 9,
            GoalPointLookAheadMult = 2.5,
            PurePursuitIntegralGain = 0.4,
            StanleyDistanceErrorGain = 3,
            StanleyHeadingErrorGain = 3,
            UTurnCompensation = 1.8,
            UTurnRadius = 12,
        };

        g.ResetSteeringTuning();

        Assert.Multiple(() =>
        {
            Assert.That(g.IsPurePursuit, Is.True);
            Assert.That(g.GoalPointLookAheadHold, Is.EqualTo(3.0)); // AgOpenGPS's defaults (checklist 10.7)
            Assert.That(g.GoalPointLookAheadMult, Is.EqualTo(1.5));
            Assert.That(g.PurePursuitIntegralGain, Is.EqualTo(0.0));
            Assert.That(g.StanleyDistanceErrorGain, Is.EqualTo(1.0));
            Assert.That(g.StanleyHeadingErrorGain, Is.EqualTo(1.0));
            Assert.That(g.UTurnCompensation, Is.EqualTo(1.0));
            Assert.That(g.UTurnRadius, Is.EqualTo(12), "Not a steering-tuning value — must be left alone");
        });
    }
}
