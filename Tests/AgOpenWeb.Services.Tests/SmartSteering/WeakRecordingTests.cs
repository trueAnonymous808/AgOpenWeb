// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // Recording a curve or boundary without RTK: told once each time the fix goes, never for a blink.
    public class WeakRecordingTests
    {
        private static int Run(WeakRecording w, ref double t, double seconds, bool recording, bool weak)
        {
            int told = 0;
            for (int i = 0; i < seconds * 10; i++, t += 0.1) if (w.Step(t, recording, weak)) told++;
            return told;
        }

        [Test]
        public void ToldOnce_AndAgainOnlyAfterTheFixWasBackForAWhile()
        {
            var w = new WeakRecording();
            double t = 100;
            Assert.That(Run(w, ref t, 20, true, false), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 1, true, true), Is.EqualTo(0), "a blink");
            Assert.That(Run(w, ref t, 3, true, false), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 60, true, true), Is.EqualTo(1));
            Assert.That(Run(w, ref t, 2, true, false), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 30, true, true), Is.EqualTo(0), "it was back for a moment only");
            Assert.That(Run(w, ref t, 10, true, false), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 30, true, true), Is.EqualTo(1));
        }

        [Test]
        public void NothingWhileNothingIsRecorded_AndANewRecordingStartsAfresh()
        {
            var w = new WeakRecording();
            double t = 0;
            Assert.That(Run(w, ref t, 60, false, true), Is.EqualTo(0));
            Assert.That(Run(w, ref t, 10, true, true), Is.EqualTo(1));
            Run(w, ref t, 1, false, true);
            Assert.That(Run(w, ref t, 10, true, true), Is.EqualTo(1));
        }
    }
}
