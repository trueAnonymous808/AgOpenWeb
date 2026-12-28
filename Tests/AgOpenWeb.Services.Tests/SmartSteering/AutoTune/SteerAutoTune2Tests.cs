// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    public class SteerAutoTune2Tests
    {
        // ---- roll zero ----

        // passes 6 m apart, driven north and south in turn over gently rolling ground; the sensor's zero is 0.6° off
        private static RollZeroTune Field(double zeroError)
        {
            var tune = new RollZeroTune();
            for (int pass = 0; pass < 20; pass++)
            {
                double east = pass * 6;
                bool north = pass % 2 == 0;
                double heading = north ? 0 : Math.PI;
                tune.AddSample(0, 0, 0, 0, false);   // a turn between the passes
                for (double s = 0; s <= 200; s += 0.5)
                {
                    double y = north ? s : 200 - s;
                    double slope = 3 * Math.Sin(east / 200 + y / 300);    // the ground's roll for a tractor heading north
                    double roll = (north ? slope : -slope) + zeroError;
                    tune.AddSample(east, y, heading, roll, true);
                }
            }
            return tune;
        }

        [Test]
        public void RollZero_TheErrorComesOutOfPassesBothWays()
        {
            RollZeroTune tune = Field(0.6);
            Assert.That(tune.Recommend(0, out double zero), Is.EqualTo(TuneVerdict.RollZeroOff));
            Assert.That(zero, Is.EqualTo(0.6).Within(0.1));
        }

        [Test]
        public void RollZero_ARightZeroIsLeftAlone()
        {
            RollZeroTune tune = Field(0);
            Assert.That(tune.Recommend(0.3, out double zero), Is.EqualTo(TuneVerdict.Good));
            Assert.That(zero, Is.EqualTo(0.3));
        }

        [Test]
        public void RollZero_OneWayOnlyTellsNothing()
        {
            var tune = new RollZeroTune();
            for (double s = 0; s <= 400; s += 0.5) tune.AddSample(0, s, 0, 2.0, true);
            Assert.That(tune.Recommend(0, out _), Is.EqualTo(TuneVerdict.Collecting));
        }

        // uneven ground: every pass leans a little its own way (furrows, tramlines), as on the Dec 2026 recordings
        private static RollZeroTune Uneven(double zeroError, int passes, int seed, RollZeroTune tune = null, double fromEast = 0, double rough = 0.35)
        {
            tune = tune ?? new RollZeroTune();
            var rnd = new Random(seed);
            for (int pass = 0; pass < passes; pass++)
            {
                double east = fromEast + pass * 6, lean = 0;
                bool north = pass % 2 == 0;
                tune.AddSample(0, 0, 0, 0, false);
                for (double s = 0; s <= 200; s += 0.5)
                {
                    lean += -lean * 0.01 + (rnd.NextDouble() - 0.5) * rough;   // a lean that lasts for some 50 m
                    tune.AddSample(east, north ? s : 200 - s, north ? 0 : Math.PI, lean + zeroError, true);
                }
            }
            return tune;
        }

        [Test]
        public void RollZero_UnevenGroundDoesNotMoveARightZero()
        {
            int moved = 0;
            for (int seed = 1; seed <= 20; seed++)
                foreach (int passes in new[] { 3, 5, 8, 12, 20, 40 })
                    if (Uneven(0, passes, seed).Recommend(0, out double zero) == TuneVerdict.RollZeroOff)
                    {
                        moved++;
                        Assert.That(Math.Abs(zero), Is.LessThan(0.5));
                    }
            Assert.That(moved, Is.LessThanOrEqualTo(3), "of 120 judgements");
        }

        [Test]
        public void RollZero_ABigErrorIsFoundSooner()
        {
            int found = 0;
            for (int seed = 1; seed <= 20; seed++)
                if (Uneven(1.5, 8, seed).Recommend(0, out double zero) == TuneVerdict.RollZeroOff && Math.Abs(zero - 1.5) < 0.5) found++;
            Assert.That(found, Is.GreaterThanOrEqualTo(15), "of 20 fields, after 8 passes");
        }

        [Test]
        public void RollZero_AChangedZeroKeepsWhatWasCollected()
        {
            var tune = new RollZeroTune();
            tune.ZeroIs(1);
            Uneven(0.8, 40, 3, tune);
            Assert.That(tune.Recommend(1, out double zero), Is.EqualTo(TuneVerdict.RollZeroOff));
            Assert.That(zero, Is.EqualTo(1.8).Within(0.3));
            // applied: not asked for a second time, before the next sample or after it
            Assert.That(tune.Recommend(zero, out _), Is.EqualTo(TuneVerdict.Good));
            tune.ZeroIs(zero);
            Assert.That(tune.Recommend(zero, out _), Is.EqualTo(TuneVerdict.Good));
            // put back by hand: wrong again, known at once
            tune.ZeroIs(1);
            Assert.That(tune.Recommend(1, out double again), Is.EqualTo(TuneVerdict.RollZeroOff));
            Assert.That(again, Is.EqualTo(zero).Within(0.02));
        }

        // what so many zeros end up as after as many passes of uneven ground: how far off (rms, degrees), how many moved at all
        private static (double Rms, int Moved) After(double zeroError, int passes, bool turned, double rough = 0.35)
        {
            double sum = 0;
            int moved = 0, n = 40;
            for (int seed = 1; seed <= n; seed++)
            {
                var tune = new RollZeroTune { TurnedZero = turned ? 0 : null };
                tune.ZeroIs(0);
                double zero = 0;
                for (int done = 0; done < passes; done += 4)
                {
                    Uneven(zeroError - zero, 4, seed * 100 + done, tune, done * 6, rough);
                    if (tune.Recommend(zero, out double next) == TuneVerdict.RollZeroOff) moved++;
                    tune.ZeroIs(zero = next);
                }
                sum += (zero - zeroError) * (zero - zeroError) / n;
            }
            return (Math.Sqrt(sum), moved);
        }

        [Test]
        public void RollZero_OneMeasuredByTurningRoundIsTrustedMore()
        {
            var (any, anyMoved) = After(0, 24, false, 1.2);   // (very uneven: there even a right zero is taken for a wrong one)
            var (turned, turnedMoved) = After(0, 24, true, 1.2);
            Assert.That(turnedMoved, Is.LessThan(anyMoved), "a right zero is moved more seldom");
            Assert.That(turned, Is.LessThan(any));
            // the box pushed over since: still found
            Assert.That(After(1, 40, true).Rms, Is.LessThan(0.35));
        }

        [Test]
        public void RollZero_GoesBackWhenTheNextKilometresSayOtherwise()
        {
            // two passes on ground that leans 1.2 degrees to the same side of the tractor both ways, then a field that does not
            var tune = new RollZeroTune();
            tune.ZeroIs(0);
            Uneven(1.2, 4, 5, tune);
            Assert.That(tune.Recommend(0, out double first), Is.EqualTo(TuneVerdict.RollZeroOff));
            Assert.That(first, Is.GreaterThan(0.6));
            tune.ZeroIs(first / 2);   // (it goes there bit by bit: not somebody else's zero)
            tune.ZeroIs(first);
            Uneven(-first, 40, 6, tune, 60);
            Assert.That(tune.Recommend(first, out double then), Is.EqualTo(TuneVerdict.RollZeroOff));
            Assert.That(Math.Abs(then), Is.LessThan(0.2));
        }

        [TestCase(0.3, 0.3, 0.4, 0, 0.2)]     // little and unsure: left nearly where it is
        [TestCase(1.2, 0.3, 0.4, 0.9, 1.2)]   // much: most of it, never more than was measured
        [TestCase(1.2, 0.3, 0.1, 0.8, 1.2)]
        [TestCase(0.6, 0.3, 0.1, 0, 0.3)]     // a trusted zero against a middling error
        [TestCase(40, 0.05, 0.4, 39, 40)]     // (no zero explains it: no NaN)
        public void RollZero_WhatWasMeasuredIsWeighed(double measured, double unsure, double wrongShare, double from, double to)
        {
            Assert.That(RollZeroTune.Likeliest(measured, unsure, wrongShare), Is.InRange(from, to));
            Assert.That(RollZeroTune.Likeliest(-measured, unsure, wrongShare), Is.InRange(-to, -from));
        }

        // ---- acquire ----

        // comes onto the line from 60 cm off, again and again: closing over 'approachM', then 'overshootM' past it
        private static AcquireTune Approaches(double approachM, double overshootM)
        {
            var tune = new AcquireTune();
            double s = 0;
            for (int i = 0; i < 6; i++)
            {
                for (double d = 0; d < 5; d += 0.5, s += 0.5) tune.AddSample(0, s, 0.6, true);
                for (double d = 0; d < approachM; d += 0.5, s += 0.5) tune.AddSample(0, s, 0.4 * (1 - d / approachM), true);
                for (double d = 0; d < 10; d += 0.5, s += 0.5) tune.AddSample(0, s, -overshootM * Math.Sin(Math.PI * d / 10), true);
                for (double d = 0; d < 20; d += 0.5, s += 0.5) tune.AddSample(0, s, 0, true);
            }
            return tune;
        }

        [Test]
        public void Acquire_ShootingPastWantsABiggerFactor()
        {
            AcquireTune tune = Approaches(10, 0.15);
            Assert.That(tune.Recommend(0.75, 0.2, 3, out double factor), Is.EqualTo(TuneVerdict.AcquireOvershoots));
            Assert.That(factor, Is.EqualTo(0.8).Within(1e-9));
        }

        [Test]
        public void Acquire_CreepingOnWantsASmallerFactor()
        {
            AcquireTune tune = Approaches(40, 0);
            Assert.That(tune.Recommend(0.75, 0.2, 3, out double factor), Is.EqualTo(TuneVerdict.AcquireSlow));
            Assert.That(factor, Is.EqualTo(0.7).Within(1e-9));
        }

        [Test]
        public void Acquire_ACleanApproachIsLeftAlone()
        {
            AcquireTune tune = Approaches(12, 0.01);
            Assert.That(tune.Recommend(0.75, 0.2, 3, out _), Is.EqualTo(TuneVerdict.Good));
        }

        // ---- integral ----

        private static IntegralTune Straight(Func<double, double> off)
        {
            var tune = new IntegralTune();
            for (double s = 0; s < 250; s += 0.15) tune.AddSample(0, s, off(s), true);
            return tune;
        }

        [Test]
        public void Integral_StayingToOneSideWantsMore()
        {
            IntegralTune tune = Straight(s => 0.04 + 0.005 * Math.Sin(s));
            Assert.That(tune.Recommend(0, 0, 1, out double gain), Is.EqualTo(TuneVerdict.StaysToOneSide));
            Assert.That(gain, Is.EqualTo(0.1).Within(1e-9));
            tune.Recommend(0.2, 0, 1, out gain);
            Assert.That(gain, Is.EqualTo(0.25).Within(1e-9));
        }

        [Test]
        public void Integral_ASlowWaveWantsLess()
        {
            IntegralTune tune = Straight(s => 0.05 * Math.Sin(2 * Math.PI * s / 40));
            Assert.That(tune.Recommend(0.3, 0, 1, out double gain), Is.EqualTo(TuneVerdict.IntegralWaves));
            Assert.That(gain, Is.EqualTo(0.24).Within(1e-9));
        }

        [Test]
        public void Integral_ATightLineIsLeftAlone()
        {
            IntegralTune tune = Straight(s => 0.005 * Math.Sin(s));
            Assert.That(tune.Recommend(0.3, 0, 1, out _), Is.EqualTo(TuneVerdict.Good));
        }

        // ---- U-turn ----

        private static UTurnTune Turns(Func<double, double> after, int count = 5)
        {
            var tune = new UTurnTune();
            double s = 0;
            for (int i = 0; i < count; i++)
            {
                for (int k = 0; k < 10; k++) tune.AddSample(0, s, 0, true, false);
                for (double d = 0; d <= 25; d += 0.5) tune.AddSample(0, s += 0.5, after(d), false, true);
            }
            return tune;
        }

        [Test]
        public void UTurn_ShootingAcrossWantsLessCompensation()
        {
            UTurnTune tune = Turns(d => 0.1 - 0.25 * Math.Sin(Math.PI * Math.Min(d, 20) / 20));
            Assert.That(tune.Recommend(1.0, 0.2, 2, out double comp), Is.EqualTo(TuneVerdict.TurnOvershoots));
            Assert.That(comp, Is.EqualTo(0.9).Within(1e-9));
        }

        [Test]
        public void UTurn_EndingWideWantsMore()
        {
            UTurnTune tune = Turns(d => 0.3 * Math.Exp(-d / 15));
            Assert.That(tune.Recommend(1.0, 0.2, 2, out double comp), Is.EqualTo(TuneVerdict.TurnEndsWide));
            Assert.That(comp, Is.EqualTo(1.1).Within(1e-9));
        }

        [Test]
        public void UTurn_NeedsSeveralTurns()
        {
            UTurnTune tune = Turns(d => 0.3 * Math.Exp(-d / 15), 3);
            Assert.That(tune.Recommend(1.0, 0.2, 2, out _), Is.EqualTo(TuneVerdict.Collecting));
        }

        [Test]
        public void UTurn_ATurnWithBadDataIsNotCounted()
        {
            var tune = new UTurnTune();
            double s = 0;
            // a turn with one fix of bad data in it, then a clean watch after it
            for (int k = 0; k < 10; k++) tune.AddSample(0, s, 0, true, false, k != 5);
            for (double d = 0; d <= 25; d += 0.5) tune.AddSample(0, s += 0.5, 0.3, false, true, true);
            Assert.That(tune.Turns, Is.EqualTo(0));
            // a clean turn after it is counted
            for (int k = 0; k < 10; k++) tune.AddSample(0, s, 0, true, false, true);
            for (double d = 0; d <= 25; d += 0.5) tune.AddSample(0, s += 0.5, 0.3, false, true, true);
            Assert.That(tune.Turns, Is.EqualTo(1));
            // bad data in the watch after the turn: not counted
            for (int k = 0; k < 10; k++) tune.AddSample(0, s, 0, true, false, true);
            double n = 0;
            for (double d = 0; d <= 25; d += 0.5) tune.AddSample(0, s += 0.5, 0.3, false, true, n++ != 10);
            Assert.That(tune.Turns, Is.EqualTo(1));
        }

        [Test]
        public void Acquire_ApproachesCutShort_DoNotCrowdOutTheWholeOnes()
        {
            var tune = new AcquireTune();
            double s = 0;
            // comes on, and autosteer is let go right after: nothing to say of the overshoot
            for (int i = 0; i < 15; i++)
            {
                for (double d = 0; d < 5; d += 0.5, s += 0.5) tune.AddSample(0, s, 0.6, true);
                for (double d = 0; d < 40; d += 0.5, s += 0.5) tune.AddSample(0, s, 0.4 * (1 - d / 40), true);
                for (double d = 0; d < 3; d += 0.5, s += 0.5) tune.AddSample(0, s, 0, true);
                tune.AddSample(0, s, 0, false);
            }
            Assert.That(tune.Events, Is.Zero);
            for (int i = 0; i < 6; i++)
            {
                for (double d = 0; d < 5; d += 0.5, s += 0.5) tune.AddSample(0, s, 0.6, true);
                for (double d = 0; d < 10; d += 0.5, s += 0.5) tune.AddSample(0, s, 0.4 * (1 - d / 10), true);
                for (double d = 0; d < 25; d += 0.5, s += 0.5) tune.AddSample(0, s, 0, true);
            }
            tune.Measure(out _, out double distance, out int events);
            Assert.That(events, Is.EqualTo(6));
            Assert.That(distance, Is.LessThan(15), "the whole approaches' own distances");
        }
    }
}
