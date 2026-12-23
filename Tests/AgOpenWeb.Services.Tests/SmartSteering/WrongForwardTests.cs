// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // The front taken the wrong way round at the start is put right by the first quick drive.
    public class WrongForwardTests
    {
        private static int Run(WrongForward w, ref double t, double seconds, bool reverse, double kmh)
        {
            int n = 0;
            for (int i = 0; i < seconds * 10; i++, t += 0.1) if (w.Step(t, reverse, kmh)) n++;
            return n;
        }

        [Test]
        public void ReversingOnTheRoad_IsTheWrongWayRound()
        {
            var w = new WrongForward();
            double t = 100;
            Assert.That(Run(w, ref t, 30, true, 8), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 5, true, 20), Is.EqualTo(1));
        }

        [Test]
        public void RealReversing_AndDrivingForwards_AreLeftAlone()
        {
            var w = new WrongForward();
            double t = 0;
            Assert.That(Run(w, ref t, 60, true, 8.5), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 5, true, 10), Is.EqualTo(0), "quick for a moment");
            Assert.That(Run(w, ref t, 60, false, 30), Is.EqualTo(0));
            for (int i = 0; i < 10; i++)   // a flicker of the direction on the road
            {
                Assert.That(Run(w, ref t, 2, true, 25), Is.EqualTo(0));
                Assert.That(Run(w, ref t, 1, false, 25), Is.EqualTo(0));
            }
        }

        [Test]
        public void WorkingBackwardsAtFieldSpeed_IsTheWrongWayRound()
        {
            var w = new WrongForward();
            double t = 0;
            Assert.That(Run(w, ref t, 14, true, 9.5), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 2, true, 9.5), Is.EqualTo(1));
        }

        [Test]
        public void AGapInTheFixes_StartsTheTimeAgain()
        {
            var w = new WrongForward();
            double t = 0;
            Assert.That(Run(w, ref t, 3, true, 20), Is.EqualTo(0));
            t += 30;
            Assert.That(Run(w, ref t, 3, true, 20), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 3, true, 20), Is.EqualTo(1));
        }
    }
}
