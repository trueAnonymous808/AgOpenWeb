// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;
using System;
using System.IO;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // Review round 2, estimator and position: what a re-seed keeps, the reverse debounce and the heading fusion,
    // the smoother at the RTK bridge's end, the Kalman blend's ramp, the simulator switch and the RTK-seen flag.
    public class EstimatorPositionFixesTests
    {
        private static string Source(string relative)
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(Path.Combine(dir, "GPS", "Forms", "FormGPS.cs"))) dir = Path.GetDirectoryName(dir);
            Assert.That(dir, Is.Not.Null, "the source folder was not found above the test assembly");
            return File.ReadAllText(Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar)));
        }

        private static string Body(string source, string signature)
        {
            int at = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), signature + " not found");
            int open = source.IndexOf('{', at);
            int depth = 0;
            for (int i = open; i < source.Length; i++)
            {
                if (source[i] == '{') depth++;
                else if (source[i] == '}' && --depth == 0) return source.Substring(at, i - at + 1);
            }
            throw new AssertionException("no end of " + signature);
        }

        // a tractor driving straight north, a steer sensor with an offset, 10 Hz; the IMU is optional
        private static StateEstimator.Inputs Fix(double t, double imuRad = double.NaN)
        {
            return new StateEstimator.Inputs
            {
                T = t,
                East = 0,
                North = 2.5 * t,
                PositionSigmaM = 0.02,
                SpeedMs = 2.5,
                CourseRad = 0,
                ImuHeadingRad = imuRad,
                DualHeadingRad = double.NaN,
                SteerRad = Math.PI / 180 * -1.5,
                WheelbaseM = 3.0,
                HasYawRate = false,
                YawRateRadS = 0
            };
        }

        private static StateEstimator Learnt()
        {
            var f = new StateEstimator();
            for (double t = 0; t < 120; t += 0.1) f.Step(Fix(t, 0.4));
            Assert.That(f.Ready, Is.True, "the set-up must be learnt");
            return f;
        }

        // ---- U1: a long gap keeps what was learnt ----

        [Test]
        public void AGnssGapOverTwoSeconds_KeepsTheLearntOffsets()
        {
            StateEstimator f = Learnt();
            double steer = f.SteerOffsetDeg, imu = f.ImuOffsetDeg;
            f.Step(Fix(125, 0.4));   // 5 s since the last fix
            Assert.That(f.Started, Is.False);
            f.Step(Fix(125.1, 0.4));
            Assert.That(f.Started, Is.True);
            Assert.That(f.SteerOffsetDeg, Is.EqualTo(steer).Within(1e-9));
            Assert.That(f.ImuOffsetDeg, Is.EqualTo(imu).Within(1e-9));
            Assert.That(f.Sigma(StateEstimator.SteerOff), Is.LessThan(0.33 * Math.PI / 180));
        }

        // ---- U5: an IMU offset that was never learnt is not carried over ----

        [Test]
        public void AReseedDoesNotCarryAnImuOffsetThatWasNeverLearnt()
        {
            var f = new StateEstimator();
            for (double t = 0; t < 10; t += 0.1) f.Step(Fix(t));   // no IMU
            f.ReseedPosition();
            f.Step(Fix(10.1, 1.0));   // the IMU is there now: heading 0 (course), IMU 1 rad
            Assert.That(f.Started, Is.True);
            Assert.That(f.ImuOffsetDeg, Is.EqualTo(1.0 * 180 / Math.PI).Within(0.5));
        }

        [Test]
        public void AReseedStillKeepsAnImuOffsetThatWasLearnt()
        {
            StateEstimator f = Learnt();
            double imu = f.ImuOffsetDeg;
            f.ReseedPosition();
            f.Step(Fix(121, 0.4));
            Assert.That(f.ImuOffsetDeg, Is.EqualTo(imu).Within(1e-9));
        }

        // ---- U6: forgetting the steer offset while a re-seed is pending ----

        [Test]
        public void ForgettingTheSteerOffsetWhileAReseedIsPending_DropsTheKeptOne()
        {
            StateEstimator f = Learnt();
            f.ReseedPosition();
            f.ForgetSteerOffset();   // the sensor changed meanwhile
            f.Step(Fix(121, 0.4));
            Assert.That(f.Started, Is.True);
            Assert.That(f.Ready, Is.False);
            Assert.That(f.Sigma(StateEstimator.SteerOff), Is.GreaterThan(2 * Math.PI / 180));
        }

        // ---- P1: no heading fusion while the reverse debounce is pending ----

        [Test]
        public void TheReverseDebounceTellsWhenADecisionIsPending()
        {
            var d = new ReverseDebounce();
            Assert.That(d.Pending, Is.False);
            for (int i = 0; i < ReverseDebounce.Count - 1; i++)
            {
                d.Update(true, true, false);
                Assert.That(d.Pending, Is.True);
            }
            d.Update(true, true, false);   // accepted
            Assert.That(d.Pending, Is.False);
            d.Update(true, false, true);
            Assert.That(d.Pending, Is.True);
            d.Update(true, true, true);    // agrees again
            Assert.That(d.Pending, Is.False);
        }

        [Test]
        public void TheStepWhenTheBridgeEndsIsAbsorbedBySmoother()
        {
            var s = new FixStepSmoother();
            double t = 0, n = 0;
            double before = 0;
            for (int i = 0; i < 20; i++, t += 0.1, n += 0.2)
            {
                s.Step(t, FixStepSmoother.QualityKey(5, true), false, 0, n, 2.0, 0, out before, out double _);
            }
            // the bridge expires: the raw float position is 0.4 m off to the east
            s.Step(t, FixStepSmoother.QualityKey(5, false), false, 0.4, n, 2.0, 0, out double e, out double _);
            Assert.That(Math.Abs(e - before), Is.LessThan(0.005));
            Assert.That(s.OffsetM, Is.EqualTo(0.4).Within(0.02));
        }

        [Test]
        public void TheBlendRampsDownAtTheSameRateWhenTheEstimatorIsNotReadyButStillValid()
        {
            double t = 0;
            var b = new EstimatorBlend();
            for (int i = 0; i < 200; i++, t += 0.1) b.Update(t, 0.01, 0.2, true);
            Assert.That(b.Weight, Is.EqualTo(1).Within(1e-9));
            double prev = b.Weight;
            for (int i = 0; i < 5; i++, t += 0.1)
            {
                double w = b.Update(t, 0.01, 0.2, false, true);
                Assert.That(prev - w, Is.LessThanOrEqualTo(EstimatorBlend.RatePerS * 0.1 + 1e-9));
                Assert.That(w, Is.GreaterThan(0.7));
                prev = w;
            }
            for (int i = 0; i < 30; i++, t += 0.1) prev = b.Update(t, 0.01, 0.2, false, true);
            Assert.That(prev, Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void TheBlendStillResetsAtOnceWhenTheEstimateIsNotValid()
        {
            double t = 0;
            var b = new EstimatorBlend();
            for (int i = 0; i < 200; i++, t += 0.1) b.Update(t, 0.01, 0.2, true);
            Assert.That(b.Update(t, double.NaN, 0, false, false), Is.EqualTo(0));
            Assert.That(b.Weight, Is.EqualTo(0));
        }

    }
}
