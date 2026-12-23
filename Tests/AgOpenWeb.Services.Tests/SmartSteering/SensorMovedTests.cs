// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>The steer angle sensor set to zero anew: what was learnt goes with it, or goes away.</summary>
[TestFixture]
public class SensorMovedTests
{
    [Test]
    public void ASensorTurnedOnItsShaft_StartsFromTheNewZero()
    {
        // nothing learnt, the zero 20 degrees elsewhere: the wheels were straight when the button was pressed
        Assert.That(SteerOffset.AfterSensorMoved(0, 0, 2000, 100), Is.EqualTo(0));
        // learnt that straight ahead reads 7 degrees off, and zeroed by just about that: the small rest is kept
        Assert.That(SteerOffset.AfterSensorMoved(7, 0, 600, 100), Is.EqualTo(1).Within(1e-9));
        Assert.That(SteerOffset.AfterSensorMoved(3, 0, 600, 0), Is.EqualTo(3), "no scale");
    }

    [TestCase(100, 1, 20, -2000)]
    [TestCase(80, 1, -20, 2500)]     // the module multiplies the left side by Ackermann: the sensor is 25 degrees off
    [TestCase(100, 10, 1.1, -1000)]  // the CANBUS firmware for Fendt: offset ten times finer, its own map
    public void TheZeroButton_ZeroesInOnePress(int ackermann, int scale, double reads, int offset)
    {
        var a = new AutoSteerConfig { WasOffset = 0, CountsPerDegree = 100, Ackermann = ackermann };
        Assert.That(WasZeroMath.TryZero(a, reads, scale, out int zeroed), Is.True);
        Assert.That(zeroed, Is.EqualTo(offset).Within(1));
        Assert.That(WasZeroMath.ReadingAfter(reads, 0, zeroed, 100, ackermann, scale), Is.EqualTo(0).Within(0.01));
        Assert.That(WasZeroMath.TryZero(a, 60, 1, out _), Is.False, "beyond what the module takes");
    }

    [TestCase(0, 1)]
    [TestCase(1, 1)]
    [TestCase(10, 10)]
    public void TheModuleSaysHowFineItsOffsetIs(byte sent, int scale)
    {
        var pgn = new byte[] { 0x80, 0x81, 126, 250, 8, 42, sent, 0, 0, 0, 0, 0, 0, 0 };
        Assert.That(PgnBuilder.TryParseSensorData(pgn, out SensorModuleData data), Is.True);
        Assert.That((data.SensorValue, data.WasOffsetScale), Is.EqualTo(((byte)42, scale)));
        Assert.That(default(SensorModuleData).WasOffsetScale, Is.EqualTo(1));
    }
}
