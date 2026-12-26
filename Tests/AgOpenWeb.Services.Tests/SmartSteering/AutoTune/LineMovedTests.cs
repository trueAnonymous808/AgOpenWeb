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

        /// <summary>Coming on from the side the tractor crosses the line and runs over it: that is no weave of the line held.</summary>
        [Test]
        public void RunningOverTheLineWhileComingOntoItIsNotHoldingIt()
        {
            var s = new LineSettle();
            double north = 0;
            int heldFarOff = 0;
            for (double way = 0; way < 40; way += 0.25)
                if (s.Update(0, north += 0.25, 2 * System.Math.Exp(-way / 6) * System.Math.Cos(way / 4), true) && System.Math.Exp(-way / 6) > 0.05) heldFarOff++;
            Assert.That(heldFarOff, Is.Zero);
            Assert.That(s.Settled, Is.True, "on the line in the end");
        }

        /// <summary>A setting that weaves wide never stays on the line: it is judged all the same.</summary>
        [Test]
        public void AWideWeaveIsJudged()
        {
            var s = new LineSettle();
            double north = 0;
            for (int i = 0; i < 260; i++) s.Update(0, north += 0.25, 0.5 * System.Math.Sin(north / 6), true);
            Assert.That(s.Settled, Is.True);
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
