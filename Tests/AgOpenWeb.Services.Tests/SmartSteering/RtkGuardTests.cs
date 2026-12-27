// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering;

[TestFixture]
public class RtkGuardTests
{
    [Test]
    public void Quiet_until_an_rtk_fix_was_seen()
    {
        var guard = new RtkGuard();
        Assert.That(guard.Update(0, 5, 1), Is.False);
        Assert.That(guard.Now, Is.EqualTo(RtkGuard.State.Off));
        Assert.That(guard.Shown(false, 0), Is.Null);
    }

    [Test]
    public void Losing_the_fix_is_told_once_and_the_time_counted()
    {
        var guard = new RtkGuard();
        guard.Update(0, 4, 1);
        Assert.That(guard.Now, Is.EqualTo(RtkGuard.State.Good));
        Assert.That(guard.Update(1, 5, 1), Is.True);
        Assert.That(guard.Update(5, 5, 1), Is.False);
        Assert.That(guard.DegradedForS, Is.EqualTo(4).Within(1e-9));
        Assert.That(guard.ShouldDisengage(10, false), Is.False);
        guard.Update(12, 5, 1);
        Assert.That(guard.ShouldDisengage(0, false), Is.False, "0: never");
        Assert.That(guard.ShouldDisengage(10, true), Is.False, "the bridge holds the position");
        Assert.That(guard.ShouldDisengage(10, false), Is.True);
        Assert.That(guard.ShouldDisengage(10, false), Is.False, "switched on again on purpose");
        guard.Update(13, 4, 1);
        Assert.That(guard.Now, Is.EqualTo(RtkGuard.State.Good));
        guard.Update(14, 5, 1);
        guard.Update(25, 5, 1);
        Assert.That(guard.ShouldDisengage(10, false), Is.True, "another loss");
    }

    [Test]
    public void A_minute_without_corrections_is_no_loss_while_the_receiver_holds_its_fix_and_longer_is()
    {
        var guard = new RtkGuard();
        guard.Update(0, 4, 1);
        Assert.That(guard.Update(1, 4, 11.5), Is.False);
        Assert.That(guard.Update(2, 4, 38), Is.False);
        Assert.That(guard.Update(3, 4, 61), Is.True);
        Assert.That(guard.Shown(false, 0), Is.EqualTo(new AgOpenWeb.Models.State.RtkLost(4, 0, true, false, 0)));
    }

    [Test]
    public void A_receiver_that_gives_its_fix_up_without_corrections_is_a_loss_at_once()
    {
        var guard = new RtkGuard();
        guard.Update(0, 4, 1);
        guard.Update(1, 4, 30);
        Assert.That(guard.Update(2, 5, 31), Is.True);
        Assert.That(guard.Shown(false, 0)!.LinkDown, Is.True);
    }

    [TestCase(1.0, false), TestCase(9.0, true)]
    public void It_tells_the_link_from_the_sky(double age, bool link)
    {
        var guard = new RtkGuard();
        guard.Update(0, 4, 1);
        guard.Update(1, 5, age);
        guard.Update(4, 5, age + 3);
        Assert.That(guard.Shown(true, 3.6), Is.EqualTo(new AgOpenWeb.Models.State.RtkLost(5, 3, link, true, 4)));
    }

    // a row up, a row back, RTK between them
    [Test]
    public void The_way_without_rtk_is_marked_stretch_by_stretch()
    {
        var guard = new RtkGuard();
        double t = 0, n = 0;
        void Drive(int quality, double metres, int way, double e, bool bridged = false)
        {
            for (double m = 0; m < metres; m += 0.2, t += 0.1)
            {
                guard.Update(t, quality, 1);
                guard.Mark(true, bridged, e, n);
                n += 0.2 * way;
            }
        }
        Drive(4, 20, 1, 0);
        Assert.That(guard.Marks, Is.Empty);
        Drive(5, 100, 1, 0);
        Assert.That(guard.Marks.Count, Is.EqualTo(1), "seen while it lasts");
        Drive(4, 20, 1, 0);
        var first = guard.Marks;
        Assert.That(first[0].Count, Is.EqualTo(2), "a straight way is two points");
        Assert.That((first[0][0].Northing, first[0][^1].Northing), Is.EqualTo((20.0, 120.0)).Using<(double, double)>((a, b) => Math.Abs(a.Item1 - b.Item1) < 1.2 && Math.Abs(a.Item2 - b.Item2) < 1.2));
        Drive(5, 30, -1, 3, bridged: true);
        Assert.That(guard.Marks, Is.SameAs(first), "bridged: nothing to mark, nothing sent again");
        Drive(5, 30, -1, 3);
        Drive(4, 1, -1, 3);
        Assert.That(guard.Marks.Count, Is.EqualTo(2));
        guard.Mark(false, false, 0, 0);
        Assert.That(guard.Marks, Is.Empty, "the field closed");
    }

    [Test]
    public void A_bend_keeps_its_shape_and_a_way_back_is_not_cut_short()
    {
        var guard = new RtkGuard();
        guard.Update(0, 4, 1);
        guard.Update(1, 5, 1);
        for (double a = 0; a < Math.PI; a += 0.02) guard.Mark(true, false, 10 * Math.Cos(a), 10 * Math.Sin(a));
        for (double m = 0; m < 40; m += 0.5) guard.Mark(true, false, -10, -m);
        for (double m = 40; m > 0; m -= 0.5) guard.Mark(true, false, -10, -m);
        guard.Update(2, 4, 1);
        guard.Mark(true, false, 0, 0);
        var line = guard.Marks.Single();
        Assert.That(line.Count, Is.InRange(8, 45));
        Assert.That(line.Min(p => p.Northing), Is.LessThan(-38));
        for (int i = 1; i < line.Count; i++)
            if (line[i].Northing > 0.5 && line[i - 1].Northing > 0.5)
            {
                double me = (line[i].Easting + line[i - 1].Easting) / 2, mn = (line[i].Northing + line[i - 1].Northing) / 2;
                Assert.That(Math.Sqrt(me * me + mn * mn), Is.EqualTo(10).Within(0.25));
            }
    }
}
