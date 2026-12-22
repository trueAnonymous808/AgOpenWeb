// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    /// <summary>Two settings taking turns pass by pass: the ground's changes do not decide, a real difference does.</summary>
    public class TurnsTrialTests
    {
        // the ground gets rougher or calmer along the field, every pass differs by chance; the new setting's error is k times the old one's
        private static TurnsVerdict Run(double k, int seed, double drift, out int passes)
        {
            var rnd = new Random(seed);
            var t = new TurnsTrial();
            t.Begin();
            TurnsVerdict v = TurnsVerdict.Pending;
            while (v == TurnsVerdict.Pending)
            {
                double chance = (rnd.NextDouble() + rnd.NextDouble() + rnd.NextDouble() - 1.5) * 0.4;
                v = t.Add(3 * Math.Exp(drift * t.Passes + chance) * (t.NewsTurn ? k : 1));
            }
            passes = t.Passes;
            return v;
        }

        private static int Better(double k, double drift)
        {
            int n = 0;
            for (int seed = 1; seed <= 200; seed++) if (Run(k, seed, drift, out _) == TurnsVerdict.Better) n++;
            return n;
        }

        [Test]
        public void TheSameSetting_IsHardlyEverCalledBetter()
        {
            foreach (double drift in new[] { 0, 0.03, -0.03 })
                Assert.That(Better(1, drift), Is.LessThanOrEqualTo(12), "of 200, drift " + drift);
        }

        [Test]
        public void ARealImprovement_IsFound()
        {
            Assert.That(Better(0.75, 0), Is.GreaterThan(160));
            Assert.That(Better(0.75, 0.03), Is.GreaterThan(120), "on ground that gets rougher");
            Assert.That(Better(1.25, -0.03), Is.LessThanOrEqualTo(1), "worse, on ground that gets calmer");
        }

        [Test]
        public void AClearlyWorseSetting_IsGivenUpEarly_AndItEndsInAnyCase()
        {
            int early = 0;
            for (int seed = 1; seed <= 50; seed++)
            {
                Assert.That(Run(2, seed, 0, out int n), Is.EqualTo(TurnsVerdict.NoBetter));
                if (n <= 12) early++;
                Run(0.95, seed, 0, out n);
                Assert.That(n, Is.LessThanOrEqualTo(TurnsTrial.LastLook));
            }
            Assert.That(early, Is.GreaterThan(45));
        }

        [Test]
        public void EachSetting_DrivesBothWaysAsOften()
        {
            var t = new TurnsTrial();
            t.Begin();
            var count = new int[2, 2];
            for (int i = 0; i < 8; i++) { count[t.NewsTurn ? 1 : 0, i % 2]++; t.Add(3); }
            Assert.That(count, Is.All.EqualTo(2));
        }

        [Test]
        public void ComingOntoTheLine_IsNotCounted_AndAShortPassTellsNothing()
        {
            var track = new List<double[]>();
            for (int i = 0; i < 20; i++) track.Add(new[] { 0.0, i, 1.0 - i * 0.05 });
            for (int i = 20; i < 200; i++) track.Add(new[] { 0.0, i, i % 2 == 0 ? 0.03 : -0.03 });
            Assert.That(TurnsTrial.HeldRmsCm(track), Is.EqualTo(3).Within(0.05));
            Assert.That(TurnsTrial.HeldRmsCm(track.GetRange(0, 50)), Is.NaN);
            Assert.That(TurnsTrial.HeldRmsCm(new List<double[]>()), Is.NaN);
        }
    }
}
