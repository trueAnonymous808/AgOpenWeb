// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    [TestFixture]
    public class WeaveWatchTests
    {
        private static void Run(WeaveWatch w, double from, double to, Func<double, double> angle, bool holding = true)
        {
            for (double t = from; t < to; t += 0.1) w.Step(t, angle(t), holding);
        }

        [Test]
        public void ASwingingAngle_IsCalmedWithinSeconds_AndLetGoSlowly()
        {
            var w = new WeaveWatch();
            Run(w, 0, 20, t => Math.Sin(t * 2));
            Assert.That(w.Calm, Is.EqualTo(1), "two degrees to and fro is steering, not weaving");
            Run(w, 20, 30, t => 6 * Math.Sin(t * 2.6));
            Assert.That(w.Calm, Is.GreaterThan(3));
            Run(w, 30, 50, t => 0.5 * Math.Sin(t * 2.6));
            Assert.That(w.Calm, Is.GreaterThan(2.5), "it would only begin again");
            Run(w, 50, 400, t => 0.5 * Math.Sin(t * 2.6));
            Assert.That(w.Calm, Is.LessThan(1.1));
        }

        [Test]
        public void OneCorrection_ASlowBend_AndATurn_AreNoWeave()
        {
            var w = new WeaveWatch();
            Run(w, 0, 20, t => t is > 5 and < 7 ? 12 : t is >= 7 and < 9 ? -8 : 0);
            Assert.That(w.Calm, Is.EqualTo(1), "a push, taken back");
            Run(w, 20, 100, t => 15 * Math.Sin(t * 0.3));
            Assert.That(w.Calm, Is.EqualTo(1), "a wave driven along");
            Run(w, 100, 130, t => 15 * Math.Sin(t * 2.6), holding: false);
            Assert.That(w.Calm, Is.EqualTo(1), "not on the line");
        }

        [Test]
        public void AfterAPause_AndForAnotherVehicle_ItStartsAfresh()
        {
            var w = new WeaveWatch();
            Run(w, 0, 10, t => 6 * Math.Sin(t * 2.6));
            double was = w.Calm;
            w.Step(60, -20, true);
            Assert.That(w.Calm, Is.EqualTo(was), "the pause itself says nothing");
            w.Forget();
            Assert.That(w.Calm, Is.EqualTo(1));
            Run(w, 100, 101, t => double.NaN);
            Assert.That(w.Calm, Is.EqualTo(1));
        }
    }
}
