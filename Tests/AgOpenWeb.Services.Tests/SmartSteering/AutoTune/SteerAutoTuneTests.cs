// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    public class SteerAutoTuneTests
    {
        // the wanted angle: held steps of 5 s, alternating +3° / -3°
        private static double Wanted(double t) => ((int)(t / 5)) % 2 == 0 ? 3 : -3;

        private static MotorTune Motor(Func<double, double> reported)
        {
            var tune = new MotorTune();
            for (double t = 0; t < 60; t += 0.1) tune.AddSample(t, Wanted(t), reported(t), 6, true);
            return tune;
        }

        [Test]
        public void Motor_AWellTunedMotorIsLeftAlone()
        {
            // follows within a fifth of a second
            MotorTune tune = Motor(t => Wanted(t - 0.2));
            Assert.That(tune.Recommend(15, 25, out int kp, out int pwm), Is.EqualTo(TuneVerdict.Good));
            Assert.That(kp, Is.EqualTo(15));
            Assert.That(pwm, Is.EqualTo(25));
        }

        [Test]
        public void Motor_SwingingRoundTheTargetLowersTheGain()
        {
            MotorTune tune = Motor(t => Wanted(t) + 0.8 * Math.Sin(2 * Math.PI * 1.5 * t));
            Assert.That(tune.Recommend(60, 25, out int kp, out int pwm), Is.EqualTo(TuneVerdict.Oscillates));
            Assert.That(kp, Is.EqualTo(51));
            Assert.That(pwm, Is.EqualTo(25));
        }

        [Test]
        public void Motor_StoppingShortRaisesTheMinimumPwm()
        {
            MotorTune tune = Motor(t => Wanted(t - 0.2) * (2.0 / 3));   // stops a degree short
            Assert.That(tune.Recommend(15, 25, out int kp, out int pwm), Is.EqualTo(TuneVerdict.DeadBand));
            Assert.That(pwm, Is.EqualTo(30));
            Assert.That(kp, Is.EqualTo(15));
        }

        [Test]
        public void Motor_FollowingLateRaisesTheGain()
        {
            MotorTune tune = Motor(t => Wanted(t - 1.0));
            Assert.That(tune.Recommend(20, 25, out int kp, out int pwm), Is.EqualTo(TuneVerdict.Slow));
            Assert.That(kp, Is.EqualTo(23));
        }

        // the real loop: the wheels turn by gain x error, late seconds after it, on ground that shakes them; the angle asked
        // for trembles a little all the time, as the guidance answers every centimetre
        private static MotorTune Loop(double gain, double late, double shakeDeg, int seed)
        {
            var tune = new MotorTune();
            var rnd = new Random(seed);
            const double dt = 0.01;
            double wheel = 0, shake = 0, tremble = 0, asked = 0;
            var error = new System.Collections.Generic.Queue<double>();
            for (int i = 0; i < (int)Math.Round(late / dt); i++) error.Enqueue(0);
            for (int i = 0; i < 6000; i++)
            {
                double t = i * dt;
                if (i % 10 == 0)
                {
                    tremble += -tremble * 0.25 + (rnd.NextDouble() - 0.5) * 0.7;
                    asked = 0.5 * Math.Sin(t * 0.2) + tremble;
                }
                shake += -shake * 3 * dt + (rnd.NextDouble() - 0.5) * shakeDeg * 0.3;
                error.Enqueue(asked - wheel);
                double rate = gain * error.Dequeue();
                wheel += (Math.Max(-15, Math.Min(15, rate)) + shake * 10) * dt;
                if (i % 10 == 0) tune.AddSample(t, asked, wheel, 8, true);
            }
            return tune;
        }

        [Test]
        public void Motor_RoughGroundIsNotTakenForTheMotorSwinging()
        {
            int looksSwinging = 0;
            for (int seed = 1; seed <= 20; seed++)
            {
                MotorTune tune = Loop(2.7, 0.2, 0.25, seed);
                tune.Measure(out _, out double perS, out double rms, out _, out _);
                if (perS > MotorTune.SwingPerS && rms > MotorTune.SwingRmsDeg) looksSwinging++;
                Assert.That(tune.LoopGain(), Is.EqualTo(0.54).Within(0.2), "seed " + seed);
                Assert.That(tune.Recommend(35, 15, out int kp, out _), Is.Not.EqualTo(TuneVerdict.Oscillates), "seed " + seed);
                Assert.That(kp, Is.GreaterThanOrEqualTo(35));
            }
            Assert.That(looksSwinging, Is.GreaterThan(5), "the case is worth testing only when the wheels do go to and fro");
        }

        [Test]
        public void Motor_ALoopThatReallySwingsIsWeakened()
        {
            foreach (double late in new[] { 0.15, 0.25, 0.4 })
                for (int seed = 1; seed <= 5; seed++)
                {
                    MotorTune tune = Loop(1.6 / late, late, 0.1, seed);
                    Assert.That(tune.Recommend(40, 15, out int kp, out _), Is.EqualTo(TuneVerdict.Oscillates), "late " + late + " seed " + seed + " loop " + tune.LoopGain());
                    Assert.That(kp, Is.EqualTo(34));
                }
        }

        [Test]
        public void Motor_AWeakLoopIsStrengthened_UntilItIsEnough()
        {
            MotorTune weak = Loop(1.2, 0.2, 0.2, 3);
            Assert.That(weak.Recommend(12, 15, out int kp, out _), Is.EqualTo(TuneVerdict.Slow), "loop " + weak.LoopGain());
            Assert.That(kp, Is.EqualTo(14));
            MotorTune enough = Loop(2.6, 0.2, 0.2, 3);
            Assert.That(enough.Recommend(30, 15, out kp, out _), Is.EqualTo(TuneVerdict.Good), "loop " + enough.LoopGain());
        }

        // weaving to and fro over the line: no angle is ever held, and the line is lost again and again
        private static MotorTune Weaving(double gain, double late)
        {
            var tune = new MotorTune();
            const double dt = 0.01;
            double wheel = 0;
            var error = new System.Collections.Generic.Queue<double>();
            for (int i = 0; i < (int)Math.Round(late / dt); i++) error.Enqueue(0);
            for (int i = 0; i < 6000; i++)
            {
                double t = i * dt, asked = 4 * Math.Sin(t * 2 * Math.PI / 7);
                error.Enqueue(asked - wheel);
                wheel += Math.Clamp(gain * error.Dequeue(), -15, 15) * dt;
                if (i % 10 == 0) { tune.AddSample(t, asked, wheel, 18, false); tune.AddSteered(t, asked, wheel); }
            }
            return tune;
        }

        [Test]
        public void Motor_TooWeakToHoldTheLine_IsStrengthenedThoughNoAngleIsHeld()
        {
            MotorTune weak = Weaving(0.7, 0.35);
            Assert.That(weak.Recommend(15, 15, out _, out _), Is.EqualTo(TuneVerdict.Collecting));
            Assert.That(weak.RecommendWeak(15, out int kp), Is.EqualTo(TuneVerdict.Slow));
            Assert.That(kp, Is.EqualTo(21), "at most 1.4 times in one step");
            MotorTune nearly = Weaving(1.1, 0.35);
            Assert.That(nearly.RecommendWeak(30, out kp), Is.EqualTo(TuneVerdict.Slow));
            Assert.That(kp, Is.InRange(35, 40), "as much as it lacks");
        }

        [TestCase(1.3, 0.35)]
        [TestCase(2.3, 0.2)]
        [TestCase(3.0, 0.3)]
        [TestCase(7.6, 0.2)]
        public void Motor_StrongEnough_IsNotStrengthenedForWeaving(double gain, double late)
        {
            Assert.That(Weaving(gain, late).RecommendWeak(50, out int kp), Is.EqualTo(TuneVerdict.Collecting));
            Assert.That(kp, Is.EqualTo(50));
        }

        [Test]
        public void Motor_NothingWithoutSteering()
        {
            var tune = new MotorTune();
            for (double t = 0; t < 60; t += 0.1) tune.AddSample(t, Wanted(t), Wanted(t), 6, false);
            Assert.That(tune.Recommend(15, 25, out _, out _), Is.EqualTo(TuneVerdict.Collecting));
        }

        private static LookAheadTune Line(Func<double, double> offAt, double metres = 300)
        {
            var tune = new LookAheadTune();
            for (double s = 0; s < metres; s += 0.15) tune.AddSample(0, s, offAt(s), true);
            return tune;
        }

        [Test]
        public void LookAhead_AWeaveWantsALongerLookAhead()
        {
            LookAheadTune tune = Line(s => 0.05 * Math.Sin(2 * Math.PI * s / 10));
            Assert.That(tune.Recommend(4.0, 1, 7, out double hold), Is.EqualTo(TuneVerdict.Weaves));
            Assert.That(hold, Is.EqualTo(4.4).Within(1e-9));
        }

        [Test]
        public void LookAhead_ReturningSlowlyWantsAShorterOne()
        {
            // pushed off now and then (either side), coming back slowly and staying on the line
            LookAheadTune tune = Line(Kicks, 500);
            Assert.That(tune.Recommend(4.0, 1, 7, out double hold), Is.EqualTo(TuneVerdict.ReturnsSlowly));
            Assert.That(hold, Is.EqualTo(3.6).Within(1e-9));
        }

        // a slope: pulled 6 cm to one side on one pass and to the other on the way back - the window's mean is nothing, but
        // it is still the side-hill compensation's, not the look-ahead's
        [Test]
        public void LookAhead_APullThatTurnsWithThePassIsNotTheLookAheads()
        {
            var tune = new LookAheadTune();
            for (int pass = 0; pass < 4; pass++)
            {
                double side = pass % 2 == 0 ? 1 : -1;
                for (double s = 0; s < 90; s += 0.15) tune.AddSample(0, pass * 1000 + s, side * (0.06 + 0.005 * Math.Sin(s)), true);
                tune.AddSample(0, 0, 0, false);   // the U-turn
            }
            Assert.That(tune.PullShare(), Is.GreaterThan(0.9));
            Assert.That(tune.Recommend(4.0, 1, 7, out double hold), Is.EqualTo(TuneVerdict.Good));
            Assert.That(hold, Is.EqualTo(4.0));
        }

        // swinging across the line and back in long waves (a look-ahead far too short for a slow steering): a weave, though
        // it crosses the line only every 30 m
        [Test]
        public void LookAhead_LongWideWavesAreAWeave()
        {
            LookAheadTune tune = Line(s => 0.3 * Math.Sin(2 * Math.PI * s / 60));
            Assert.That(tune.Recommend(2.0, 1, 7, out double hold), Is.EqualTo(TuneVerdict.Weaves));
            Assert.That(hold, Is.EqualTo(2.5).Within(1e-9), "a wide weave: the bigger step");
        }

        // pushed off every 80 m (to either side), back over 25 m without going past
        internal static double Kicks(double s)
        {
            int[] sides = { 1, 1, -1, 1, -1, -1 };
            int k = (int)(s / 80);
            return 0.12 * sides[k % sides.Length] * Math.Exp(-(s - k * 80) / 25);
        }

        // a steady pull to one side (a slope) is the integral's and the side-hill compensation's: a look-ahead shortened
        // for it weaves in the end
        [Test]
        public void LookAhead_ASteadyOffsetIsNotTheLookAheads()
        {
            LookAheadTune tune = Line(s => 0.06 + 0.005 * Math.Sin(s));
            Assert.That(tune.Recommend(4.0, 1, 7, out double hold), Is.EqualTo(TuneVerdict.Good));
            Assert.That(hold, Is.EqualTo(4.0));
        }

        [Test]
        public void LookAhead_ATightLineIsLeftAlone()
        {
            LookAheadTune tune = Line(s => 0.008 * Math.Sin(2 * Math.PI * s / 10));
            Assert.That(tune.Recommend(4.0, 1, 7, out double hold), Is.EqualTo(TuneVerdict.Good));
            Assert.That(hold, Is.EqualTo(4.0));
        }

        [Test]
        public void LookAhead_StaysWithinTheLimits()
        {
            LookAheadTune tune = Line(s => 0.05 * Math.Sin(2 * Math.PI * s / 10));
            tune.Recommend(6.9, 1, 7, out double hold);
            Assert.That(hold, Is.EqualTo(7));
        }

        [Test]
        public void LookAhead_NeedsAHundredMetres()
        {
            LookAheadTune tune = Line(s => 0.05 * Math.Sin(2 * Math.PI * s / 10), 60);
            Assert.That(tune.Recommend(4.0, 1, 7, out _), Is.EqualTo(TuneVerdict.Collecting));
        }

        private static SideHillTune Slope(double needPerRoll, double rollAmplitude, double metres = 600)
        {
            var tune = new SideHillTune();
            for (double s = 0; s < metres; s += 0.15)
            {
                double roll = rollAmplitude * Math.Sin(s / 20);
                tune.AddSample(0, s, roll, needPerRoll * roll + 0.2, 0.01, true);
            }
            return tune;
        }

        [Test]
        public void SideHill_TheWheelAnglePerRollGivesTheCompensation()
        {
            // holding the line needs -0.3° of wheel per degree of roll: compensation 0.30
            SideHillTune tune = Slope(-0.3, 4);
            Assert.That(tune.Recommend(0, 0, 1, out double factor), Is.EqualTo(TuneVerdict.Recommend));
            Assert.That(factor, Is.EqualTo(0.3).Within(1e-9));
        }

        [Test]
        public void SideHill_AlreadyRightIsLeftAlone()
        {
            SideHillTune tune = Slope(-0.3, 4);
            Assert.That(tune.Recommend(0.3, 0, 1, out double factor), Is.EqualTo(TuneVerdict.Good));
        }

        [Test]
        public void SideHill_FlatGroundTellsNothing()
        {
            SideHillTune tune = Slope(-0.3, 0.5);   // hardly any roll: no slope to learn from
            Assert.That(tune.Recommend(0, 0, 1, out _), Is.EqualTo(TuneVerdict.Collecting));
        }

        [Test]
        public void SideHill_OnlyWhileHoldingTheLineStraight()
        {
            var tune = new SideHillTune();
            for (double s = 0; s < 600; s += 0.15)
                tune.AddSample(0, s, 4 * Math.Sin(s / 20), 1, 0.2, true);   // 20 cm off the line
            Assert.That(tune.Count, Is.EqualTo(0));
        }
    }
}
