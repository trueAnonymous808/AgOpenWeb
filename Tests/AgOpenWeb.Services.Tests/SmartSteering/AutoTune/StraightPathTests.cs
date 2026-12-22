// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using System;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    // Smart WAS takes the median wanted angle as the sensor's zero error: only right while the tractor drives straight.
    [TestFixture]
    public class StraightPathTests
    {
        private static StraightPath Drive(double radiusM, double metres)
        {
            var p = new StraightPath();
            for (double s = 0; s <= metres; s += 0.3)
            {
                if (double.IsInfinity(radiusM)) p.Add(0, s, 0, true);
                else
                {
                    double a = s / radiusM;
                    p.Add(radiusM * (1 - Math.Cos(a)), radiusM * Math.Sin(a), a, true);
                }
            }
            return p;
        }

        [Test]
        public void AStraightLineIsStraight() => Assert.That(Drive(double.PositiveInfinity, 40).Straight, Is.True);

        [Test]
        public void ACurveOf300mIsNot() => Assert.That(Drive(300, 60).Straight, Is.False);   // 3 m wheelbase: 0.6° of steering

        [Test]
        public void TooShortARunIsNotYet() => Assert.That(Drive(double.PositiveInfinity, 10).Straight, Is.False);

        [Test]
        public void AnUnusableFixStartsAgain()
        {
            StraightPath p = Drive(double.PositiveInfinity, 40);
            p.Add(0, 40.3, 0, false);
            Assert.That(p.Straight, Is.False);
        }

        [Test]
        public void HeadingAcrossNorthIsStraight()
        {
            var p = new StraightPath();
            for (double s = 0; s <= 40; s += 0.3) p.Add(0, s, (s % 0.6 < 0.3) ? 0.001 : 2 * Math.PI - 0.001, true);
            Assert.That(p.Straight, Is.True);
        }
    }
}
