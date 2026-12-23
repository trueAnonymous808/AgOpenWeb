// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    /// <summary>The dead zone goes by the sensor's noise, not by the wheels the motor turns.</summary>
    public class DeadZoneNoiseTests
    {
        private static DeadZoneTune Tune(double noise, double swing, double hz)
        {
            var tune = new DeadZoneTune();
            var rnd = new Random(5);
            for (int i = 0; i < 600; i++)
            {
                double t = i * 0.1;
                double n = Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
                tune.AddSample(t, 0, swing * Math.Sin(2 * Math.PI * hz * t) + noise * n, false, 8, true);
            }
            return tune;
        }

        [TestCase(0.5)]
        [TestCase(1.0)]
        [TestCase(1.4)]
        public void WheelsTurningUnderAHeldAngle_AreNotNoise(double hz)
        {
            DeadZoneTune tune = Tune(0.01, 0.3, hz);
            tune.Measure(out double noise, out _, out _, out _);
            Assert.That(noise, Is.LessThan(0.05));
            tune.Recommend(0.1, 5, 0.1, 5, 1, 10, out double zone, out _);
            Assert.That(zone, Is.EqualTo(0.1));
        }

        [TestCase(0.1)]
        [TestCase(0.2)]
        public void ANoisySensor_StillGetsItsZone(double sigma)
        {
            DeadZoneTune tune = Tune(sigma, 0, 1);
            tune.Measure(out double noise, out _, out _, out _);
            Assert.That(noise, Is.EqualTo(sigma).Within(sigma * 0.15));
            tune.Recommend(0.1, 5, 0.1, 5, 1, 10, out double zone, out _);
            Assert.That(zone, Is.EqualTo(2 * sigma).Within(0.051));
        }

        // a wanted angle held at 3 degrees, read with noise, plus an extra movement
        private static void Fill(DeadZoneTune tune, Func<double, double> extra, Func<double, bool> inZone)
        {
            var rnd = new Random(7);
            for (double t = 0; t < 60; t += 0.1)
            {
                double gauss = Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
                tune.AddSample(t, 3, 3 + 0.2 * gauss + extra(t), inZone(t), 6, true);
            }
        }

        [Test]
        public void ADelayThatFlickeredDoesNotComeBack()
        {
            var tune = new DeadZoneTune();
            Fill(tune, t => 0, t => ((int)t) % 2 == 0);
            tune.Recommend(0.6, 3, 0.1, 5, 1, 10, out _, out int delay);
            Assert.That(delay, Is.EqualTo(5));

            // then the motor hunts: one less is tried, but not the one that flickered
            tune.Reset();
            Fill(tune, t => ((int)(t / 0.3)) % 2 == 0 ? 0.5 : -0.5, t => false);
            Assert.That(tune.Recommend(0.6, 5, 0.1, 5, 1, 10, out _, out delay), Is.EqualTo(TuneVerdict.MotorHunts));
            Assert.That(delay, Is.EqualTo(4));
            Assert.That(tune.Recommend(0.6, 4, 0.1, 5, 1, 10, out _, out delay), Is.EqualTo(TuneVerdict.Good));

            // other steering values: tried again
            tune.ForgetDelayLimit();
            Assert.That(tune.Recommend(0.6, 4, 0.1, 5, 1, 10, out _, out delay), Is.EqualTo(TuneVerdict.MotorHunts));
        }
    }
}
