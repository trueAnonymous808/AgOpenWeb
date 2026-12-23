// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class KalmanBlendTests
    {
        private const double Dt = 0.1;

        // calm for long enough that the weight reaches 1
        private static EstimatorBlend FullWeight(ref double t)
        {
            var b = new EstimatorBlend();
            for (int i = 0; i < 200; i++, t += Dt) b.Update(t, 0.01, 0.2, true);
            Assert.That(b.Weight, Is.EqualTo(1).Within(1e-9));
            return b;
        }

        [Test]
        public void WeightNeverJumps()
        {
            double t = 0;
            var b = FullWeight(ref t);
            double prev = b.Weight;
            bool reachedZero = false;
            for (int i = 0; i < 100; i++, t += Dt)
            {
                double w = b.Update(t, 0.3, 0.0, true);
                Assert.That(prev - w, Is.LessThanOrEqualTo(EstimatorBlend.RatePerS * Dt + 1e-9));
                Assert.That(w, Is.GreaterThanOrEqualTo(0));
                prev = w;
                if (w == 0) reachedZero = true;
            }
            Assert.That(reachedZero, Is.True);
        }

        [Test]
        public void ComesBackOnlyAfterFiveCalmSeconds()
        {
            double t = 0;
            var b = FullWeight(ref t);
            for (int i = 0; i < 100; i++, t += Dt) b.Update(t, 0.3, 0.0, true);
            Assert.That(b.Weight, Is.EqualTo(0));

            double start = t;
            for (; t - start <= 4.9 + 1e-9; t += Dt) b.Update(t, 0.04, 0.5, true);
            Assert.That(b.Weight, Is.EqualTo(0), "not yet");
            for (; t - start <= 5.3; t += Dt) b.Update(t, 0.04, 0.5, true);
            Assert.That(b.Weight, Is.GreaterThan(0));
        }

        [Test]
        public void ADisturbanceRestartsTheCalmWait()
        {
            double t = 0;
            var b = FullWeight(ref t);
            for (int i = 0; i < 100; i++, t += Dt) b.Update(t, 0.3, 0.0, true);
            double start = t;
            for (; t - start < 3; t += Dt) b.Update(t, 0.04, 0.5, true);
            b.Update(t, 0.08, 0.5, true);   // not calm (above 0.05 m)
            t += Dt;
            start = t;
            for (; t - start < 4.5; t += Dt) b.Update(t, 0.04, 0.5, true);
            Assert.That(b.Weight, Is.EqualTo(0));
        }

        [Test]
        public void NotReadyMeansZero()
        {
            double t = 0;
            var b = FullWeight(ref t);
            Assert.That(b.Update(t, 0.0, 0.0, false), Is.EqualTo(0));
            Assert.That(b.Weight, Is.EqualTo(0));
        }

        [Test]
        public void HeadingDisagreementAlsoDropsIt()
        {
            double t = 0;
            var b = FullWeight(ref t);
            for (int i = 0; i < 50; i++, t += Dt) b.Update(t, 0.01, 2.5, true);
            Assert.That(b.Weight, Is.EqualTo(0));
        }
    }
}
