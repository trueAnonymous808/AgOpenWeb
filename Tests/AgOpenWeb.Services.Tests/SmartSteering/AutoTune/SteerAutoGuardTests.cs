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

        [Test]
        public void ScaleStep_NoiseIsLeft_ARealErrorIsNot_AlsoOnASensorOfFewCounts()
        {
            Assert.That(SteerAutoGuard.ScaleStepWorth(110, 110), Is.False);
            Assert.That(SteerAutoGuard.ScaleStepWorth(110, 113), Is.False);
            Assert.That(SteerAutoGuard.ScaleStepWorth(110, 114), Is.True);
            Assert.That(SteerAutoGuard.ScaleStepWorth(110, 100), Is.True);
            Assert.That(SteerAutoGuard.ScaleStepWorth(10, 11), Is.True);   // one count is a tenth there
        }

        private static SteerBaseline Values(int cpd = 110, int ackermann = 100, int zero = 50, double roll = 1, int kp = 20) => new()
        {
            Kp = kp, Cpd = cpd, Ackermann = ackermann, WasOffset = zero, RollZero = roll, AcquireFactor = 1, UTurnComp = 1, FusionWeight = 0.05,
        };

        private static SteerBaseline? Undo(HeldValue what, SteerBaseline before, SteerBaseline bad, SteerBaseline now)
        {
            var u = new HeldZeroUndo();
            u.Hold("x", what, before, bad, "A", 2, 5, false);
            return u.Take("A", now);
        }

        [Test]
        public void HeldUndo_PutsBackJustWhatWasJudged_WhileItIsStillThere()
        {
            var back = Undo(HeldValue.WasScale, Values(), Values(77, 80), Values(77, 80, zero: 70, kp: 33))!;
            Assert.That(new[] { back.Cpd, back.Ackermann, back.Kp, back.WasOffset }, Is.EqualTo(new[] { 110.0, 100, 33, 70 }));
            Assert.That(Undo(HeldValue.WasScale, Values(), Values(77, 80), Values(90, 80)), Is.Null, "set by hand since");
            Assert.That(Undo(HeldValue.WasZero, Values(), Values(zero: 90), Values(zero: 90, kp: 33))!.WasOffset, Is.EqualTo(50));
            Assert.That(Undo(HeldValue.WasZero, Values(), Values(zero: 90), Values(zero: 91)), Is.Null);
            Assert.That(Undo(HeldValue.RollZero, Values(), Values(roll: 2), Values(roll: 2))!.RollZero, Is.EqualTo(1));
        }
    }
}
