// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
public class GpsServiceTests
{
    private GpsService _service = null!;

    [SetUp]
    public void SetUp()
    {
        _service = new GpsService();
    }

    [Test]
    public void IsGpsDataOk_NoDataReceived_ReturnsFalse()
    {
        Assert.That(_service.IsGpsDataOk(), Is.False);
    }

    [Test]
    public void IsGpsDataOk_AfterValidUpdate_ReturnsTrue()
    {
        _service.UpdateGpsData(new GpsData { IsValid = true });
        Assert.That(_service.IsGpsDataOk(), Is.True);
    }

    [Test]
    public void IsConnected_AfterValidUpdate_IsTrue()
    {
        _service.UpdateGpsData(new GpsData { IsValid = true });
        Assert.That(_service.IsConnected, Is.True);
    }

    [Test]
    public void IsConnected_AfterInvalidUpdate_IsFalse()
    {
        _service.UpdateGpsData(new GpsData { IsValid = false });
        Assert.That(_service.IsConnected, Is.False);
    }

    [Test]
    public void IsGpsDataOk_SetsDisconnectedOnTimeout()
    {
        _service.UpdateGpsData(new GpsData { IsValid = true });
        Assert.That(_service.IsConnected, Is.True);

        System.Threading.Thread.Sleep(400);

        bool ok = _service.IsGpsDataOk();
        Assert.That(ok, Is.False);
        Assert.That(_service.IsConnected, Is.False);
    }

    [Test]
    public void IsConnected_RecoverAfterNewData()
    {
        _service.UpdateGpsData(new GpsData { IsValid = true });
        System.Threading.Thread.Sleep(400);
        _service.IsGpsDataOk();
        Assert.That(_service.IsConnected, Is.False);

        _service.UpdateGpsData(new GpsData { IsValid = true });
        Assert.That(_service.IsConnected, Is.True);
        Assert.That(_service.IsGpsDataOk(), Is.True);
    }

    [Test]
    public void Start_SetsConnected()
    {
        _service.Start();
        Assert.That(_service.IsConnected, Is.True);
    }

    [Test]
    public void Stop_ClearsConnected()
    {
        _service.Start();
        _service.Stop();
        Assert.That(_service.IsConnected, Is.False);
    }

    /// <summary>What AutoSteer is not switched on with: no position yet, none for over a second, none with the sentences still
    /// coming.</summary>
    [Test]
    public void The_position_is_stale_before_the_first_one_and_a_second_after_the_last()
    {
        var clock = new AgOpenWeb.Models.Timing.TestClock();
        AgOpenWeb.Models.Timing.Clock.Set(clock);
        try
        {
            var gps = new GpsService();
            var position = new GpsData { FixQuality = 4, CurrentPosition = new Position { Latitude = 50, Longitude = 10 } };
            var none = new GpsData { FixQuality = 0, CurrentPosition = new Position() };
            Assert.That(gps.IsPositionStale, Is.True, "none yet");
            gps.UpdateGpsData(position);
            Assert.That(gps.IsPositionStale, Is.False);
            clock.AdvanceSeconds(0.9);
            gps.UpdateGpsData(none);
            Assert.That(gps.IsPositionStale, Is.False, "0.9 s ago");
            clock.AdvanceSeconds(0.2);
            gps.UpdateGpsData(none);
            Assert.That(gps.IsPositionStale, Is.True, "1.1 s ago, the sentences with no position still coming");
            gps.MarkGpsReceived();
            Assert.That(gps.IsPositionStale, Is.True, "a cycle applied late brings no new position");
            gps.UpdateGpsData(position);
            Assert.That(gps.IsPositionStale, Is.False);
        }
        finally { AgOpenWeb.Models.Timing.Clock.Reset(); }
    }
}
