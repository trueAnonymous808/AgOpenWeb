// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Contour;

namespace AgOpenWeb.Services.Tests.Contour;

/// <summary>The goal point stays the look-ahead away at the line's end; it doesn't come under the wheels.</summary>
[TestFixture]
public class PathGoalTests
{
    private static List<Vec3> North(int metres)
    {
        var path = new List<Vec3>();
        for (int n = 0; n <= metres; n++) path.Add(new Vec3(0, n, 0));
        return path;
    }

    [TestCase(true, 10, 10.4, 15.4)]
    [TestCase(false, 10, 10.4, 5.4)]
    [TestCase(true, 49, 49.6, 54.6)]
    [TestCase(false, 0, 0.4, -4.6)]
    [TestCase(true, 49, 52, 57)]     // past the end
    [TestCase(true, 49, 58, 63)]
    [TestCase(false, 0, -3, -8)]
    public void TheGoalIsAlwaysAhead(bool forwards, int a, double at, double expected)
    {
        var goal = PathGoal.Find(North(50), a, a + 1, new Vec2(0, at), forwards, 5);
        Assert.That(goal.Easting, Is.EqualTo(0).Within(1e-9));
        Assert.That(goal.Northing, Is.EqualTo(expected).Within(1e-9));
    }

    [Test]
    public void ADoubledLastPoint_DoesNotLoseTheDirection()
    {
        var path = North(20);
        path.Add(new Vec3(0, 20, 0));
        var goal = PathGoal.Find(path, 19, 20, new Vec2(0, 19.5), true, 5);
        Assert.That(goal.Northing, Is.EqualTo(24.5).Within(1e-9));
    }
}
