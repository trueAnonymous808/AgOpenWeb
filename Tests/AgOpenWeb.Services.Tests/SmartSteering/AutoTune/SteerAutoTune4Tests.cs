// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    public class SteerAutoTune4Tests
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
            Assert.That(MpcSteering.EntryHorizonS(3, 0.5, 8, 2, 0), Is.EqualTo(MpcSteering.MaxEntryHorizonS));
            Assert.That(MpcSteering.EntryHorizonS(3, 0.1, 40, 2, 0), Is.EqualTo(3.85).Within(0.01), "a quick steering needs little more");
            Assert.That(MpcSteering.EntryHorizonS(3, 0.5, 8, 0, 0.5), Is.EqualTo(MpcSteering.MaxEntryHorizonS), "turned away from it");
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


        // ten minutes before with one spread, then the trial with another
        private static ChangeVerdict Trial(double beforeCm, double afterCm, double afterSeconds, out double b, out double a)
        {
            var v = new ChangeVerifier();
            var rnd = new Random(3);
            double t = 0;
            for (; t < 600; t += 0.1) v.Feed(t, (rnd.NextDouble() - 0.5) * 2 * beforeCm / 100 * Math.Sqrt(3), 8, false, true);
            v.Begin(t, "test");
            ChangeVerdict last = ChangeVerdict.Pending;
            b = a = double.NaN;
            for (double end = t + afterSeconds; t < end; t += 0.1)
            {
                v.Feed(t, (rnd.NextDouble() - 0.5) * 2 * afterCm / 100 * Math.Sqrt(3), 8, false, true);
                if (Math.Abs(t % 10) < 0.05) { last = v.Evaluate(t, out b, out a); if (last != ChangeVerdict.Pending) return last; }
            }
            return v.Evaluate(t, out b, out a);
        }

        [Test]
        public void Verifier_UndoesAClearlyWorseChange()
        {
            Assert.That(Trial(3, 5, 400, out _, out _), Is.EqualTo(ChangeVerdict.Pending));   // looks worse: driven on until sure
            Assert.That(Trial(3, 5, 700, out double b, out double a), Is.EqualTo(ChangeVerdict.Worse));
            Assert.That(b, Is.EqualTo(3).Within(0.3));
            Assert.That(a, Is.EqualTo(5).Within(0.4));
        }

        [Test]
        public void Verifier_UndoesAFarWorseChangeAtOnce()
        {
            Assert.That(Trial(3, 9, 200, out _, out _), Is.EqualTo(ChangeVerdict.Worse));
        }

        [Test]
        public void Verifier_SeldomBlamesAChangeForTheGround()
        {
            // nothing changes but the ground: each minute rougher or smoother than the one before
            int worse = 0;
            const int trials = 100;
            for (int seed = 0; seed < trials; seed++)
            {
                var rnd = new Random(seed);
                var v = new ChangeVerifier();
                double level = 0;
                ChangeVerdict verdict = ChangeVerdict.Pending;
                for (int i = 0; i < 24000 && verdict == ChangeVerdict.Pending; i++)
                {
                    double t = i * 0.1;
                    if (i == 6000) v.Begin(t, "test");
                    if (i % 600 == 0) level = 0.03 * Math.Exp((rnd.NextDouble() - 0.5) * 1.6);
                    v.Feed(t, (rnd.NextDouble() - 0.5) * 2 * level * Math.Sqrt(3), 8, false, true);
                    if (i > 6000 && i % 50 == 0) verdict = v.Evaluate(t, out _, out _);
                }
                if (verdict == ChangeVerdict.Worse) worse++;
            }
            Assert.That(worse, Is.LessThanOrEqualTo(trials / 10));
        }

        [Test]
        public void Verifier_KeepsABetterOrEqualChange()
        {
            Assert.That(Trial(4, 2.5, 400, out _, out _), Is.EqualTo(ChangeVerdict.Better));
            Assert.That(Trial(3, 3.05, 400, out _, out _), Is.EqualTo(ChangeVerdict.Same));
        }

        [Test]
        public void Verifier_WaitsForComparableDriving()
        {
            var v = new ChangeVerifier();
            double t = 0;
            for (; t < 600; t += 0.1) v.Feed(t, 0.03, 8, false, true);    // before: 8 km/h straight
            v.Begin(t, "test");
            for (double end = t + 300; t < end; t += 0.1) v.Feed(t, 0.08, 14, false, true);   // after: only fast
            Assert.That(v.Evaluate(t, out _, out _), Is.EqualTo(ChangeVerdict.Pending));
            Assert.That(v.Evaluate(t + 1800, out _, out _), Is.EqualTo(ChangeVerdict.Unclear));
        }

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

        [Test]
        public void ALookAheadTooShortForTheMotorIsRefusedInTheSimulatedTryOut()
        {
            // a motor like the one on the recordings: at 12 km/h it holds the line with 2.5 and swings with 2 (simulated with
            // its easing on). With the delay as measured, without that, the try-out let the 2 through
            SteerDynamics d = Motor(0.2, 2.5, 20, 0.2);
            var holds = new SteerSim.Look { Hold = 2.5, Mult = 1, Acquire = 0.9 };
            var swings = new SteerSim.Look { Hold = 2, Mult = 1, Acquire = 0.9 };
            Assert.That(SteerSim.NotWorse(holds, swings, 2.8, 12, SteerDynamics.PlannedDelayS(d.DelayS, d.AnswerPerS), d.MaxRateDegS,
                d.BacklashDeg, 35, out double holdsCm, out double swingsCm), Is.False, holdsCm + " / " + swingsCm);
        }

        [Test]
        public void Sim_ATooShortLookAheadWithDeadTimeIsWorse()
        {
            var good = new SteerSim.Look { Hold = 4, Mult = 1.4, Acquire = 1.5 };
            var tooShort = new SteerSim.Look { Hold = 1.2, Mult = 0.5, Acquire = 1.5 };
            // a slow steering with a long dead time: a short look-ahead weaves
            bool ok = SteerSim.NotWorse(good, tooShort, 3, 10, 0.5, 15, 1, 35, out double goodCm, out double shortCm);
            Assert.That(ok, Is.False);
            Assert.That(shortCm, Is.GreaterThan(goodCm));
            Assert.That(SteerSim.NotWorse(good, good, 3, 10, 0.5, 15, 1, 35, out _, out _), Is.True);
        }
    }
}
