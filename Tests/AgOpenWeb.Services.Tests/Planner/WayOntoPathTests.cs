// AgOpenWeb
// Copyright (C) 2027 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.YouTurn;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Planner;

/// <summary>How far beside a path the tractor comes until it is back on it, reckoned before it is steered there.</summary>
[TestFixture]
public class WayOntoPathTests
{
    private static readonly WheelsNow Quick = new(0, 25, 0.3);

    // 60 m to the north, a point each half metre.
    private static List<Vec3> Straight()
    {
        var path = new List<Vec3>();
        for (int i = 0; i <= 120; i++) path.Add(new Vec3(0, i * 0.5, 0));
        return path;
    }

    private static double Widest(double right, double headingDeg, WheelsNow wheels, double speed = 2) =>
        WayOntoPath.WidestM(Straight(), 10, right, 5, headingDeg * Math.PI / 180, speed, wheels, 2.9, 35);

    [Test]
    public void On_the_path_it_stays_there() => Assert.That(Widest(0, 0, Quick), Is.LessThan(0.01));

    [TestCase(-3)]
    [TestCase(3)]
    public void From_beside_it_and_along_it_it_only_comes_nearer(double right) =>
        Assert.That(Widest(right, 0, Quick), Is.EqualTo(3).Within(0.05));

    [TestCase(-1)]
    [TestCase(1)]
    public void With_slow_wheels_turned_the_other_way_it_runs_out_before_they_have_come_round(int side)
    {
        double slow = Widest(3 * side, 50 * side, new WheelsNow(20 * side, 10, 0.5)), quick = Widest(3 * side, 50 * side, Quick);
        Assert.That(slow, Is.GreaterThan(7));
        Assert.That(quick, Is.LessThan(slow - 2), "the wheels make the difference");
    }

    [Test]
    public void The_faster_it_goes_the_further_out_it_runs() =>
        Assert.That(Widest(1, 40, new WheelsNow(10, 12, 0.5), 3), Is.GreaterThan(Widest(1, 40, new WheelsNow(10, 12, 0.5), 1) + 1));

    [Test]
    public void At_the_paths_end_it_is_over() =>
        Assert.That(WayOntoPath.WidestM(Straight(), 119, 0.2, 59.9, 0, 2, Quick, 2.9, 35), Is.LessThan(0.3));
}
