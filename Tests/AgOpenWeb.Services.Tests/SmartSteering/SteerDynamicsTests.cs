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
    }
}
