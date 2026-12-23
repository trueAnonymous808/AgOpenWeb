// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>The roll compensation's timing, and what the sensor's linearity does to the angles.</summary>
[NonParallelizable] // the clock is a singleton
public class RoughGroundTests
{
    [TearDown] public void TearDown() => Clock.Reset();

    [Test]
    public void A_late_roll_is_carried_forward_and_an_early_one_taken_from_before()
    {
        var clock = new TestClock();
        Clock.Set(clock);
        var config = new SmartSteeringConfig();
        var rough = new RoughGround(config);
        double roll = 0;
        for (int i = 0; i < 20; i++)   // rolls over by 5 degrees a second
        {
            clock.AdvanceSeconds(0.1);
            rough.NextFix(roll = i * 0.5);
        }
        Assert.That(rough.CompensationRoll(roll), Is.EqualTo(roll));
        config.RollShiftS = 0.1;
        Assert.That(rough.CompensationRoll(roll), Is.EqualTo(roll + 0.5).Within(0.02));
        config.RollShiftS = -0.1;
        Assert.That(rough.CompensationRoll(roll), Is.EqualTo(roll - 0.5).Within(0.02));
    }

    [Test]
    public void The_angle_sent_is_the_one_the_sensor_reads_for_the_wheels_angle()
    {
        foreach (double wheels in new[] { -30.0, -12, -3, 0, 3, 12, 30 })
        {
            double sent = WasLinearity.Apply(wheels, 0.92, 1.1);
            Assert.That(sent * WasLinearity.Factor(sent, 0.92, 1.1), Is.EqualTo(wheels).Within(0.2));
            Assert.That(WasLinearity.Apply(wheels, 1, 1), Is.EqualTo(wheels));
        }
    }
}
