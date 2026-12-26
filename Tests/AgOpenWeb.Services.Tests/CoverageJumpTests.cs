// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>The position jumps while sections paint: a receiver's wrong fix, or a tractor that was moved without signal.</summary>
[TestFixture]
public class CoverageJumpTests
{
    private static CoverageMapService Working()
    {
        var map = new CoverageMapService(ConfigurationStore.Instance);
        map.SetFieldBounds(-300, 300, -300, 300);
        map.StartMapping(0, new Vec2(-2, 0), new Vec2(2, 0));
        for (int i = 1; i <= 20; i++) map.AddCoveragePoint(0, new Vec2(-2, i * 0.5), new Vec2(2, i * 0.5));
        return map;
    }

    [TestCase(150, 60)]
    [TestCase(-120, 0)]
    public void NothingIsPaintedBetween_AndTheWorkGoesOnThere(double e, double n)
    {
        var map = Working();
        double before = map.TotalWorkedArea;
        Assert.That(before, Is.EqualTo(40).Within(0.1));

        map.AddCoveragePoint(0, new Vec2(e - 2, n), new Vec2(e + 2, n));

        Assert.That(map.TotalWorkedArea, Is.EqualTo(before).Within(1e-6));
        Assert.That(map.IsPointCovered(e / 2, (n + 10) / 2), Is.False);
        for (int i = 1; i <= 20; i++) map.AddCoveragePoint(0, new Vec2(e - 2, n + i * 0.5), new Vec2(e + 2, n + i * 0.5));
        Assert.That(map.TotalWorkedArea, Is.EqualTo(before + 40).Within(0.1));
        Assert.That(map.IsPointCovered(e, n + 5), Is.True);
        Assert.That(map.IsPointCovered(0, 5), Is.True, "what was worked before");
    }

    /// <summary>Half a minute without an answer, and a map that grew with every fix, before.</summary>
    [Test]
    public void AWrongPositionFarAway_DoesNotHoldTheProgramUp()
    {
        var map = Working();
        var time = Stopwatch.StartNew();
        for (int i = 0; i < 300; i++) map.AddCoveragePoint(0, new Vec2(500000 - 2, -4.6e6 + i * 0.5), new Vec2(500000 + 2, -4.6e6 + i * 0.5));

        Assert.That(time.Elapsed.TotalSeconds, Is.LessThan(20));
        Assert.That(map.IsPointCovered(0, 5), Is.True);
    }
}
