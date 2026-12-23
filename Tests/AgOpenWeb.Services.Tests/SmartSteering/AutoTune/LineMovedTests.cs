// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class LineMovedTests
    {
        [Test]
        public void ALineNudgedByTheDriverIsNoSteeringError()
        {
            var s = new LineSettle();
            double north = 0;
            for (int i = 0; i < 20; i++) s.Update(0, north += 0.25, 0.01, true);
            s.LineMoved();
            // the first fix may still have the old distance: not taken for being on the new line
            Assert.That(s.Update(0, north += 0.25, 0.01, true), Is.False);
            Assert.That(s.Moved, Is.True);
            int held = 0;
            for (double off = 0.21; off > 0.05; off *= 0.95) if (s.Update(0, north += 0.25, off, true)) held++;
            Assert.That(held, Is.EqualTo(0), "20 cm by the driver's own hand counted as an error");
            Assert.That(s.Update(0, north += 0.25, 0.04, true), Is.True);
            Assert.That(s.Moved, Is.False);
        }

        [Test]
        public void ANudgeNeverReachedIsJudgedAfter30m()
        {
            var s = new LineSettle();
            double north = 0;
            s.LineMoved();
            for (int i = 0; i < 119; i++) s.Update(0, north += 0.25, 0.2, true);
            Assert.That(s.Moved, Is.True);
            for (int i = 0; i < 3; i++) s.Update(0, north += 0.25, 0.2, true);
            Assert.That(s.Settled && !s.Moved, Is.True);
        }
    }
}
