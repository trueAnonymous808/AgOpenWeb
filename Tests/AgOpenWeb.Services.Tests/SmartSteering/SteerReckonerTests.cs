// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>RTK lost on a tractor without a heading sensor: the wheels' angle carries the heading, and the bridge knows how little that is worth.</summary>
[TestFixture]
public class SteerReckonerTests
{
    private const double Dt = 0.1, Speed = 2.5, Wheelbase = 2.8, Rad = Math.PI / 180;

    // it turns 0.7 of what its wheels say, and its sensor reads 1.5 degrees too little
    private sealed class Tractor
    {
        public double T, E, N, Heading, Wheels;
        public const double Share = 0.7, ZeroDeg = 1.5;
        public double Reads => Wheels - ZeroDeg;

        public void Drive(double wheels)
        {
            Wheels = wheels;
            Heading += Speed * Dt * Share * Math.Tan(wheels * Rad) / Wheelbase;
            E += Speed * Dt * Math.Sin(Heading);
            N += Speed * Dt * Math.Cos(Heading);
            T += Dt;
        }
    }

    private static double Off(RtkBridge bridge, Tractor it, bool rtk)
    {
        bridge.Step(it.T, rtk, rtk ? 4 : 5, it.E, it.N, Speed, it.Heading, double.NaN, it.Reads, Wheelbase, out double e, out double n);
        return 100 * Math.Sqrt((e - it.E) * (e - it.E) + (n - it.N) * (n - it.N));
    }

    private static (RtkBridge, Tractor) Worked(double minutes)
    {
        var bridge = new RtkBridge { BlendGnss = false, MaxErrorCm = 10 };
        var it = new Tractor();
        while (it.T < minutes * 60) { it.Drive(it.T % 60 > 50 ? 20 : 0); Off(bridge, it, true); }
        return (bridge, it);
    }

    [TestCase(0.2, 25)]
    [TestCase(0.2, 0)]
    [TestCase(10, 25)]
    [TestCase(10, 0)]
    public void It_hands_over_before_it_is_far_off(double workedMinutes, double wheels)
    {
        var (bridge, it) = Worked(workedMinutes);
        double worst = 0, end = it.T + 30;
        while (it.T < end) { it.Drive(wheels); double off = Off(bridge, it, false); if (bridge.Active) worst = Math.Max(worst, off); }
        Assert.Multiple(() =>
        {
            Assert.That(bridge.Now, Is.EqualTo(RtkBridge.Phase.Expired));
            Assert.That(worst, Is.LessThan(15));
        });
    }

    [Test]
    public void How_the_tractor_turns_is_learnt_while_rtk_is_good()
    {
        var by = new SteerReckoner();
        var it = new Tractor();
        while (it.T < 600) { it.Drive(it.T % 60 > 50 ? 20 : 0); by.Learn(it.T, it.Heading, Speed, it.Reads, Wheelbase); }
        Assert.Multiple(() =>
        {
            Assert.That(by.Share, Is.EqualTo(0.7).Within(0.05));
            Assert.That(by.ZeroDeg, Is.EqualTo(0.7 * 1.5).Within(0.2));
        });
    }

    [Test]
    public void Once_learnt_a_short_loss_on_the_line_is_carried_over()
    {
        var (bridge, it) = Worked(10);
        double end = it.T + 1.5, worst = 0;
        while (it.T < end) { it.Drive(0); worst = Math.Max(worst, Off(bridge, it, false)); }
        Assert.Multiple(() =>
        {
            Assert.That(bridge.Active, Is.True);
            Assert.That(worst, Is.LessThan(3));
        });
    }
}
