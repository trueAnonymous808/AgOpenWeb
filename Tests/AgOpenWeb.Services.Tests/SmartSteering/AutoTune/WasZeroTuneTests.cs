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

    [TestCase(1.0, 1.0, true)]
    [TestCase(-1.0, -0.8, true)]
    [TestCase(0.0, 1.0, false)]   // the last minutes only
    [TestCase(-0.6, 0.6, false)]
    public void A_step_is_asked_for_only_by_both_halves(double older, double newer, bool agree)
    {
        var t = new WasZeroTune();
        for (int i = 0; i < 400; i++) t.Add(older, 0, 9);
        for (int i = 0; i < 420; i++) t.Add(newer, 0, 9);
        Assert.That(t.HalvesAgree(), Is.EqualTo(agree));
        Assert.That(new WasZeroTune().HalvesAgree(), Is.False);
    }
}
