// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;
using System;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class RtkBridgeTests
    {
        private const double Speed = 3;   // m/s, north
        private const double Dt = 0.1;

        // drives north: RTK for 'goodS', then a loss for 'lostS' where the receiver's position is 0.5 m east and
        // 0.3 m south of the truth (a float solution's offset); the IMU reads 5 degrees less than the true heading
        // and drifts 'imuDriftDegPerS'. Returns the bridge and the largest error (m) while bridging.
        private static double endT, endN;   // where the last run stopped

        private static RtkBridge Run(double goodS, double lostS, double imuDriftDegPerS, bool withImu, out double worst,
            double maxS = 120, int quality = 5)
        {
            var bridge = new RtkBridge { MaxSeconds = maxS, MaxErrorCm = 50 };
            double t = 0, n = 0;
            worst = 0;
            for (; t < goodS; t += Dt, n += Speed * Dt)
            {
                double imu = 360 - 5 + imuDriftDegPerS * t;
                bridge.Learn(t, 0, imu);
                bridge.Step(t, true, 4, 0, n, Speed, 0, withImu ? imu : double.NaN, 0, 3, out _, out _);
            }
            for (double end = t + lostS; t < end; t += Dt, n += Speed * Dt)
            {
                double imu = 360 - 5 + imuDriftDegPerS * t;
                bridge.Step(t, false, quality, 0.5, n - 0.3, Speed, 0, withImu ? imu : double.NaN, 0, 3, out double e, out double nn);
                if (bridge.Active) worst = Math.Max(worst, Math.Sqrt(e * e + (nn - n) * (nn - n)));
            }
            endT = t;
            endN = n;
            return bridge;
        }

        [Test]
        public void Bridge_HoldsTheLineThroughAShortLoss()
        {
            RtkBridge bridge = Run(90, 30, 0, true, out double worst);
            Assert.That(bridge.Active, Is.True);
            Assert.That(bridge.UsesImu, Is.True);
            Assert.That(worst, Is.LessThan(0.05));   // the float's half metre offset does not come through
        }

        [Test]
        public void Bridge_TheLearntImuDriftIsTakenOff()
        {
            RtkBridge bridge = Run(120, 30, 0.01, true, out double worst);
            bridge.Learnt(out _, out double drift, out bool ready);
            Assert.That(ready, Is.True);
            Assert.That(drift, Is.EqualTo(-0.01).Within(0.002));   // GPS minus IMU falls as the IMU drifts up
            Assert.That(worst, Is.LessThan(0.05));
        }

        [Test]
        public void Bridge_WithoutAnImuTheSteerAngleCarriesTheHeading()
        {
            RtkBridge bridge = Run(90, 20, 0, false, out double worst);
            Assert.That(bridge.UsesImu, Is.False);
            Assert.That(worst, Is.LessThan(0.05));
        }

        // Nothing is heard for a while, then the receiver is back without RTK, or with it: the bridge does not go on as if it had
        // been a moment, and the way driven meanwhile is not counted as its error.
        [TestCase(0, 1.0, true)]
        [TestCase(0, 2.0, false)]
        [TestCase(5, 1.0, true)]
        [TestCase(5, 2.0, false)]
        [TestCase(5, 20.0, false)]
        public void Bridge_DoesNotGoOnOverASilence(double lostS, double silentS, bool goesOn)
        {
            RtkBridge bridge = Run(90, lostS, 0, true, out _);
            double t = endT + silentS - Dt, n = endN + Speed * (silentS - Dt);
            bridge.Step(t, false, 5, 0.5, n - 0.3, Speed, 0, 355, 0, 3, out double e, out double north);
            Assert.That(bridge.Active, Is.EqualTo(goesOn));
            Assert.That((e, north), Is.EqualTo(goesOn ? (0.0, n) : (0.5, n - 0.3)).Within(0.05));

            bridge = Run(90, 5, 0, true, out _);
            bridge.Step(endT + silentS - Dt, true, 4, 0, endN + Speed * (silentS - Dt), Speed, 0, 355, 0, 3, out e, out north);
            Assert.That(bridge.Active, Is.False);
            Assert.That(bridge.LastErrorAtEndCm, goesOn ? Is.LessThan(5) : Is.NaN);
        }

        [Test]
        public void Bridge_EndsAfterItsTime()
        {
            RtkBridge bridge = Run(90, 30, 0, true, out _, maxS: 10);
            Assert.That(bridge.Now, Is.EqualTo(RtkBridge.Phase.Expired));
            Assert.That(bridge.LastBridgeS, Is.EqualTo(10).Within(0.2));
        }

        [Test]
        public void Bridge_EndsWhenTheErrorEstimateIsTooBig()
        {
            var bridge = new RtkBridge { MaxSeconds = 600, MaxErrorCm = 5 };
            double t = 0;
            for (; t < 60; t += Dt) bridge.Step(t, true, 4, 0, t * Speed, Speed, 0, double.NaN, 0, 3, out _, out _);
            for (; t < 200; t += Dt) bridge.Step(t, false, 2, 0, t * Speed, Speed, 0, double.NaN, 0, 3, out _, out _);
            Assert.That(bridge.Now, Is.EqualTo(RtkBridge.Phase.Expired));
            // the wheels' angle alone: by the outages played on the recordings of Dec 2026, 5 cm after a good second
            Assert.That(bridge.LastBridgeS, Is.EqualTo(1.2).Within(0.3));
        }

        [Test]
        public void Bridge_MeasuresItselfWhenRtkComesBack()
        {
            var bridge = Run(90, 20, 0, true, out _);
            bridge.Step(endT, true, 4, 0, endN, Speed, 0, 355, 0, 3, out double e, out double nn);
            Assert.That(bridge.Now, Is.EqualTo(RtkBridge.Phase.Idle));
            Assert.That(e, Is.EqualTo(0));                    // RTK again: the raw position
            Assert.That(bridge.LastErrorAtEndCm, Is.LessThan(5));
            Assert.That(bridge.Bridges, Is.EqualTo(1));
        }

        [TestCase(60.0)]   // lost on the straight, the turn comes while bridging
        [TestCase(72.0)]   // lost just after the turn
        public void Bridge_ATurnDoesNotThrowItOff(double lostAt)
        {
            // north, a U-turn to the right from 62 to 70 s, south. The antenna stands 1.5 m ahead of the axle, and the GPS
            // heading arrives a second late, as a course measured over the last metres does.
            const double ahead = 1.5;
            var bridge = new RtkBridge { MaxSeconds = 1e9, MaxErrorCm = 1e9, BlendGnss = false, AntennaAheadM = ahead };
            var late = new System.Collections.Generic.Queue<double>();
            double e = 0, n = 0, h = 0, worst = 0;
            for (double t = 0; t < lostAt + 20; t += 0.1)
            {
                if (t > 62 && h < Math.PI) h = Math.Min(Math.PI, h + Math.PI / 80);
                e += Speed * Dt * Math.Sin(h);
                n += Speed * Dt * Math.Cos(h);
                late.Enqueue(h);
                double course = late.Count > 10 ? late.Dequeue() : 0, imu = h * 180 / Math.PI + 40;
                double ae = e + ahead * Math.Sin(h), an = n + ahead * Math.Cos(h);
                bool rtk = t < lostAt;
                if (rtk) bridge.Learn(t, course, imu);
                bridge.Step(t, rtk, rtk ? 4 : 1, ae, an, Speed, h, imu, double.NaN, 2.8, out double be, out double bn);
                worst = Math.Max(worst, Math.Sqrt((be - ae) * (be - ae) + (bn - an) * (bn - an)));
            }
            Assert.That(worst, Is.LessThan(0.1));
        }

        [Test]
        public void Bridge_NothingWithoutAnRtkFixFirst()
        {
            var bridge = new RtkBridge();
            bridge.Step(0, false, 5, 1, 2, Speed, 0, double.NaN, 0, 3, out double e, out double n);
            Assert.That(bridge.Active, Is.False);
            Assert.That(e, Is.EqualTo(1));
            Assert.That(n, Is.EqualTo(2));
        }

        [Test]
        public void Setup_WithoutAnyHeadingSourceNoBridgeStarts()
        {
            // no IMU, no dual antenna and no steer module: the heading cannot be followed, so no bridge
            var bridge = new RtkBridge();
            double t = 0;
            for (; t < 30; t += Dt) bridge.Step(t, true, 4, 0, t * Speed, Speed, 0, double.NaN, double.NaN, 3, out _, out _);
            bridge.Step(t, false, 5, 0.5, t * Speed, Speed, 0, double.NaN, double.NaN, 3, out double e, out double n);
            Assert.That(bridge.Active, Is.False);
            Assert.That(e, Is.EqualTo(0.5));   // the raw position goes through
        }

        [Test]
        public void Setup_LosingTheLastHeadingSourceEndsTheBridge()
        {
            var bridge = new RtkBridge { MaxErrorCm = 200 };
            double t = 0;
            for (; t < 30; t += Dt) bridge.Step(t, true, 4, 0, t * Speed, Speed, 0, double.NaN, 0, 3, out _, out _);
            for (double end = t + 5; t < end; t += Dt) bridge.Step(t, false, 5, 0, t * Speed, Speed, 0, double.NaN, 0, 3, out _, out _);
            Assert.That(bridge.Active, Is.True);
            bridge.Step(t, false, 5, 0, t * Speed, Speed, 0, double.NaN, double.NaN, 3, out _, out _);   // the steer module is gone
            Assert.That(bridge.Now, Is.EqualTo(RtkBridge.Phase.Expired));
        }

        [Test]
        public void Setup_ADualAntennaHeadingIsUsedLikeAnImu()
        {
            // a dual antenna reads the true heading (no offset): learnt offset 0, bridge holds
            var bridge = new RtkBridge { MaxErrorCm = 50 };
            double t = 0, n = 0;
            for (; t < 60; t += Dt, n += Speed * Dt)
            {
                bridge.Learn(t, 0, 0);
                bridge.Step(t, true, 4, 0, n, Speed, 0, 0, double.NaN, 3, out _, out _);
            }
            double worst = 0;
            for (double end = t + 30; t < end; t += Dt, n += Speed * Dt)
            {
                bridge.Step(t, false, 2, 0.3, n + 0.2, Speed, 0, 0, double.NaN, 3, out double e, out double nn);
                worst = Math.Max(worst, Math.Sqrt(e * e + (nn - n) * (nn - n)));
            }
            Assert.That(bridge.UsesImu, Is.True);
            Assert.That(worst, Is.LessThan(0.05));
        }

        [Test]
        public void Setup_BadNumbersNeverComeOut()
        {
            var bridge = new RtkBridge();
            double t = 0;
            for (; t < 30; t += Dt) bridge.Step(t, true, 4, 0, t * Speed, Speed, 0, double.NaN, 0, 3, out _, out _);
            bridge.Step(t, false, 5, 1, 2, double.NaN, 0, double.NaN, 0, 3, out double e, out double n);
            Assert.That(double.IsNaN(e) || double.IsNaN(n), Is.False);
            bridge.Learn(t, double.NaN, 10);   // ignored, no exception
        }
    }
}
