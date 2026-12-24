// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class ImuSummaryTests
    {
        [Test]
        public void ItReadsWhatTheModuleSends()
        {
            byte[] pgn = ImuSummary.Build(-12.34, 3.21, 2.5, 4.1, 3.9, -27.5, 271.3, 0.098, 10, 1);
            Assert.That(pgn.Length, Is.EqualTo(24));
            // the crc as AgOpenGPS checks every PGN: the sum from the third byte
            byte crc = 0;
            for (int j = 2; j < pgn.Length - 1; j++) crc += pgn[j];
            Assert.That(pgn[pgn.Length - 1], Is.EqualTo(crc));

            var s = new ImuSummary();
            Assert.That(s.Parse(pgn, 100), Is.True);
            Assert.That(s.YawRateDegS, Is.EqualTo(-12.34).Within(0.005));
            Assert.That(s.RollAvgDeg, Is.EqualTo(3.21).Within(0.005));
            Assert.That(s.RollMinDeg, Is.EqualTo(2.5).Within(0.005));
            Assert.That(s.RollMaxDeg, Is.EqualTo(4.1).Within(0.005));
            Assert.That(s.RollLastDeg, Is.EqualTo(3.9).Within(0.005));
            Assert.That(s.RollRatePeakDegS, Is.EqualTo(-27.5).Within(0.05));
            Assert.That(s.HeadingDeg, Is.EqualTo(271.3).Within(0.05));
            Assert.That(s.SpanS, Is.EqualTo(0.098).Within(0.0005));
            Assert.That(s.Samples, Is.EqualTo(10));
            Assert.That(s.ImuType, Is.EqualTo(1));
            Assert.That(s.RateHz, Is.EqualTo(102).Within(1));

            // fresh for the fix it came with, not for one after a gap
            Assert.That(s.Fresh(100.1), Is.True);
            Assert.That(s.Fresh(100.5), Is.False);
            Assert.That(s.Fresh(99.9), Is.False);
        }

        [Test]
        public void ItLeavesOtherPgnsAlone()
        {
            var s = new ImuSummary();
            byte[] pgn = ImuSummary.Build(1, 0, 0, 0, 0, 0, 10, 0.1, 10, 2);
            pgn[3] = 0xD3;
            Assert.That(s.Parse(pgn, 1), Is.False);
            Assert.That(s.Parse(new byte[10], 1), Is.False);
            Assert.That(s.Seen, Is.False);
        }

        [Test]
        public void TheRollIsTurnedAndZeroedAsTheSettingsSay()
        {
            Assert.That(ImuSummary.AsRoll(3, false, 0.5), Is.EqualTo(2.5));
            Assert.That(ImuSummary.AsRoll(3, true, 0.5), Is.EqualTo(-3.5));
        }
    }
}
