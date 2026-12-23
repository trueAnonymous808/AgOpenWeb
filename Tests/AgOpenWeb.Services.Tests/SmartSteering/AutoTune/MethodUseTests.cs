// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune
{
    /// <summary>The steering method's own settings are only compared where they change anything.</summary>
    public class MethodUseTests
    {
        [Test]
        public void TheSharpStylesOfTheLqrAreOne()
        {
            Assert.That(MethodUse.StyleMovesLqr(4, 3, true, 0.5), Is.False, "the hybrid's lightest weight");
            Assert.That(MethodUse.StyleMovesLqr(2, 1, false, 0.5), Is.False);
            Assert.That(MethodUse.StyleMovesLqr(4, 5, true, 0.5), Is.True, "calmer again");
            for (int calm = 5; calm < 10; calm++) Assert.That(MethodUse.StyleMovesLqr(calm, calm + 1, false, 0.3), Is.True, "calm " + calm);
        }

        [Test]
        public void ASayIsTakenFromTheLatestDriving()
        {
            var u = new MethodUse();
            for (int i = 0; i < MethodUse.MinFixes - 1; i++) u.Add(1);
            Assert.That(u.Matters, Is.False, "too little driven to tell");
            u.Add(1);
            Assert.That(u.Matters, Is.True);
            for (int i = 0; i < 18000; i++) u.Add(0);   // half an hour of straight lines after it
            Assert.That(u.Matters, Is.False);
            u.Reset();
            Assert.That(u.Share, Is.Zero);
        }
    }
}
