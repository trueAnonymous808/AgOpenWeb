// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using NUnit.Framework;
using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class SteerDynamicsTests
    {
        // a steering with a known dead time, speed limit and play, asked to follow a wandering angle
        private static SteerDynamics Measure(double delayS, double rateDegS, double playDeg, double seconds = 170)
        {
            var d = new SteerDynamics();
            const double dt = 0.1;
            var queue = new Queue<double>();
            int delaySteps = (int)Math.Round(delayS / dt);
            for (int i = 0; i < delaySteps; i++) queue.Enqueue(0);
            double wheels = 0;
            for (double t = 0; t < seconds; t += dt)
            {
                double asked = 6 * Math.Sin(0.35 * t) + 2.5 * Math.Sin(1.1 * t + 1);
                queue.Enqueue(asked);
                double target = queue.Dequeue();
                double gap = target - wheels;
                if (Math.Abs(gap) > playDeg / 2)
                {
                    double want = target - Math.Sign(gap) * playDeg / 2;
                    wheels += Math.Max(-rateDegS * dt, Math.Min(rateDegS * dt, want - wheels));
                }
                d.AddSample(t, asked, wheels, true);
            }
            d.Analyze();
            return d;
        }

        // from side to side, the motor at its limit all the way; the ground lets the wheels turn with these shares of its speed
        private static SteerDynamics Swung(double rateDegS, params double[] shares)
        {
            var d = new SteerDynamics();
            var rnd = new Random(5);
            double wheels = 0, share = 1;
            var asked = new List<double> { 0, 0, 0 };
            for (int i = 0; i < 900; i++)
            {
                asked.Add(i / 60 % 2 == 0 ? 20 : -20);
                if (i % 5 == 0) share = shares[rnd.Next(shares.Length)];
                double most = rateDegS * share * 0.1;
                wheels += Math.Clamp(asked[^4] - wheels, -most, most);
                d.AddSample(i * 0.1, asked[^1], wheels, true);
            }
            d.AnalyzeEarly();
            return d;
        }

        [Test]
        public void WheelsHeldBackForMoments_AreKnownToBeSlowerOverAWholeSwing()
        {
            Assert.That(Swung(8, 1).MeanRateShare, Is.GreaterThan(0.95), "an even ground");
            var uneven = Swung(8, 0.3, 0.6, 1, 1.4);
            Assert.That(uneven.RightMeasuredDegS, Is.GreaterThan(9.5), "the turning speed is the upper quarter");
            Assert.That(uneven.MeanRateShare * uneven.RightMeasuredDegS, Is.EqualTo(8 * 0.825).Within(0.8), "and over a whole swing they turn slower");
        }

        [Test]
        public void TheMeanSpeed_IsNotKnownFromSmallMoves() =>
            Assert.That(Motor(0.3, 4, 20, 0.3).MeanRateShare, Is.NaN);

        // a motor driven by the error (dead time, how firmly it goes, its top speed, the play), holding a line with small moves
        private static SteerDynamics Motor(double dead, double gain, double rate, double play)
        {
            var rnd = new Random(5);
            double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
            var d = new SteerDynamics();
            var sent = new System.Collections.Generic.List<double>();
            double gear = 0, wheels = 0, asked = 0, noise = 0;
            for (int k = 0; k < 1800; k++)
            {
                double t = k * 0.1;
                noise += -noise * 0.1 / 1.5 + G() * 0.9;
                asked += Math.Max(-rate * 0.12, Math.Min(rate * 0.12, noise + 2 * Math.Sin(t / 3) - asked));
                sent.Add(asked);
                d.AddSample(t, asked, wheels + G() * 0.03, true);
                for (int i = 0; i < 10; i++)
                {
                    int j = (int)Math.Floor((t + i * 0.01 - dead) * 10 + 1e-6);
                    gear += Math.Max(-rate, Math.Min(rate, gain * ((j >= 0 ? sent[j] : 0) - gear))) * 0.01;
                    wheels = Math.Max(gear - play / 2, Math.Min(gear + play / 2, wheels));
                }
            }
            d.Analyze();
            return d;
        }

        [TestCase(0.1, 6, 30)]
        [TestCase(0.15, 3, 20)]
        [TestCase(0.2, 2.5, 20)]
        [TestCase(0.2, 2, 14)]
        [TestCase(0.3, 1.5, 10)]
        [TestCase(0.4, 2, 12)]
        public void TheDelayPlannedWithCountsTheWheelsEasingOn(double dead, double gain, double rate)
        {
            SteerDynamics d = Motor(dead, gain, rate, 0.2);
            // (what the simulations found best to plan with: FieldTractorTests)
            Assert.That(SteerDynamics.PlannedDelayS(d.DelayS, d.AnswerPerS), Is.EqualTo(dead + 0.55 / gain + 0.05).Within(0.1));
        }

        [Test]
        public void TheDelayPlannedWithIsTheMeasuredOneWhileNoMoreIsKnown()
        {
            Assert.That(SteerDynamics.PlannedDelayS(0.3, double.NaN), Is.EqualTo(0.3));
            Assert.That(SteerDynamics.PlannedDelayS(0.3, 0), Is.EqualTo(0.3));
            Assert.That(SteerDynamics.PlannedDelayS(0.3, 0.2), Is.InRange(0.3, 0.51), "however weak, not endless");
        }

        [TestCase(2, 14, 0.0)]
        [TestCase(1.5, 10, 0.2)]
        [TestCase(3, 20, 0.2)]
        [TestCase(6, 30, 1.6)]
        [TestCase(2, 14, 1.6)]
        public void ASlowMotorIsNoPlay_AndPlayIsStillSeen(double gain, double rate, double play)
        {
            SteerDynamics d = Motor(0.2, gain, rate, play);
            Assert.That(d.BacklashDeg, Is.EqualTo(play).Within(0.6));
            Assert.That(d.MuchPlay, Is.EqualTo(play > 1));
        }

        [Test]
        public void Dynamics_FindsTheDeadTimeAndThePlay()
        {
            SteerDynamics d = Measure(0.3, 40, 1.2);
            Assert.That(d.Ready, Is.True);
            Assert.That(d.DelayS, Is.EqualTo(0.3).Within(0.08));
            Assert.That(d.BacklashDeg, Is.EqualTo(1.2).Within(0.4));
            Assert.That(d.MuchPlay, Is.True);
            Assert.That(d.SlowAnswer, Is.False);
        }

        [Test]
        public void Dynamics_AGoodSteeringHasNothingToReport()
        {
            SteerDynamics d = Measure(0.1, 60, 0.1);
            Assert.That(d.DelayS, Is.EqualTo(0.1).Within(0.08));
            Assert.That(d.BacklashDeg, Is.LessThan(0.5));
            Assert.That(d.MuchPlay || d.SlowAnswer || d.SlowMotor, Is.False);
        }

        // the motor eases onto the angle asked at each fix, after its dead time; measured at the fixes
        [Test]
        public void Dynamics_AreMeasuredWithEveryReceiver([Values(50, 100, 125, 200)] int fixMs)
        {
            const double dead = 0.3, answer = 3, dt = 0.005;
            var d = new SteerDynamics();
            var onWay = new System.Collections.Generic.Queue<double>();
            for (int i = 0; i < (int)(dead / dt); i++) onWay.Enqueue(0);
            double wheels = 0, asked = 0;
            for (int k = 0; k < 170 / dt; k++)
            {
                double t = k * dt;
                if ((int)System.Math.Round(t * 1000) % fixMs == 0)
                {
                    if (k > 0) d.AddSample(t, asked, wheels, true);   // (the angle sent a fix ago)
                    asked = 4 * System.Math.Sin(1.3 * t) + 2 * System.Math.Sin(3.1 * t);
                }
                onWay.Enqueue(asked);
                wheels += (onWay.Dequeue() - wheels) * answer * dt;
            }
            d.Analyze();
            TestContext.Out.WriteLine($"{fixMs} ms: delay {d.DelayS:F2}, motor {d.MotorDeadS:F2} s and {d.MotorAnswerPerS:F2} /s");
            // (the fixes are too far apart at 5 Hz to tell the dead time from the easing: what they come to together counts)
            Assert.That(d.MotorDeadS + 1 / d.MotorAnswerPerS, Is.EqualTo(dead + 1 / answer).Within(0.12));
            Assert.That(d.MotorAnswerPerS, Is.EqualTo(answer).Within(0.8));
        }

        // A slow hydraulic steering at its top speed most of the time, as a combine's on rough ground: a dead time of 0.33 s
        // came out as 0.02 to 0.08, and the plan made with it swung the combine 4 m off the line.
        [TestCase(0.33, 2.8, 7.5)]
        [TestCase(0.2, 2.8, 7.5)]
        [TestCase(0.4, 1.7, 12)]
        [TestCase(0.25, 4, 22)]
        public void TheMotorsDeadTimeIsFoundAtItsTopSpeedToo(double dead, double gain, double rate)
        {
            var rnd = new Random(7);
            double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
            var d = new SteerDynamics();
            var sent = new System.Collections.Generic.List<double>();
            double wheels = 0, asked = 0, noise = 0;
            for (int k = 0; k < 1700; k++)
            {
                double t = k * 0.1;
                d.AddSample(t, asked, wheels + G() * 0.05, true);   // (the angle sent a fix ago)
                noise += -noise * 0.1 / 0.8 + G() * 2;
                asked = noise + 8 * Math.Sin(t / 1.5);
                sent.Add(asked);
                for (int i = 0; i < 20; i++)
                {
                    int j = (int)Math.Floor((t + i * 0.005 - dead) * 10 + 1e-6);
                    wheels += Math.Clamp(gain * ((j >= 0 ? sent[j] : 0) - wheels), -rate, rate) * 0.005;
                }
            }
            d.Analyze();
            Assert.That(d.MotorDeadS, Is.EqualTo(dead).Within(0.07));
            Assert.That(d.MotorAnswerPerS, Is.EqualTo(gain).Within(gain * 0.4));
        }

        // big steps, as coming out of a turn: the wheels far behind the angle asked, right and left at their own speed
        private static SteerDynamics Steps(double rightDegS, double leftDegS, double stopDeg = 99, double limitDegS = 1e9)
        {
            var d = new SteerDynamics();
            double wheels = 0, asked = 0;
            for (double t = 0; t < 170; t += 0.1)
            {
                double want = (int)(t / 5) % 2 == 0 ? 20 : -20;
                want += 3 * Math.Sin(1.1 * t);
                asked += Math.Max(-limitDegS * 0.1, Math.Min(limitDegS * 0.1, want - asked));
                wheels += Math.Max(-leftDegS * 0.1, Math.Min(rightDegS * 0.1, asked - wheels));
                wheels = Math.Max(-stopDeg, Math.Min(stopDeg, wheels));
                d.AddSample(t, asked, wheels, true);
            }
            d.Analyze();
            return d;
        }

        [Test]
        public void Dynamics_TellsTheTurningSpeedOfEachSide()
        {
            SteerDynamics d = Steps(18, 11);
            Assert.That(d.RightMeasuredDegS, Is.EqualTo(18).Within(0.5));
            Assert.That(d.LeftMeasuredDegS, Is.EqualTo(11).Within(0.5));
        }

        [Test]
        public void Dynamics_WheelsAtTheirStop_AreNotASlowSteering()
        {
            Assert.That(Steps(18, 18, 12).MaxRateDegS, Is.EqualTo(18).Within(0.5));
        }

        [Test]
        public void GearMemory_KeepsTheFigures_WhenNothingNewIsMeasured()
        {
            var m = new GearMemory();
            m.Take(new SteerDynamics());
            Assert.That(m.SlowerDegS, Is.NaN);
            m.Take(Steps(18, 11));
            Assert.That(m.SlowerDegS, Is.EqualTo(11).Within(0.5));
            m.Take(new SteerDynamics());
            m.Take(Measure(0.3, 60, 0));   // a long straight: the wheels never far behind
            Assert.That(m.RightDegS, Is.EqualTo(18).Within(0.5));
            Assert.That(m.LeftDegS, Is.EqualTo(11).Within(0.5));
        }

        [Test]
        public void GearMemory_ComesOutOfAFigureOnceTooSlow()
        {
            // the angle asked is held to 1.2 times the kept speed, as the steering smoother does
            var m = new GearMemory();
            m.Load(0.1, 6, 6);
            for (int i = 0; i < 12; i++) m.Take(Steps(18, 18, 99, m.SlowerDegS * 1.2));
            Assert.That(m.SlowerDegS, Is.GreaterThan(14));
        }

        [Test]
        public void GearMemory_OneOddStretch_CountsForLittle()
        {
            var m = new GearMemory();
            SteerDynamics usual = Steps(18, 18), odd = Steps(6, 18);
            for (int i = 0; i < 30; i++) m.Take(usual);
            for (int i = 0; i < 18; i++) m.Take(odd);   // three minutes of it
            Assert.That(m.RightDegS, Is.EqualTo(18).Within(0.5));
            for (int i = 0; i < 30; i++) m.Take(odd);   // it stays: the steering did get slower
            Assert.That(m.RightDegS, Is.EqualTo(6).Within(0.5));
        }

        [Test]
        public void GearMemory_LoadsOnlySensibleFigures()
        {
            var m = new GearMemory();
            m.Load(0, -3, 500);
            Assert.That(m.DelayS, Is.NaN);
            Assert.That(m.SlowerDegS, Is.NaN);
            m.Load(0.4, 0, 12);
            Assert.That(m.SlowerDegS, Is.EqualTo(12), "the one side known");
        }

        [Test]
        public void EntryHorizon_IsLongOnlyOffTheLine_AndForASlowSteering()
        {
            Assert.That(MpcSteering.EntryHorizonS(3, 0.5, 8, 0.1, 0.02), Is.EqualTo(3), "on the line: the setting");
            Assert.That(MpcSteering.EntryHorizonS(3, 0.5, 5, 2, 0), Is.EqualTo(MpcSteering.MaxEntryHorizonS));
            Assert.That(MpcSteering.EntryHorizonS(3, 0.1, 40, 2, 0), Is.EqualTo(4.3).Within(0.01), "a quick steering needs little more");
            Assert.That(MpcSteering.EntryHorizonS(3, 0.5, 5, 0, 0.5), Is.EqualTo(MpcSteering.MaxEntryHorizonS), "turned away from it");
            Assert.That(MpcSteering.EntryHorizonS(5, 0, 60, 2, 0), Is.GreaterThanOrEqualTo(5), "never shorter than the setting");
        }

        // coming onto a straight line from the side with the whole MPC: how far the tractor shoots over it (m)
        private static double Overshoot(double rateDegS, double startM, bool longLook)
        {
            var mpc = new MpcSteering();
            const double v = 2.3, dead = 0.5, wheelbase = 2.8;
            double x = startM, y = 0, h = 0, wheels = 0, over = 0, last = 0;
            var sent = new Queue<double>(new double[5]);
            for (int k = 0; k < 300; k++)
            {
                var path = new List<Vec2>();
                for (double s = 0; s <= 40; s += 2) path.Add(new Vec2(0, y + s));
                mpc.HorizonS = longLook ? MpcSteering.EntryHorizonS(3, dead, rateDegS, x, h) : 3;
                var pending = new double[(int)Math.Round(dead / mpc.StepS)];
                double[] q = sent.ToArray();
                for (int i = 0; i < pending.Length; i++) pending[i] = q[Math.Min(q.Length - 1, (int)(i * mpc.StepS / 0.1))];
                last = mpc.Solve(new MpcSteering.State
                {
                    East = x,
                    North = y,
                    HeadingRad = h,
                    SpeedMs = v,
                    WheelbaseM = wheelbase,
                    WheelDeg = wheels,
                    MaxDeg = 30,
                    RateDegS = rateDegS,
                    LastDeg = last,
                    Pending = pending
                }, path);
                sent.Enqueue(last);
                double target = sent.Dequeue();
                wheels += Math.Max(-rateDegS * 0.1, Math.Min(rateDegS * 0.1, target - wheels));
                h += v * Math.Tan(wheels * Math.PI / 180) / wheelbase * 0.1;
                x += v * Math.Sin(h) * 0.1;
                y += v * Math.Cos(h) * 0.1;
                over = Math.Max(over, -x);
            }
            return over;
        }

        [Test]
        public void ASlowSteering_ComesOntoTheLine_WithoutShootingOver()
        {
            Assert.That(Overshoot(9, 3, false), Is.GreaterThan(0.5), "as before: the case it is for");
            Assert.That(Overshoot(9, 3, true), Is.LessThan(0.2));
        }

        [Test]
        public void Dynamics_TellsNothingBeforeEnoughMovement()
        {
            var d = new SteerDynamics();
            for (double t = 0; t < 20; t += 0.1) d.AddSample(t, 1, 1, true);
            d.Analyze();
            Assert.That(d.Ready, Is.False);
        }

        [Test]
        public void Dynamics_TheSameStretch_IsNotNewTwice()
        {
            // standing in the yard for ten minutes: the last three minutes driven would have been taken sixty times over
            SteerDynamics d = Steps(18, 11);
            Assert.That(d.TakeNew(), Is.True);
            Assert.That(d.TakeNew(), Is.False);
            for (int i = 0; i < SteerDynamics.NewSamples; i++) d.AddSample(1000 + i * 0.1, 0, 0, true);
            Assert.That(d.TakeNew(), Is.True);
        }
    }
}
