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
    public class FixStepSmootherTests
    {
        private const double Dt = 0.1;
        private const double V = 2.0;

        // Feeds 10 fixes of quality 2 moving north, returns the time and north position of the last one.
        private static void Warmup(FixStepSmoother s, out double t, out double n, out double outE)
        {
            t = 0; n = 0; outE = 0;
            for (int i = 0; i < 10; i++)
            {
                s.Step(t, 2, false, 0, n, V, 0, out outE, out double outN);
                t += Dt; n += V * Dt;
            }
        }

        [Test]
        public void QualityChangeStepDoesNotReachOutput()
        {
            var s = new FixStepSmoother();
            Warmup(s, out double t, out double n, out double before);
            s.Step(t, 4, true, 0.10, n, V, 0, out double e, out double nn);
            Assert.That(System.Math.Abs(e - before), Is.LessThan(0.005));
            Assert.That(s.OffsetM, Is.EqualTo(0.10).Within(0.02));
        }

        [Test]
        public void OffsetDecaysAtLeastTwoCmPerSecondOnFix()
        {
            var s = new FixStepSmoother();
            Warmup(s, out double t, out double n, out double _);
            s.Step(t, 4, true, 0.10, n, V, 0, out double e, out double nn);
            double start = s.OffsetM;
            for (int i = 0; i < 10; i++)
            {
                t += Dt; n += V * Dt;
                s.Step(t, 4, true, 0.10, n, V, 0, out e, out nn);
            }
            Assert.That(s.OffsetM, Is.LessThanOrEqualTo(start - 0.02 + 1e-6));
            for (int i = 0; i < 100; i++)
            {
                t += Dt; n += V * Dt;
                s.Step(t, 4, true, 0.10, n, V, 0, out e, out nn);
            }
            Assert.That(s.OffsetM, Is.LessThan(0.001));
        }

        [Test]
        public void LargeOffsetDecaysByFifthPerSecond()
        {
            var s = new FixStepSmoother();
            Warmup(s, out double t, out double n, out double _);
            s.Step(t, 4, true, 0.5, n, V, 0, out double e, out double nn);
            double start = s.OffsetM;
            for (int i = 0; i < 10; i++)
            {
                t += Dt; n += V * Dt;
                s.Step(t, 4, true, 0.5, n, V, 0, out e, out nn);
            }
            Assert.That(s.OffsetM, Is.LessThanOrEqualTo(0.41));
            Assert.That(start, Is.EqualTo(0.5).Within(0.02));
        }

        [Test]
        public void OffsetHeldWhileNotFixed()
        {
            var s = new FixStepSmoother();
            Warmup(s, out double t, out double n, out double _);
            // change 2 -> 4 first, then 4 -> 2 with a step
            s.Step(t, 4, true, 0, n, V, 0, out double e, out double nn);
            t += Dt; n += V * Dt;
            s.Step(t, 2, false, 0.10, n, V, 0, out e, out nn);
            double held = s.OffsetM;
            Assert.That(held, Is.GreaterThan(0.05));
            for (int i = 0; i < 50; i++)
            {
                t += Dt; n += V * Dt;
                s.Step(t, 2, false, 0.10, n, V, 0, out e, out nn);
            }
            Assert.That(s.OffsetM, Is.EqualTo(held).Within(1e-9));
        }

        [Test]
        public void StepOverOneMetreTakenAtOnce()
        {
            var s = new FixStepSmoother();
            Warmup(s, out double t, out double n, out double _);
            s.Step(t, 4, true, 1.5, n, V, 0, out double e, out double nn);
            Assert.That(s.OffsetM, Is.EqualTo(0));
            Assert.That(s.TookJumpAtOnce, Is.True);
            Assert.That(e, Is.EqualTo(1.5).Within(1e-9));
            t += Dt; n += V * Dt;
            s.Step(t, 4, true, 1.5, n, V, 0, out e, out nn);
            Assert.That(s.TookJumpAtOnce, Is.False);
        }

        [Test]
        public void StandingStillStepGoesToOffset()
        {
            var s = new FixStepSmoother();
            double t = 0, e = 0, n;
            for (int i = 0; i < 10; i++) { s.Step(t, 2, false, 0, 0, 0, 0, out e, out n); t += Dt; }
            double before = e;
            s.Step(t, 4, true, 0.08, 0, 0, 0, out e, out n);
            Assert.That(System.Math.Abs(e - before), Is.LessThan(0.005));
        }

        [Test]
        public void ResetClearsOffset()
        {
            var s = new FixStepSmoother();
            Warmup(s, out double t, out double n, out double _);
            s.Step(t, 4, true, 0.10, n, V, 0, out double e, out double nn);
            Assert.That(s.OffsetM, Is.GreaterThan(0.05));
            s.Reset();
            Assert.That(s.OffsetM, Is.EqualTo(0));
            t += Dt; n += V * Dt;
            s.Step(t, 4, true, 55.0, 77.0, V, 0, out e, out nn);
            Assert.That(e, Is.EqualTo(55.0).Within(1e-9));
            Assert.That(nn, Is.EqualTo(77.0).Within(1e-9));
        }
    }
}
