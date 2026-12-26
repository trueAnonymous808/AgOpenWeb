// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

[TestFixture]
public class IlqrSteeringTests
{
    private static IlqrSteering Plan(double rateDegS = 15) => new()
    {
        WheelbaseM = 2.8, SpeedMs = 2, AnswerPerS = 2.3, MotorPerS = 2.3, RateRadS = rateDegS * Math.PI / 180, LimitRad = 0.6,
    };

    // the tractor of the plan itself, driven by it
    private static (double Over, double Left, double Jump) Drive(IlqrSteering plan, double off, double seconds)
    {
        double heading = 0, wheels = 0, asked = 0, over = 0, jump = 0, side = Math.Sign(off);
        for (double t = 0; t < seconds; t += 0.1)
        {
            plan.WheelsRad = wheels;
            double next = plan.Solve(off, heading, wheels, asked);
            jump = Math.Max(jump, Math.Abs(next - asked) * 180 / Math.PI);
            asked = next;
            plan.Move(ref off, ref heading, ref wheels, asked, 0, 0.1);
            over = Math.Max(over, -side * off);
        }
        return (over, Math.Abs(off), jump);
    }

    [Test]
    public void It_comes_onto_the_line_from_either_side_without_running_over([Values(-0.4, 0.4)] double off, [Values(5, 15, 30)] double rateDegS)
    {
        var (over, left, _) = Drive(Plan(rateDegS), off, 15);
        Assert.That(over, Is.LessThan(0.04));   // (3 cm with the slowest motor)
        Assert.That(left, Is.LessThan(0.005));
    }

    [Test]
    public void Straight_on_the_line_it_asks_for_nothing() =>
        Assert.That(Plan().Solve(0, 0, 0, 0), Is.EqualTo(0).Within(1e-6));

    [Test]
    public void A_slow_motor_is_not_asked_for_angles_far_beyond_its_wheels()
    {
        const double Rad = Math.PI / 180;
        var plan = Plan(5);
        double full = IlqrSteering.Ahead * 5 * Rad * 0.1 / (1 - Math.Exp(-0.23));
        for (double wheels = -20; wheels <= 20; wheels += 5)
        {
            plan.Forget();
            plan.WheelsRad = wheels * Rad;
            Assert.That(Math.Abs(plan.Solve(0.5, 0.2, wheels * Rad, wheels * Rad) - wheels * Rad), Is.LessThanOrEqualTo(full + 1e-9));
        }
    }

    [Test]
    public void It_stays_within_the_steering_limit()
    {
        var plan = Plan();
        plan.LimitRad = 0.2;
        plan.WheelsRad = 0.2;
        Assert.That(Math.Abs(plan.Solve(-3, -0.8, 0.2, 0.2)), Is.LessThanOrEqualTo(0.2 + 1e-9));
    }

    /// <summary>A combine of 7 deg/s taken for 10 swung 2 m either way for minutes: nothing "moved" for the figures that were looked at.</summary>
    [Test]
    public void The_speed_of_a_slow_steering_is_known_after_its_first_big_angles()
    {
        var gear = new SteerDynamics();
        var kept = new GearMemory();
        double wheels = 0, t = 0;
        for (; t < 8; t += 0.1)
        {
            double asked = t < 4 ? 30 : -30;
            wheels += Math.Clamp(asked - wheels, -0.7, 0.7);
            gear.AddSample(t, asked, wheels, true);
        }
        gear.AnalyzeEarly();
        Assert.That(gear.Ready, Is.False);
        kept.TakeEarly(gear);
        Assert.That(kept.RightDegS, Is.EqualTo(7).Within(0.5));
        Assert.That(kept.LeftDegS, Is.EqualTo(7).Within(0.5));
        Assert.That(kept.DelayS, Is.NaN);
    }

    [Test]
    public void A_reset_vehicle_steers_by_the_automatic_choice()
    {
        var c = new SmartSteeringConfig { Method = SteerMethod.Lqr };
        c.ResetSettings();
        Assert.That(c.Method, Is.EqualTo(SteerMethod.Auto));
    }
}
