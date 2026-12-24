// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;
using System;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // The steer angle sensor's zero (or scale) changed - by the auto-tune, by hand, by the wizard: the offset the
    // estimator learnt belongs to the old one. MPC and LQR steer with it, so it must not be trusted until learnt again.
    public class EstimatorRelearnTests
    {
        private const double L = 3.0;

        private static void Drive(StateEstimator f, ref double t, double seconds, double steerOffsetDeg, ref double e, ref double n, ref double h, Random rnd)
        {
            const double dt = 0.1, v = 2.5;
            double Gauss() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
            for (double end = t + seconds; t < end; t += dt)
            {
                double trueSteer = 4 * Math.Sin(0.15 * t) + 2 * Math.Sin(0.4 * t);
                double hr = h;
                h += v * Math.Tan(trueSteer * Math.PI / 180) / L * dt;
                e += v * Math.Sin(hr) * dt;
                n += v * Math.Cos(hr) * dt;
                f.Step(new StateEstimator.Inputs
                {
                    T = t,
                    East = e + Gauss() * 0.01,
                    North = n + Gauss() * 0.01,
                    PositionSigmaM = 0.02,
                    SpeedMs = v + Gauss() * 0.05,
                    CourseRad = h + Gauss() * 0.01,
                    ImuHeadingRad = double.NaN,
                    DualHeadingRad = double.NaN,
                    SteerRad = (trueSteer - steerOffsetDeg) * Math.PI / 180,
                    WheelbaseM = L
                });
            }
        }

        [Test]
        public void AfterTheSensorChanged_TheOldOffsetIsNotUsed_AndANewOneIsLearnt()
        {
            var f = new StateEstimator();
            var rnd = new Random(7);
            double t = 0, e = 0, n = 0, h = 0.3;
            Drive(f, ref t, 240, 1.5, ref e, ref n, ref h, rnd);
            Assert.That(f.Ready, Is.True);
            Assert.That(f.SteerOffsetDeg, Is.EqualTo(1.5).Within(0.3));

            f.ForgetSteerOffset();   // the zero was corrected by 1.5 degrees
            Assert.That(f.Ready, Is.False, "the old offset must not steer");

            Drive(f, ref t, 120, 0, ref e, ref n, ref h, rnd);
            Assert.That(f.SteerOffsetDeg, Is.EqualTo(0).Within(0.3));
            Assert.That(f.Ready, Is.True);
        }

        [Test]
        public void RealignKeepsSteerOffset()
        {
            var f = new StateEstimator();
            var rnd = new Random(11);
            double t = 0, e = 0, n = 0, h = 0.3;
            Drive(f, ref t, 240, 1.5, ref e, ref n, ref h, rnd);
            double offset = f.SteerOffsetDeg;
            double sigmaH = f.Sigma(StateEstimator.H);

            f.RealignHeading(2.0, double.NaN);

            Assert.That(f.SteerOffsetDeg, Is.EqualTo(offset));
            Assert.That(f[StateEstimator.H], Is.EqualTo(2.0).Within(1e-12));
            Assert.That(f.Sigma(StateEstimator.H), Is.GreaterThan(sigmaH), "the heading is less sure now");
        }

        [Test]
        public void RealignWithImuSetsTheImuOffset()
        {
            var f = new StateEstimator();
            var rnd = new Random(12);
            double t = 0, e = 0, n = 0, h = 0.3;
            Drive(f, ref t, 30, 0, ref e, ref n, ref h, rnd);
            f.RealignHeading(1.0, 1.25);
            Assert.That(f[StateEstimator.ImuOff], Is.EqualTo(0.25).Within(1e-12));
        }

        [Test]
        public void AnImuStartedAgainWhileAReseedWaits_IsLinedUpToo()
        {
            var f = new StateEstimator();
            var m = new StateEstimator.Inputs { PositionSigmaM = 0.02, SpeedMs = 2, CourseRad = 0, ImuHeadingRad = 0.2, DualHeadingRad = double.NaN, SteerRad = 0, WheelbaseM = 2.5 };
            double t = 0;
            void Run(double seconds) { for (double end = t + seconds; t < end; t += 0.1) { m.T = t; m.North = t * 2; f.Step(m); } }
            Run(120);
            f.ReseedPosition();           // a field opened
            f.RealignHeading(0, 2.0);     // and the IMU counts from a new zero before the next course
            m.ImuHeadingRad = 2.0;
            Run(5);
            Assert.That(StateEstimator.Wrap(f[StateEstimator.ImuOff]), Is.EqualTo(2.0).Within(0.1));
        }
    }
}
