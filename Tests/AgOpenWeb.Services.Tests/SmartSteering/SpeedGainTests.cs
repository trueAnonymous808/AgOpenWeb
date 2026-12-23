// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>The motor's gain by speed: what is sent, and how seldom (the module writes it to its EEPROM).</summary>
[TestFixture]
public class SpeedGainTests
{
    private static int Sent(AutoSteerConfig c) => PgnBuilder.BuildSteerSettingsPgn(c)[5];

    [Test]
    public void The_gain_goes_from_the_plain_one_to_the_fast_one()
    {
        Assert.That(SpeedGain.Kp(20, 0, 15), Is.EqualTo(20), "off: one gain");
        Assert.That(SpeedGain.Kp(20, 12, 5), Is.EqualTo(20));
        Assert.That(SpeedGain.Kp(20, 12, 10), Is.EqualTo(16));
        Assert.That(SpeedGain.Kp(20, 12, 18), Is.EqualTo(12));
    }

    [Test]
    public void Off_nothing_is_sent_and_the_plain_gain_stays()
    {
        var c = new AutoSteerConfig { ProportionalGain = 40 };
        var s = new SpeedGainSender();
        for (int i = 0; i < 100; i++) Assert.That(s.Due(c, i % 20, i * 0.5, 0), Is.False);
        Assert.That(Sent(c), Is.EqualTo(40));
    }

    [Test]
    public void The_module_gets_the_gain_for_the_speed()
    {
        var c = new AutoSteerConfig { ProportionalGain = 40, ProportionalGainFast = 20 };
        var s = new SpeedGainSender();
        s.Due(c, 0, 0, 0);
        Assert.That(Sent(c), Is.EqualTo(40));
        Assert.That(s.Due(c, 15, 10, 0), Is.True);
        Assert.That(Sent(c), Is.EqualTo(20));
        Assert.That(s.Due(c, 15, 20, 0), Is.False, "it has it");
        Assert.That(s.Due(c, 3, 21, 0), Is.True);
        Assert.That(Sent(c), Is.EqualTo(40));
        c.ProportionalGainFast = 0;
        Assert.That(s.Due(c, 15, 30, 0), Is.False);
        Assert.That(Sent(c), Is.EqualTo(40));
    }

    [Test]
    public void A_wandering_speed_does_not_wear_the_module_out()
    {
        var c = new AutoSteerConfig { ProportionalGain = 40, ProportionalGainFast = 20 };
        var s = new SpeedGainSender();
        int sent = 0;
        for (int i = 0; i < 36000; i++)   // an hour at 10 fixes a second, about 10 km/h
            if (s.Due(c, 10 + 0.3 * System.Math.Sin(i * 0.05), i * 0.1, 0)) sent++;
        Assert.That(sent, Is.LessThanOrEqualTo(2));
    }

    [Test]
    public void A_module_that_comes_back_gets_it_again()
    {
        var c = new AutoSteerConfig { ProportionalGain = 40, ProportionalGainFast = 20 };
        var s = new SpeedGainSender();
        s.Due(c, 2, 0, 0);
        Assert.That(s.Due(c, 2, 10, 0), Is.False);
        Assert.That(s.Due(c, 2, 20, 8), Is.False, "gone");
        Assert.That(s.Due(c, 2, 30, 0.1), Is.True, "back, perhaps with the gain it was left with");
    }

    [Test]
    public void The_baseline_keeps_it_and_reads_a_line_from_before()
    {
        var store = new ConfigurationStore();
        store.AutoSteer.ProportionalGainFast = 17;
        string line = SteerBaseline.From(store).Save();
        Assert.That(SteerBaseline.Load(line)!.KpFast, Is.EqualTo(17));
        Assert.That(SteerBaseline.Load(string.Join(";", line.Split(';')[..15]))!.KpFast, Is.EqualTo(0));
        store.AutoSteer.ProportionalGainFast = 0;
        SteerBaseline.Load(line)!.WriteTo(store);
        Assert.That(store.AutoSteer.ProportionalGainFast, Is.EqualTo(17));
    }
}
