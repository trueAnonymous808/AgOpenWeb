// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    /// <summary>
    /// The motor tuner with the module's own drive (AutosteerPID.ino: Kp x error + minimum PWM, 25 ms) in the loop. A
    /// minimum PWM bigger than the motor needs makes the wheels hunt whatever the Kp: it is lowered then, not the Kp alone.
    /// </summary>
    public class MotorMinPwmTests
    {
        private sealed class Motor
        {
            public double DegSPerPwm, StartsAt, Late;
        }

        private static readonly Motor Keya = new Motor { DegSPerPwm = 0.094, StartsAt = 0, Late = 0.3 };   // speed controlled: turns at once
        private static readonly Motor Brushed = new Motor { DegSPerPwm = 0.12, StartsAt = 30, Late = 0.2 };

        private static double Drive(double error, int kp, int min, int high)
        {
            double a = Math.Abs(error);
            int low = (int)(min * 1.2);
            int most = a < 3 ? (int)(a * ((high - low) / 3.0) + low) : high;
            int d = (int)(kp * a);
            if (d > 0) d += min;
            return Math.Sign(error) * Math.Min(d, most);
        }

        // 70 s on the line; how far the wheels are from the angle asked for (rms, degrees)
        private static double Work(MotorTune tune, Motor m, int kp, int min, int seed)
        {
            var rnd = new Random(seed);
            const double dt = 0.025;
            double wheel = 0, shake = 0, tremble = 0, asked = 0, sum = 0;
            int n = 0;
            var late = new Queue<double>();
            for (int i = 0; i < (int)Math.Round(m.Late / dt); i++) late.Enqueue(0);
            for (int i = 0; i < 2800; i++)
            {
                double t = i * dt;
                if (i % 4 == 0)
                {
                    tremble += -tremble * 0.15 + (rnd.NextDouble() - 0.5) * 0.5;
                    asked = 1.2 * Math.Sin(t * 0.25) + tremble;
                }
                shake += -shake * 3 * dt + (rnd.NextDouble() - 0.5) * 0.12;
                double read = wheel + (rnd.NextDouble() - 0.5) * 0.04;
                late.Enqueue(Drive(asked - read, kp, min, 180));
                double d = late.Dequeue(), a = Math.Abs(d);
                double rate = a > m.StartsAt ? Math.Sign(d) * m.DegSPerPwm * (a - m.StartsAt * 0.5) : 0;
                wheel += (Math.Max(-25, Math.Min(25, rate)) + shake * 1.5) * dt;
                if (i % 4 != 0) continue;
                tune.AddSample(seed * 1000 + t, asked, read, 8, true);
                if (t > 5) { sum += (asked - read) * (asked - read); n++; }
            }
            return Math.Sqrt(sum / n);
        }

        private static double Settle(Motor m, ref int kp, ref int min, out int lastChange)
        {
            var tune = new MotorTune();
            lastChange = 0;
            for (int r = 1; r <= 40; r++)
            {
                Work(tune, m, kp, min, r);
                tune.Recommend(kp, min, out int newKp, out int newMin, 180);
                if (newKp != kp || newMin != min) { lastChange = r; tune.Reset(); }
                kp = newKp;
                min = newMin;
            }
            double sum = 0;
            for (int k = 0; k < 6; k++) sum += Work(new MotorTune(), m, kp, min, 900 + k);
            return sum / 6;
        }

        [TestCase(35, 15)]
        [TestCase(12, 15)]
        [TestCase(50, 25)]
        public void AMotorThatTurnsAtOnce_LosesTheMinimumPwmThatMakesItHunt(int kp, int min)
        {
            int startMin = min, startKp = kp;
            double rms = Settle(Keya, ref kp, ref min, out int lastChange);
            Assert.That(min, Is.LessThan(startMin));
            Assert.That(kp, Is.GreaterThanOrEqualTo(startKp / 3.0), "within the automatic's limits");
            Assert.That(rms, Is.LessThan(0.35), "Kp " + kp + ", minimum PWM " + min);
            Assert.That(lastChange, Is.LessThan(25), "settles");
        }

        [Test]
        public void AMotorThatNeedsAPush_KeepsTheMinimumPwmItStartsWith()
        {
            int kp = 12, min = 15;
            double rms = Settle(Brushed, ref kp, ref min, out int lastChange);
            Assert.That(min, Is.EqualTo(25));
            Assert.That(rms, Is.LessThan(0.35));
            Assert.That(lastChange, Is.LessThan(25), "not up and down for ever");
        }

        private static double Wanted(double t) => ((int)(t / 5)) % 2 == 0 ? 3 : -3;

        private static void Feed(MotorTune tune, Func<double, double> reported)
        {
            tune.Reset();
            for (double t = 0; t < 60; t += 0.1) tune.AddSample(t, Wanted(t), reported(t), 6, true);
        }

        [Test]
        public void TheMinimumPwm_NeverGoesBackToWhereTheMotorStoppedShort()
        {
            var tune = new MotorTune();
            Feed(tune, t => Wanted(t - 0.2) * (2.0 / 3));
            Assert.That(tune.Recommend(5, 20, out _, out int min), Is.EqualTo(TuneVerdict.DeadBand));
            Assert.That(min, Is.EqualTo(25));
            Feed(tune, t => Wanted(t) + 0.8 * Math.Sin(2 * Math.PI * 1.5 * t));
            Assert.That(tune.Recommend(5, 25, out int kp, out min), Is.EqualTo(TuneVerdict.Oscillates));
            Assert.That(min, Is.EqualTo(25));
            Assert.That(kp, Is.EqualTo(4));
            tune.ForgetKpLimit();   // another tractor
            tune.Recommend(5, 25, out kp, out min);
            Assert.That(min, Is.EqualTo(20));
            Assert.That(kp, Is.EqualTo(5));
        }

        [Test]
        public void TheFastTuner_LowersTheMinimumPwmToo_ButNotWhereTheSlowOneSawTheMotorStopShort()
        {
            var slow = new MotorTune();
            var fast = new MotorTune(slow);
            Feed(fast, t => Wanted(t) + 0.8 * Math.Sin(2 * Math.PI * 1.5 * t));
            Assert.That(fast.Recommend(10, 25, out int kp, out int min), Is.EqualTo(TuneVerdict.Oscillates));
            Assert.That(min, Is.EqualTo(20));
            Assert.That(kp, Is.EqualTo(10));

            Feed(slow, t => Wanted(t - 0.2) * (2.0 / 3));
            Assert.That(slow.Recommend(5, 20, out _, out min), Is.EqualTo(TuneVerdict.DeadBand));
            Assert.That(min, Is.EqualTo(25));
            Assert.That(fast.Recommend(10, 25, out kp, out min), Is.EqualTo(TuneVerdict.Oscillates));
            Assert.That(min, Is.EqualTo(25), "the same motor");
            Assert.That(kp, Is.EqualTo(8));
        }
    }
}
