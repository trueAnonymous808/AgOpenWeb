// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    /// <summary>
    /// Keeping to the middle of the line: the whole LQR loop with a heading that is a little off, so the tractor runs
    /// beside the line - the learnt centre brings it back, without swinging, on a quick and on a slow steering.
    /// </summary>
    public class LineCentreTests
    {
        // returns the distance off the line (m) of each step
        private static List<double> Drive(LineCentre centre, double headingErrDeg, double speedMs, double deadS, double rateDegS, double seconds,
            bool learn = true, double startM = 0, double t0 = 0)
        {
            const double L = 2.8, dt = 0.1;
            var lqr = new LqrSteering();
            int n = lqr.DelaySteps(deadS);
            var sent = new List<double>(new double[n]);
            double x = startM, h = 0, wheels = 0;
            var rnd = new Random(5);
            var off = new List<double>();
            for (double t = t0; t < t0 + seconds; t += dt)
            {
                double seen = x + (rnd.NextDouble() - 0.5) * 0.02;
                double u = lqr.Steer(seen + centre.Apply(t, learn), h + headingErrDeg * Math.PI / 180, sent, speedMs, L, 0.0, 0.5);
                centre.Learn(t, seen, learn);
                double target = sent[n - 1];
                sent.Insert(0, u);
                sent.RemoveAt(n);
                double step = rateDegS * Math.PI / 180 * dt;
                wheels += Math.Max(-step, Math.Min(step, target - wheels));
                h += speedMs * Math.Tan(wheels) / L * dt;
                x += speedMs * Math.Sin(h) * dt;
                off.Add(x);
            }
            return off;
        }

        private static double Mean(List<double> v, int from, int to)
        {
            double s = 0;
            for (int i = from; i < to; i++) s += v[i];
            return s / (to - from);
        }

        [TestCase(2.3, 0.3, 20)]
        [TestCase(1.4, 0.6, 9)]
        [TestCase(3.5, 0.4, 15)]
        public void ATractorBesideTheLine_IsBroughtToItsMiddle(double speedMs, double deadS, double rateDegS)
        {
            List<double> before = Drive(new LineCentre(), 0.6, speedMs, deadS, rateDegS, 200, learn: false);
            Assert.That(Math.Abs(Mean(before, 1500, 2000)), Is.GreaterThan(0.01), "the case it is for");
            var c = new LineCentre();
            List<double> after = Drive(c, 0.6, speedMs, deadS, rateDegS, 200);
            Assert.That(Math.Abs(Mean(after, 1500, 2000)), Is.LessThan(0.003));
            // no swinging: the last minute stays within the noise
            double worst = 0;
            for (int i = 1400; i < 2000; i++) worst = Math.Max(worst, Math.Abs(after[i]));
            Assert.That(worst, Is.LessThan(0.03));
        }

        [Test]
        public void WhatWasLearnt_IsThereOnTheNextPass()
        {
            var c = new LineCentre();
            Drive(c, 0.6, 2.3, 0.3, 20, 200);
            double learnt = c.LearntM;
            List<double> next = Drive(c, 0.6, 2.3, 0.3, 20, 30, startM: 0.5, t0: 1000);
            Assert.That(c.LearntM, Is.EqualTo(learnt).Within(0.01), "coming onto the line does not spoil it");
            Assert.That(Math.Abs(Mean(next, 200, 300)), Is.LessThan(0.01));
        }

        [Test]
        public void NothingIsLearnt_ComingOntoTheLine_OrFromBadData()
        {
            var c = new LineCentre();
            for (double t = 0; t < 60; t += 0.1) c.Learn(t, 0.4, true);
            Assert.That(c.LearntM, Is.Zero, "far off");
            for (double t = 60; t < 120; t += 0.1) c.Learn(t, 0.05, false);
            Assert.That(c.LearntM, Is.Zero, "bad data");
            for (double t = 120; t < 180; t += 0.1) c.Learn(t, 0.05, ((int)(t * 10)) % 20 != 0);
            Assert.That(c.LearntM, Is.Zero, "never settled");
            c.Learn(200, double.NaN, true);
            Assert.That(c.LearntM, Is.Zero);
        }

        [Test]
        public void ItNeverGrowsBeyondItsLimit_AndIsEasedInAndOut()
        {
            var c = new LineCentre();
            for (double t = 0; t < 600; t += 0.1) c.Learn(t, 0.1, true);
            Assert.That(c.LearntM, Is.EqualTo(LineCentre.MaxM).Within(1e-9));
            Assert.That(c.AtLimit, Is.True);
            double last = 0;
            for (double t = 600; t < 610; t += 0.1)
            {
                double s = c.Apply(t, t < 605);
                Assert.That(Math.Abs(s - last), Is.LessThanOrEqualTo(LineCentre.EaseMs * 0.1 + 1e-6));
                last = s;
                if (Math.Abs(t - 604.5) < 0.01) Assert.That(s, Is.EqualTo(LineCentre.MaxM).Within(1e-6));
            }
            Assert.That(last, Is.Zero.Within(1e-9));
            c.Load(5);
            Assert.That(c.LearntM, Is.EqualTo(LineCentre.MaxM), "a silly kept value");
        }
    }
}
