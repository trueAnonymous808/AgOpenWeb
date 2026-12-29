// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Threading;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>The program goes before the others only while it leaves them something.</summary>
[TestFixture]
public class OwnLoadTests
{
    /// <summary>Seconds until <see cref="OwnLoad.Ahead"/> becomes <paramref name="wanted"/> with this many processors taken; -1 if not within the limit.</summary>
    private static double Until(OwnLoad load, bool wanted, double taken, double limit = 1000)
    {
        for (double t = OwnLoad.LookSeconds; t <= limit; t += OwnLoad.LookSeconds)
            if (load.Step(OwnLoad.LookSeconds, taken * OwnLoad.LookSeconds) == wanted) return t;
        return -1;
    }

    [TestCase(1, 1.0)]
    [TestCase(2, 1.9)]
    [TestCase(4, 3.8)]
    [TestCase(20, 19.6)]
    public void It_steps_aside_well_before_a_silent_page_switches_AutoSteer_off(int processors, double taken)
        => Assert.That(Until(new OwnLoad(processors), false, taken), Is.InRange(0.0, 0.75));

    [TestCase(1, 0.2)]
    [TestCase(2, 0.8)]
    [TestCase(4, 2.3)]    // the planner's two threads and the usual work
    [TestCase(20, 18.3)]
    public void The_usual_work_and_the_planner_do_not_move_it(int processors, double taken)
        => Assert.That(Until(new OwnLoad(processors), false, taken), Is.EqualTo(-1));

    [Test]
    public void One_short_burst_does_not_move_it()
    {
        var load = new OwnLoad(4);
        for (int i = 0; i < 20; i++)
        {
            Assert.That(load.Step(OwnLoad.LookSeconds, 4 * OwnLoad.LookSeconds), Is.True);
            Assert.That(load.Step(OwnLoad.LookSeconds, 0.3 * OwnLoad.LookSeconds), Is.True);
        }
    }

    [Test]
    public void It_comes_back_after_a_calm_while_and_later_each_time()
    {
        var load = new OwnLoad(4);
        double last = 0;
        foreach (double wait in new[] { 10.0, 20, 40, 80, 160, 320, 320 })
        {
            Assert.That(Until(load, false, 4), Is.InRange(0.0, 0.75));
            Assert.That(Until(load, true, 2), Is.EqualTo(-1), "a loop that gets only half of the processors beside the others is not calm");
            last = Until(load, true, 0.3);
            Assert.That(last, Is.EqualTo(wait).Within(0.01));
        }
        Assert.That(Until(load, false, 0.3, 601), Is.EqualTo(-1));
        Until(load, false, 4);
        Assert.That(Until(load, true, 0.3), Is.EqualTo(10).Within(0.01), "ten minutes without one: forgotten");
    }

    [Test]
    public void A_look_without_time_says_nothing() => Assert.That(new OwnLoad(1).Step(0, 5), Is.True);
}
