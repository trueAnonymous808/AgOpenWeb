// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    /// <summary>
    /// The antenna ahead of the rear axle moves sideways in a turn, so the GPS course is taken back by the wheel angle.
    /// With the sensor zero off, the reading is not the turn: straight on, the heading came out wrong and the tractor
    /// drove beside the line (Dec 2026 field recordings: reading -2.9 degrees, heading 0.48 degrees off, 4.2 cm left).
    /// </summary>
    public class HeadingLeadTests
    {
        private const double Pivot = 1.1, Comp = 0.15, Wheelbase = 2.8;

        [Test]
        public void StraightOn_WithTheSensorZeroOff_TheHeadingIsLeftAlone()
        {
            double wheels = HeadingLead.TurningDeg(-2.9, 1, 0, 2.9, true);
            Assert.That(HeadingLead.CorrectionRad(Pivot, wheels, Comp), Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void InATurn_TheRealAngleCounts()
        {
            // reading 7.1 with a zero 2.9 off: the wheels stand at 10 degrees
            double wheels = HeadingLead.TurningDeg(7.1, 1, 0, 2.9, true);
            Assert.That(wheels, Is.EqualTo(10).Within(1e-9));
            Assert.That(HeadingLead.CorrectionRad(Pivot, wheels, Comp) * 180 / Math.PI, Is.EqualTo(1.65).Within(1e-9));
        }

        [Test]
        public void OnASlope_TheSideHillPartIsNotATurn()
        {
            // the offset is learnt on the reading less the side-hill part, so it is taken off here too
            Assert.That(HeadingLead.TurningDeg(-3.5, 1, -0.6, 2.9, true), Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void WithoutAnOffsetToUse_ItIsTheReadingAsBefore()
        {
            Assert.That(HeadingLead.TurningDeg(-2.9, 1.1, -0.6, 2.9, false), Is.EqualTo(-2.9));
            Assert.That(HeadingLead.TurningDeg(-2.9, 1.1, -0.6, double.NaN, true), Is.EqualTo(-2.9));
        }

        // a tractor on a circle (radius + right), forwards or backwards: the antenna's course over the stretch less the
        // correction is the heading at its end
        [TestCase(8, false)]
        [TestCase(-8, false)]
        [TestCase(30, false)]
        [TestCase(8, true)]
        [TestCase(-15, true)]
        public void FromTheImu_TheHeadingInATurnIsRight(double radiusM, bool reverse)
        {
            const double stretch = 0.6;
            double h0 = 0.4, h1 = h0 + (reverse ? -1 : 1) * stretch / radiusM;
            // the rear axle on the circle, the antenna ahead of it
            double E(double h) => -radiusM * Math.Cos(h) + Pivot * Math.Sin(h);
            double N(double h) => radiusM * Math.Sin(h) + Pivot * Math.Cos(h);
            double de = E(h1) - E(h0), dn = N(h1) - N(h0);
            double course = Math.Atan2(de, dn) + (reverse ? Math.PI : 0);
            // the IMU sits at its own angle, and goes over north on the way
            double imu0 = 359.9, imu1 = 359.9 + (h1 - h0) * 180 / Math.PI;
            double lead = HeadingLead.FromImuRad(Pivot, Wheelbase, Math.Sqrt(de * de + dn * dn), imu0, imu1 >= 360 ? imu1 - 360 : imu1, reverse);
            double off = PathAhead.Wrap(course - lead - h1) * 180 / Math.PI;
            Assert.That(off, Is.EqualTo(0).Within(0.15), "degrees off the true heading");
        }

        [Test]
        public void FromTheImu_StraightOnNothingComesOff()
        {
            Assert.That(HeadingLead.FromImuRad(Pivot, Wheelbase, 0.6, 123.4, 123.4, false), Is.EqualTo(0).Within(1e-12));
        }

        [TestCase(0.0, 10, 11)]            // not moved
        [TestCase(0.6, double.NaN, 11)]    // no IMU then
        [TestCase(0.6, 10, double.NaN)]    // no IMU now
        [TestCase(0.6, 10, 100)]           // the IMU restarted
        [TestCase(0.35, 10, 28)]           // forwards, then back: a short stretch, a big turn
        public void FromTheImu_WhatCannotBeToldIsNaN(double stretch, double then, double now)
        {
            Assert.That(HeadingLead.FromImuRad(Pivot, Wheelbase, stretch, then, now, false), Is.NaN);
        }

        // the LQR on a straight line north; the sensor zero off by zeroOffDeg (its offset learnt), the heading from the GPS
        // course taken back by the wheel angle and fused with the IMU as the position code does; where it settles (m)
        private static double SettlesAt(double zeroOffDeg, bool withOffset, double speedMs)
        {
            const double L = 2.8, dt = 0.1, fusion = 0.038;
            const int delay = 4;
            var lqr = new LqrSteering();
            double e = 0.3, h = 0, imuOffset = 0;
            var sent = new List<double>(new double[delay + 1]);   // effective angles (rad), newest first
            double sum = 0;
            int count = 0;
            for (int k = 0; k < 1200; k++)
            {
                double wheelDeg = sent[delay] * 180 / Math.PI;
                h += speedMs * Math.Tan(sent[delay]) / L * dt;
                e += speedMs * Math.Sin(h) * dt;
                double antennaCourse = h + Pivot / L * Math.Tan(sent[delay]);
                double turning = HeadingLead.TurningDeg(wheelDeg - zeroOffDeg, 1, 0, zeroOffDeg, withOffset);
                double gpsHeading = antennaCourse - HeadingLead.CorrectionRad(Pivot, turning, Comp);
                imuOffset += (gpsHeading - (h + imuOffset)) * fusion;
                double u = lqr.Steer(e, h + imuOffset, sent.GetRange(0, delay), speedMs, L, 0, 0.5);
                sent.Insert(0, u);
                sent.RemoveAt(sent.Count - 1);
                if (k >= 900) { sum += e; count++; }
            }
            return sum / count;
        }

        [TestCase(1.7)]
        [TestCase(2.3)]
        [TestCase(3.3)]
        public void TheTractorSettlesOnTheLine_NotBesideIt(double speedMs)
        {
            double before = SettlesAt(2.9, false, speedMs), after = SettlesAt(2.9, true, speedMs);
            Assert.That(before, Is.LessThan(-0.03), "as measured on the field: beside the line");
            Assert.That(after, Is.EqualTo(0).Within(0.002));
        }
    }
}
