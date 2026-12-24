// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>Which way the front is at the start: where the tractor was left, carried by the IMU, or told by the first jolt.</summary>
[NonParallelizable] // the clock is shared
public class ForwardMemoryTests
{
    private const double Lat = 47, Lon = 19, MetresPerDeg = 111_320;
    private TestClock _clock = null!;
    private ConfigurationStore _store = null!;
    private GpsHeadingFusionService _fusion = null!;
    private SteerMemory _memory = null!;
    private ForwardMemoryStep _step = null!;
    private double _n, _imu;
    private double _uptime = -1;

    [SetUp]
    public void SetUp()
    {
        Clock.Set(_clock = new TestClock());
        NewStart(new ForwardMemory());
        _uptime = -1;
    }

    [TearDown]
    public void TearDown() => Clock.Reset();

    private void NewStart(ForwardMemory? memory)
    {
        _store = new ConfigurationStore();
        _store.Connections.IsDualGps = false;
        _store.Connections.ReverseDetection = true;
        _fusion = new GpsHeadingFusionService(_store);
        _memory = new SteerMemory { Forward = memory };
        _step = new ForwardMemoryStep(_store, _memory, _fusion);
        _n = 0;
    }

    private double NowS => (_clock.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    // one fix; the position moves north by the step (m), whichever way the tractor faces
    private double Fix(double step = 0, bool imu = true, bool simulator = false)
    {
        _clock.AdvanceSeconds(0.1);
        if (_uptime >= 0) _uptime += 100;
        _n += step;
        var data = new GpsData
        {
            CurrentPosition = new Position { Latitude = Lat + _n / MetresPerDeg, Longitude = Lon, Speed = Math.Abs(step) * 10 },
            FixQuality = 4, ImuValid = imu, ImuHeading = _imu, ModuleUptimeMs = _uptime, ImuSummaryAgeS = _uptime >= 0 ? 0.01 : double.NaN,
        };
        _step.Before(simulator, data, data.CurrentPosition.Speed, 0, _n);
        double h = _fusion.FuseHeading(0, _imu, imu, data.CurrentPosition.Speed, 0, _n, false);
        _step.After(simulator, data, h);
        return h;
    }

    private static ForwardMemory Left(double heading, double metresAway = 0, double imu = -1, double moduleMs = -1, double utcS = 0)
    {
        var m = new ForwardMemory();
        m.Note(new LeftAt(heading, Lat + metresAway / MetresPerDeg, Lon, imu, moduleMs, utcS), ImuAxis.None, true);
        return m;
    }

    [TestCase(true)]
    [TestCase(false)]
    public void Where_it_was_left_the_front_is_known_and_backing_out_is_seen(bool imu)
    {
        NewStart(Left(180));
        _imu = 25;
        double h = 0;
        for (int i = 0; i < 6; i++) h = Fix(0, imu);
        Assert.That(_fusion.IsHeadingKnown, Is.True, "known before it moves");
        Assert.That(h, Is.EqualTo(180).Within(0.01));
        for (int i = 0; i < 40; i++) h = Fix(0.1, imu);   // north, facing south
        Assert.That(_fusion.IsReverse, Is.True);
        Assert.That(h, Is.EqualTo(180).Within(1));
    }

    [Test]
    public void Moved_away_with_the_module_off_it_is_not_guessed()
    {
        NewStart(Left(180, metresAway: 30));
        double h = 0;
        for (int i = 0; i < 10; i++) Fix();
        Assert.That(_fusion.IsHeadingKnown, Is.False);
        for (int i = 0; i < 20; i++) h = Fix(0.1);
        Assert.That(h, Is.EqualTo(0).Within(1), "the first move is forwards, as before");
    }

    [Test]
    public void The_module_running_on_carries_the_heading_anywhere()
    {
        _uptime = 5_000_000;
        NewStart(Left(90, metresAway: 4000, imu: 200, moduleMs: _uptime - 600_000, utcS: NowS - 600));
        _imu = 250;   // turned 50 to the right meanwhile
        Assert.That(Fix(), Is.EqualTo(140).Within(0.01));
        Assert.That(_fusion.IsHeadingKnown, Is.True);
    }

    [Test]
    public void The_simulator_neither_takes_nor_teaches()
    {
        NewStart(Left(180));
        var before = _memory.Forward!.Left;
        for (int i = 0; i < 10; i++) Fix(0, simulator: true);
        Assert.That(_fusion.IsHeadingKnown, Is.False);
        for (int i = 0; i < 20; i++) Fix(0.2, simulator: true);
        for (int i = 0; i < 5; i++) Fix(0, simulator: true);
        Assert.That(_memory.Forward!.Left, Is.SameAs(before));
    }

    [Test]
    public void Reset_direction_asks_for_the_first_move_again()
    {
        NewStart(Left(180));
        for (int i = 0; i < 6; i++) Fix();
        _fusion.ResetDirection();
        for (int i = 0; i < 10; i++) Fix();
        Assert.That(_fusion.IsHeadingKnown, Is.False, "not put back from the memory");
        double h = 0;
        for (int i = 0; i < 20; i++) h = Fix(0.1);
        Assert.That(h, Is.EqualTo(0).Within(1));
        Assert.That(_fusion.WasResetByHand, Is.False);
    }

    [Test]
    public void The_jolt_backwards_turns_the_first_heading_round()
    {
        NewStart(null);
        double h = 0;
        for (int i = 0; i < 30; i++)
        {
            _fusion.SetFirstMove(-1);
            h = Fix(0.1);
        }
        Assert.That(h, Is.EqualTo(180).Within(1));
        Assert.That(_fusion.IsReverse, Is.True);
    }

    [Test]
    public void Where_it_stops_is_kept_with_the_profile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "agow-forward-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            NewStart(null);
            _store.ActiveVehicleProfilePath = Path.Combine(dir, "Tractor.json");
            var pipeline = Substitute.For<IGpsPipelineService>();
            pipeline.Memory.Returns(_memory);
            var keeper = new SteerMemoryKeeper(_store, pipeline, Substitute.For<IUiTimerFactory>(), NullLogger<SteerMemoryKeeper>.Instance);
            keeper.Start();
            for (int i = 0; i < 40; i++) Fix(0.2);
            string file = Path.Combine(dir, "Tractor" + SteerMemoryKeeper.ForwardSuffix);
            keeper.Look();
            Assert.That(File.Exists(file), Is.False, "not while driving");
            Fix();
            keeper.Look();
            keeper.Written();
            var kept = ForwardMemory.Load(file).Left;
            Assert.That(kept, Is.EqualTo(_memory.Forward!.Left));
            Assert.That(kept!.HeadingDeg, Is.EqualTo(0).Within(1).Or.EqualTo(360).Within(1));
            Assert.That(kept.Latitude, Is.EqualTo(Lat + 8 / MetresPerDeg).Within(1e-9));

            File.WriteAllText(file, "rubbish");
            Assert.That(ForwardMemory.Load(file).Left, Is.Null);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
