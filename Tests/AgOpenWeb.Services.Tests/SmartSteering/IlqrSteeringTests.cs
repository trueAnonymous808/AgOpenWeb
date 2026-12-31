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
    // A machine with a dead time, a motor, play and tyres of its own, steered with the dead time measured too short: how far off
    // it still is after 40 s (m).
    private static double Swing(double v, double dead, double gain, double rateDegS, double tyreM, double playDeg, double measuredDead, double laterS, double rateShare)
    {
        const double R = Math.PI / 180, L = 4;
        double motor = gain * 1.15, rate = rateDegS * rateShare * R, tyre = 0.4 / v;
        var plan = new IlqrSteering { WheelbaseM = L, SpeedMs = v, MotorPerS = motor, AnswerPerS = 1 / (1 / motor + tyre), RateRadS = rate, LimitRad = 27 * R };
        double off = 0.6, heading = 12 * R, gear = 0, wheels = 0, turning = 0, turns = 0, asked = 0, worst = 0;
        var sent = new System.Collections.Generic.List<double>();
        double At(double t) { int k = (int)Math.Floor(t * 10 + 1e-6); return k < 0 || sent.Count == 0 ? 0 : sent[Math.Min(k, sent.Count - 1)]; }
        for (int n = 0; n < 600; n++)
        {
            double t = n * 0.1, late = measuredDead + laterS + 0.1, e = off, h = heading, stand = gear;
            turns += (gear - turns) * (1 - Math.Exp(-0.1 / tyre));
            double will = turns;
            for (double gone = 0; gone < late - 1e-9;)
            {
                double dt = Math.Min(0.05, late - gone), was = At(t - late + gone);
                plan.Move(ref e, ref h, ref will, was, 0, dt);
                stand += Math.Clamp((1 - Math.Exp(-motor * dt)) * (was - stand), -rate * dt, rate * dt);
                gone += dt;
            }
            plan.WheelsRad = stand;
            asked = plan.Solve(e, h, will, asked);
            sent.Add(asked);
            for (int i = 0; i < 10; i++)
            {
                gear += Math.Clamp(gain * (At(t + i * 0.01 - dead) - gear), -rateDegS * R, rateDegS * R) * 0.01;
                wheels = Math.Clamp(wheels, gear - playDeg / 2 * R, gear + playDeg / 2 * R);
                turning += (wheels - turning) * 0.01 * v / tyreM;
                heading += v * Math.Tan(turning) / L * 0.01;
                off += v * Math.Sin(heading) * 0.01;
            }
            if (t > 40) worst = Math.Max(worst, Math.Abs(off));
        }
        return worst;
    }

    [Test]
    public void With_the_dead_time_measured_too_short_it_comes_to_rest_all_the_same()
    {
        var rnd = new Random(3);
        double U(double a, double b) => a + (b - a) * rnd.NextDouble();
        int plain = 0, planned = 0;
        for (int i = 0; i < 40; i++)
        {
            double v = U(1, 4), dead = U(0.1, 0.4), gain = U(1.5, 4), rate = U(6, 20), tyre = U(0.2, 0.8), play = U(0.1, 1.2);
            if (Swing(v, dead, gain, rate, tyre, play, Math.Max(0, dead - 0.1), 0, 1) > 0.15) plain++;
            if (Swing(v, dead, gain, rate, tyre, play, Math.Max(0, dead - 0.1), IlqrSteering.LaterS, IlqrSteering.RateShare) > 0.15) planned++;
        }
        TestContext.Out.WriteLine($"swinging without end: {plain} of 40 planned as measured, {planned} planned later and slower");
        Assert.That(plain, Is.GreaterThan(10), "the case is worth testing only when it swings as measured");
        Assert.That(planned, Is.LessThanOrEqualTo(2));
    }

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

    // The plan counts with the motor's full speed; asked only for as far as that gets it in a step, a motor softer than believed
    // drove at a part of it: recorded routes 24 cm off instead of 4.
    [Test]
    public void Where_the_plan_needs_the_full_speed_a_softer_motor_gets_an_angle_that_drives_it()
    {
        const double Rad = Math.PI / 180;
        var plan = Plan(5);
        double reach = 5 * Rad * 0.1 / (1 - Math.Exp(-0.23));
        foreach (int side in new[] { -1, 1 })
        {
            plan.Forget();
            plan.WheelsRad = 0;
            double first = plan.Solve(side * 1.5, side * 0.3, 0, 0), second = plan.Solve(side * 1.5, side * 0.3, 0, first);
            Assert.That(first * -side, Is.InRange(0.8 * reach, 1.55 * reach), "no jerk");
            Assert.That(second * -side, Is.GreaterThan(1.6 * reach));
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

    /// <summary>
    /// Taken for a steering of 10 deg/s and never asked more of, a quick motor keeps up with every angle, and its speed was never
    /// measured: each U-turn was planned as with a slow one.
    /// </summary>
    [TestCase(45, 30, 60)]
    [TestCase(14, 12, 21)]
    [TestCase(7, 6, 10)]
    public void A_steering_that_keeps_up_with_the_angles_is_asked_for_more(double motorDegS, double least, double most)
    {
        var gear = new SteerDynamics();
        var kept = new GearMemory();
        double wheels = 0, asked = 0, planned = 10;
        for (int i = 0; i < 600; i++)
        {
            // to 30 degrees on either side by turns, as fast as it is thought to turn
            double to = i / 100 % 2 == 0 ? 30 : -30;
            asked += Math.Clamp(to - asked, -planned * 0.1, planned * 0.1);
            wheels += Math.Clamp((asked - wheels) * 0.6, -motorDegS * 0.1, motorDegS * 0.1);
            gear.AddSample(i * 0.1, asked, wheels, true);
            if (i % 20 != 19) continue;
            gear.AnalyzeEarly();
            kept.TakeEarly(gear);
            planned = double.IsNaN(kept.SlowerDegS) ? kept.SupposedDegS(10) : kept.SlowerDegS;
        }
        Assert.That(planned, Is.InRange(least, most));
    }

    [Test]
    public void A_wheel_that_hardly_moves_tells_nothing_of_its_speed()
    {
        var gear = new SteerDynamics();
        var kept = new GearMemory();
        for (int i = 0; i < 600; i++) gear.AddSample(i * 0.1, Math.Sin(i * 0.1), Math.Sin(i * 0.1 - 0.3), true);
        gear.AnalyzeEarly();
        kept.TakeEarly(gear);
        Assert.That(kept.SupposedDegS(10), Is.EqualTo(10));
    }

    [Test]
    public void A_reset_vehicle_steers_by_the_automatic_choice()
    {
        var c = new SmartSteeringConfig { Method = SteerMethod.Lqr };
        c.ResetSettings();
        Assert.That(c.Method, Is.EqualTo(SteerMethod.Auto));
    }
}
