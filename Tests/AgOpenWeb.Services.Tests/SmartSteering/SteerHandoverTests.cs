// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using System;
using NUnit.Framework;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class SteerHandoverTests
    {
        [Test]
        public void TheSameSteeringPassesUntouched()
        {
            var h = new SteerHandover();
            Assert.That(h.Apply(0, 3, SteerSource.PurePursuit), Is.EqualTo(3));
            Assert.That(h.Apply(0.1, 7, SteerSource.PurePursuit), Is.EqualTo(7));
        }

        [Test]
        public void AnotherSteeringTakingOverStartsFromTheAngleGivenAndReachesItsOwnInASecond()
        {
            var h = new SteerHandover();
            h.Apply(0, 10, SteerSource.PurePursuit);
            // the model takes over asking 2 degrees: the angle stays at 10 and goes over to the model's own evenly
            Assert.That(h.Apply(0.1, 2, SteerSource.Model), Is.EqualTo(10).Within(1e-9));
            Assert.That(h.Apply(0.6, 2, SteerSource.Model), Is.EqualTo(6).Within(1e-9));
            Assert.That(h.Apply(1.1, 2, SteerSource.Model), Is.EqualTo(2).Within(1e-9));
            Assert.That(h.Apply(1.2, 3, SteerSource.Model), Is.EqualTo(3).Within(1e-9), "then the model's own angle");
        }

        [Test]
        public void ItFollowsTheNewSteeringsChangesDuringTheHandover()
        {
            var h = new SteerHandover();
            h.Apply(0, 10, SteerSource.Model);
            h.Apply(0.1, 0, SteerSource.PurePursuit);   // 10 handed over
            // the new steering moves by 4: the angle given moves with it, the difference still going away
            Assert.That(h.Apply(0.6, 4, SteerSource.PurePursuit), Is.EqualTo(4 + 5).Within(1e-9));
        }

        [Test]
        public void ASwitchInTheMiddleOfAHandoverStartsFromWhereItIs()
        {
            var h = new SteerHandover();
            h.Apply(0, 10, SteerSource.PurePursuit);
            h.Apply(0.1, 0, SteerSource.Model);
            double now = h.Apply(0.6, 0, SteerSource.Model);   // 5
            Assert.That(h.Apply(0.7, 20, SteerSource.PurePursuit), Is.EqualTo(now).Within(1e-9));
        }

        [Test]
        public void NotSteeringForgetsIt()
        {
            var h = new SteerHandover();
            h.Apply(0, 10, SteerSource.PurePursuit);
            h.Reset();
            Assert.That(h.Apply(5, 2, SteerSource.Model), Is.EqualTo(2));
        }
    }

    public class HybridResumeTests
    {
        [Test]
        public void AfterATurnItComesBackOnMpcAtOnceWhenOffTheLine()
        {
            var b = new HybridBlend();
            for (double t = 0; t < 5; t += 0.1) b.Update(t, 0, 0.02, 0.5);   // LQR on the straight
            Assert.That(b.MpcShare, Is.EqualTo(0));
            // a U-turn (pure pursuit drove, the blend was not asked) - then coming onto the next line, 40 cm off
            double share = b.Update(25, 0, 0.4, 8);
            Assert.That(share, Is.EqualTo(1), "MPC brings it onto the line from the first fix");
        }

        [Test]
        public void AfterATurnOnTheLineAlreadyLqrGoesOn()
        {
            var b = new HybridBlend();
            for (double t = 0; t < 5; t += 0.1) b.Update(t, 0, 0.02, 0.5);
            Assert.That(b.Update(25, 0, 0.02, 0.5), Is.EqualTo(0));
        }

        [Test]
        public void SuspendedItIsNotForgotten()
        {
            var b = new HybridBlend();
            for (double t = 0; t < 1; t += 0.1) b.Update(t, 1 / 20.0, 0.5, 10);
            b.Suspend();
            Assert.That(b.MpcShare, Is.EqualTo(1));
        }
    }

    public class SteerRateLimitTests
    {
        [Test]
        public void WithoutTheSmoothingTheAngleStillNeverMovesFasterThanTheWheels()
        {
            var s = new SteerSmoother();
            s.Apply(0, 0, 20, false);
            Assert.That(s.Apply(0.1, 0.1, 20, false), Is.EqualTo(0.1).Within(1e-9), "small changes untouched");
            Assert.That(s.Apply(0.2, 10, 20, false), Is.EqualTo(0.1 + 2.4).Within(1e-9));
        }
    }
}
