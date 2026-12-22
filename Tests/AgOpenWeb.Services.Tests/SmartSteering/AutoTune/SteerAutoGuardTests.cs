// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    public class SteerAutoGuardTests
    {
        private static SteerBaseline Start() => new SteerBaseline
        {
            Kp = 20,
            MinPwm = 25,
            Cpd = 100,
            Ackermann = 100,
            WasOffset = 0,
            DeadZoneHeading = 10,
            DeadZoneDelay = 5,
            Hold = 4,
            SpeedFactor = 2,
            SideHill = 0.2
        };

        [Test]
        public void Baseline_SurvivesSavingAndLoading()
        {
            SteerBaseline b = SteerBaseline.Load(Start().Save());
            Assert.That(b, Is.Not.Null);
            Assert.That(b.Kp, Is.EqualTo(20));
            Assert.That(b.Cpd, Is.EqualTo(100));
            Assert.That(b.Hold, Is.EqualTo(4));
            Assert.That(b.SideHill, Is.EqualTo(0.2));
            Assert.That(b.DeadZoneDelay, Is.EqualTo(5));
        }

        [Test]
        public void Baseline_UnreadableTextGivesNone()
        {
            Assert.That(SteerBaseline.Load(""), Is.Null);
            Assert.That(SteerBaseline.Load("1;2;3"), Is.Null);
            Assert.That(SteerBaseline.Load("a;b;c;d;e;f;g;h;i;j"), Is.Null);
        }

        [Test]
        public void Guard_KeepsEveryValueNearItsStart()
        {
            SteerBaseline b = Start();
            Assert.That(SteerAutoGuard.KpOk(b, 30), Is.True);
            Assert.That(SteerAutoGuard.KpOk(b, 61), Is.True);    // three times (+1)
            Assert.That(SteerAutoGuard.KpOk(b, 6), Is.False);     // less than a third
            Assert.That(SteerAutoGuard.CpdOk(b, 125), Is.True);
            Assert.That(SteerAutoGuard.CpdOk(b, 152), Is.False);
            Assert.That(SteerAutoGuard.AckermannOk(b, 75), Is.True);
            Assert.That(SteerAutoGuard.AckermannOk(b, 49), Is.False);
            Assert.That(SteerAutoGuard.WasOffsetOk(b, 950, 100), Is.True);   // 9.5°
            Assert.That(SteerAutoGuard.WasOffsetOk(b, 1050, 100), Is.False);  // 10.5°
            Assert.That(SteerAutoGuard.HoldOk(b, 12), Is.True);
            Assert.That(SteerAutoGuard.HoldOk(b, 12.1), Is.False);
            Assert.That(SteerAutoGuard.SpeedFactorOk(b, 0.66), Is.True);
            Assert.That(SteerAutoGuard.SpeedFactorOk(b, 0.6), Is.False);
            Assert.That(SteerAutoGuard.SideHillOk(b, 0.7), Is.True);
            Assert.That(SteerAutoGuard.SideHillOk(b, 0.8), Is.False);
            Assert.That(SteerAutoGuard.DeadZoneOk(b, 100), Is.True);
            Assert.That(SteerAutoGuard.DeadZoneOk(b, 120), Is.False);
            Assert.That(SteerAutoGuard.DelayOk(b, 9), Is.True);
            Assert.That(SteerAutoGuard.DelayOk(b, 10), Is.False);
            Assert.That(SteerAutoGuard.MinPwmOk(b, 65), Is.True);
            Assert.That(SteerAutoGuard.MinPwmOk(b, 66), Is.False);
        }
    }
}
