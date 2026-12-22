// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune;

[TestFixture]
public class WasZeroTuneTests
{
    [Test]
    public void The_median_of_the_readings_is_the_zero()
    {
        var t = new WasZeroTune();
        var r = new Random(1);
        for (int i = 0; i < 150; i++) t.Add(1.5 + r.NextDouble() - 0.5, 0, 9);
        Assert.That(t.Known, Is.False);
        for (int i = 0; i < 150; i++) t.Add(1.5 + r.NextDouble() - 0.5, 0, 9);
        Assert.That(t.Known, Is.True);
        Assert.That(t.ReadsDeg, Is.EqualTo(1.5).Within(0.1));
        t.Moved(-1.5);
        Assert.That(t.ReadsDeg, Is.EqualTo(0).Within(0.1));
    }

    [Test]
    public void Readings_all_over_the_place_say_nothing()
    {
        var t = new WasZeroTune();
        for (int i = 0; i < 400; i++) t.Add(i % 2 == 0 ? 6 : -6, 0, 9);
        Assert.That(t.Known, Is.False);
        t.Add(double.NaN, 0, 9);
        t.Add(1, 2, 9);
        t.Add(1, 0, 0.5);
        Assert.That(t.Count, Is.EqualTo(400));
    }
}
