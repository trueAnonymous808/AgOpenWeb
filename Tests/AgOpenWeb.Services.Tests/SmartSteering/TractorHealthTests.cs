// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    /// <summary>
    /// The tractor check: a sound tractor stays green, and each fault put in is found by its own line. (Dec 2026 field
    /// recordings: the sensor stood still at -21.97 degrees with the wheels near 28, and read 45 to the other side.)
    /// </summary>
    public class TractorHealthTests
    {
        private const double L = 2.8, V = 2.2;

        // a small tractor: the motor turns the wheels to the angle asked, the sensor reads them, the IMU turns with them
        private sealed class Rig
        {
            public readonly TractorHealth Health = new TractorHealth();
            public double T, Wheel, Heading, Rate = 18, LowEnd = -90, SensorSlip;
            public bool MotorDead, SensorDead;
            public Func<double, double> Glitch = t => 0;
            private double frozen;
            public double Reading => SensorDead ? frozen : Math.Max(LowEnd, Wheel + SensorSlip);

            public void Drive(double seconds, Func<double, double> asked, bool autosteer = true)
            {
                for (double end = T + seconds; T < end; T += 0.1)
                {
                    double a = asked(T), gap = a - Reading;
                    if (!MotorDead && Math.Abs(gap) > 0.1) Wheel += Math.Max(-Rate * 0.1, Math.Min(Rate * 0.1, gap));
                    Wheel = Math.Max(-34, Math.Min(34, Wheel));
                    if (!SensorDead) frozen = Reading;
                    Heading += V * Math.Tan(Wheel * Math.PI / 180) / L * 0.1 * 180 / Math.PI;
                    Health.Feed(T, Reading + Glitch(T), a, autosteer, V, false, (Heading % 360 + 360) % 360, 0, L);
                }
            }

            public HealthItem Item(HealthCheck c, double offset = 0) => Health.Items(offset, double.NaN, double.NaN, null).Single(i => i.Check == c);
        }

        private static double OnLine(double t) => 1.5 * Math.Sin(t * 0.7) + 0.6 * Math.Sin(t * 2.1);

        // on the line, with a full-lock turn to each side now and then
        private static double Work(double t)
        {
            double k = t % 60;
            return k < 48 ? OnLine(t) : (int)(t / 60) % 2 == 0 ? -30 : 30;
        }

        [Test]
        public void ASoundTractor_IsGreen()
        {
            var r = new Rig();
            r.Drive(1200, Work);
            foreach (HealthCheck c in new[] { HealthCheck.SensorRange, HealthCheck.SensorZero, HealthCheck.SensorSignal, HealthCheck.SensorAgrees, HealthCheck.MotorFollows })
                Assert.That(r.Item(c).State, Is.EqualTo(HealthState.Ok), c.ToString());
            Assert.That(r.Health.Items(0, 0.5, 0.3, null).All(i => i.Advice == ""), Is.True);
        }

        [Test]
        public void NothingIsCalledGood_BeforeItWasWatched()
        {
            var r = new Rig();
            r.Drive(60, OnLine);
            Assert.That(r.Item(HealthCheck.SensorSignal).State, Is.EqualTo(HealthState.Learning));
            Assert.That(r.Item(HealthCheck.MotorFollows).State, Is.EqualTo(HealthState.Learning));
        }

        [Test]
        public void ASensorAtItsEnd_IsFound_AndNotTakenForADeadMotor()
        {
            var r = new Rig { LowEnd = -21.97 };
            r.Drive(900, Work);
            HealthItem i = r.Item(HealthCheck.SensorRange);
            Assert.That(i.State, Is.EqualTo(HealthState.Attention));
            Assert.That(i.A, Is.EqualTo(21.97).Within(0.01), "left");
            Assert.That(r.Item(HealthCheck.MotorFollows).State, Is.EqualTo(HealthState.Ok));
            Assert.That(r.Item(HealthCheck.SensorAgrees).State, Is.EqualTo(HealthState.Ok));
        }

        // a sensor turned 26 degrees off centre: its left end as read in the Dec 2026 field, the side factor tuned from 90 to 84
        [TestCase(90, 23.67)]
        [TestCase(87, 22.88)]
        [TestCase(84, 22.09)]
        public void TheEndOfTheSensor_IsKnownFromItsValues(int ackermann, double left)
        {
            Assert.That(WasZeroMath.EndDeg(false, 3754, 116, ackermann, 1), Is.EqualTo(left).Within(0.02));
            Assert.That(WasZeroMath.EndDeg(true, 3754, 116, ackermann, 1), Is.GreaterThan(80));
        }

        [Test]
        public void AnotherKindOfSensor_HasNoKnownEnd()
        {
            Assert.That(WasZeroMath.EndDeg(false, 3754, 116, 90, 10), Is.NaN, "a CAN tractor's own sensor");
            Assert.That(WasZeroMath.EndDeg(false, 3754, 0, 90, 1), Is.NaN);
        }

        [Test]
        public void ATurnedSensor_IsToldAtOnce_AndACentredOneIsNot()
        {
            var health = new TractorHealth();
            HealthItem Range(double left, double right) => health.Items(0, double.NaN, double.NaN, null, left, right).Single(i => i.Check == HealthCheck.SensorRange);
            Assert.That(Range(18, 90).State, Is.EqualTo(HealthState.Attention));
            Assert.That(Range(18, 90).A, Is.EqualTo(18));
            Assert.That(Range(62, 62).State, Is.EqualTo(HealthState.Learning));
            Assert.That(Range(62, 62).A, Is.NaN, "far enough: not worth a figure");
        }

        [Test]
        public void OneLongSteadyCircle_IsNoSensorEnd()
        {
            var r = new Rig();
            r.Drive(300, t => 14);
            Assert.That(r.Health.Range.EndDeg(true), Is.NaN);
        }

        [Test]
        public void ReadingFurther_TakesTheEndBack()
        {
            var range = new WasRange();
            double t = 0;
            void Hold(double deg, double s) { for (double e = t + s; t < e; t += 0.1) range.Feed(t, deg, true); }
            for (int i = 0; i < 3; i++) { Hold(-20, 2); Hold(0, 1); }
            Assert.That(range.EndDeg(false), Is.EqualTo(20).Within(0.01));
            Hold(-24, 0.3);
            Assert.That(range.EndDeg(false), Is.NaN);
        }

        [Test]
        public void ADeadMotor_IsFound()
        {
            var r = new Rig();
            r.Drive(400, OnLine);
            r.MotorDead = true;
            r.Drive(60, t => t % 12 < 6 ? 6 : -6);
            Assert.That(r.Item(HealthCheck.MotorFollows).State, Is.EqualTo(HealthState.Problem));
        }

        [Test]
        public void SteeringByHand_TheMotorIsNotJudged()
        {
            var r = new Rig { MotorDead = true };
            r.Drive(400, t => 8, autosteer: false);
            Assert.That(r.Health.Refusals, Is.Zero);
        }

        [Test]
        public void ASensorThatStandsStill_WhileTheTractorTurns_IsFound()
        {
            var r = new Rig();
            r.Drive(400, OnLine);
            r.SensorDead = true;   // the motor goes on until the wheels are far round, the reading stays
            r.Drive(8, t => 6);
            for (int k = 0; k < 4; k++)
            {
                r.Wheel = 0; r.MotorDead = true; r.Drive(4, t => 0);
                r.Wheel = 14; r.Drive(8, t => 0);
            }
            Assert.That(r.Item(HealthCheck.SensorAgrees).State, Is.EqualTo(HealthState.Problem));
        }

        [Test]
        public void ASensorThatSlippedOnItsShaft_IsFound()
        {
            var r = new Rig();
            r.Drive(400, OnLine);
            r.SensorSlip = 9;
            for (int k = 0; k < 2; k++) { r.MotorDead = true; r.Wheel = 0; r.Drive(8, t => 9); r.Wheel = -8.5; r.Drive(2, t => 9); r.SensorSlip = 0; r.Drive(3, t => 0); r.SensorSlip = 9; }
            Assert.That(r.Health.Disagreements, Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public void JumpsInTheSignal_AreCounted_AndForgottenLater()
        {
            var r = new Rig();
            r.Drive(400, OnLine);
            r.Glitch = t => (int)Math.Round(t * 10) % 100 == 0 ? 20 : 0;   // one bad reading every ten seconds
            r.Drive(60, OnLine);
            Assert.That(r.Item(HealthCheck.SensorSignal).State, Is.EqualTo(HealthState.Problem));
            r.Glitch = t => 0;
            r.Drive(TractorHealth.WindowS + 10, OnLine);
            Assert.That(r.Item(HealthCheck.SensorSignal).State, Is.EqualTo(HealthState.Ok));
        }

        [Test]
        public void NewSensorValues_AreNoJump()
        {
            var h = new TractorHealth();
            for (double t = 0; t < 10; t += 0.1) h.Feed(t, 0, 0, true, V, false, 0, 0, L);
            h.SensorValuesChanged(10);
            for (double t = 10; t < 30; t += 0.1) h.Feed(t, 25, 25, true, V, false, 0, double.NaN, L);
            Assert.That(h.Jumps, Is.Zero);
        }

        [TestCase(0.4, HealthState.Ok)]
        [TestCase(-3.3, HealthState.Attention)]
        [TestCase(6.0, HealthState.Problem)]
        [TestCase(double.NaN, HealthState.Learning)]
        public void TheZero_IsJudgedByTheLearntOffset(double offset, int state)
        {
            Assert.That(new Rig().Item(HealthCheck.SensorZero, offset).State, Is.EqualTo(state));
        }

        [Test]
        public void TheZeroOfEachDay_IsKept_AndItsWanderingSeen()
        {
            var d = new DateTime(2026, 12, 19);
            string s = "";
            Assert.That(ZeroHistory.WanderDeg(ZeroHistory.With(s, d, -3990), 110), Is.NaN, "one day tells nothing");
            for (int i = 0; i < 14; i++) s = ZeroHistory.With(s, d.AddDays(i), -3990 + 20 * i);
            s = ZeroHistory.With(s, d.AddDays(13), -3700);   // the last day again: taken in its place
            var list = ZeroHistory.Parse(s);
            Assert.That(list.Count, Is.EqualTo(ZeroHistory.KeepDays));
            Assert.That(list.Last().Value, Is.EqualTo(-3700));
            Assert.That(ZeroHistory.WanderDeg(s, 110), Is.EqualTo((-3700 - (-3990 + 80)) / 110.0).Within(1e-9));
            Assert.That(new TractorHealth().Items(0, 2.6, double.NaN, null).Single(i => i.Check == HealthCheck.ZeroWander).State, Is.EqualTo(HealthState.Attention));
            Assert.That(ZeroHistory.Parse("rubbish;=;2026-12-19=x"), Is.Empty);
        }

        [Test]
        public void AMessage_ComesAfterAMinute_OnceADay_TheWorstFirst()
        {
            var m = new HealthMessages();
            var day = new DateTime(2026, 12, 22);
            var items = new List<HealthItem>
            {
                new HealthItem { Check = HealthCheck.Play, State = HealthState.Attention },
                new HealthItem { Check = HealthCheck.MotorFollows, State = HealthState.Problem },
                new HealthItem { Check = HealthCheck.SensorSignal, State = HealthState.Ok }
            };
            Assert.That(m.Next(0, day, items), Is.Null);
            Assert.That(m.Next(60, day, items)?.Check, Is.EqualTo(HealthCheck.MotorFollows));
            Assert.That(m.Next(70, day, items)?.Check, Is.EqualTo(HealthCheck.Play));
            Assert.That(m.Next(500, day, items), Is.Null);
            Assert.That(m.Next(600, day.AddDays(1), items)?.Check, Is.EqualTo(HealthCheck.MotorFollows));
        }
    }
}
