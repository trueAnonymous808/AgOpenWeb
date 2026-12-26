// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using System;
using NUnit.Framework;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class HybridBlendTests
    {
        [Test]
        public void OnAStraightLineLqrSteersAlone()
        {
            var b = new HybridBlend();
            double share = 0;
            for (double t = 0; t < 10; t += 0.1) share = b.Update(t, 0, 0.02, 0.5);
            Assert.That(share, Is.EqualTo(0));
        }

        [Test]
        public void ATightCurveAheadHandsOverToMpcQuicklyAndBackSlowly()
        {
            var b = new HybridBlend();
            double t = 0, share = 0;
            for (; t < 0.6; t += 0.1) share = b.Update(t, 1 / 15.0, 0.02, 0.5);
            Assert.That(share, Is.EqualTo(1).Within(1e-9), "MPC within half a second");
            // on a gentle stretch, but not yet calm enough: MPC keeps it (the band between)
            for (double end = t + 2; t < end; t += 0.1) share = b.Update(t, 1 / 25.0, 0.02, 0.5);
            Assert.That(share, Is.EqualTo(1).Within(1e-9));
            // straight and on the line again: back to LQR over a couple of seconds, without a jump
            double before = share;
            share = b.Update(t, 0, 0.02, 0.5);
            Assert.That(before - share, Is.LessThan(0.05));
            for (double end = t + 3; t < end; t += 0.1) share = b.Update(t, 0, 0.02, 0.5);
            Assert.That(share, Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void FarOffTheLineMpcBringsItOn()
        {
            var b = new HybridBlend();
            double share = 0;
            for (double t = 0; t < 1; t += 0.1) share = b.Update(t, 0, 0.6, 0);
            Assert.That(share, Is.EqualTo(1).Within(1e-9));
            Assert.That(HybridBlend.Blend(2, 6, 0.25), Is.EqualTo(3).Within(1e-9));
            Assert.That(HybridBlend.Blend(2, double.NaN, 0.5), Is.EqualTo(2));
        }

        [Test]
        public void SwingingFromSideToSideGivesTheLineToLqrUntilFarOffIt()
        {
            var b = new HybridBlend { MotorKnown = true };
            double t = 0, share = 0;
            for (; t < 30; t += 0.1) share = b.Update(t, 0, 0.35 * System.Math.Sin(t), 3);   // a swing every six seconds
            Assert.That(b.Swings, Is.True);
            Assert.That(share, Is.EqualTo(0).Within(1e-9), "MPC keeps swinging it");
            for (double end = t + 1; t < end; t += 0.1) share = b.Update(t, 0, 1.2, 3);
            Assert.That(b.Swings, Is.False);
            Assert.That(share, Is.EqualTo(1).Within(1e-9), "far off MPC brings it on");
        }

        [Test]
        public void ComingOntoTheLineWithSwingsThatDieIsLeftToMpc()
        {
            var b = new HybridBlend { MotorKnown = true };
            for (double t = 0; t < 30; t += 0.1)
            {
                b.Update(t, 0, 0.7 * System.Math.Exp(-t / 5) * System.Math.Cos(t), 3);        // each swing half of the last
                Assert.That(b.Swings, Is.False, $"at {t:F1} s");
            }
        }
    }
}
