// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.GPS;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.AutoSteer;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Gps;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;
using AgOpenWeb.Services.Track;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// A receiver that sees no satellites (its antenna's cable, a shed) goes on sending its sentence, with fix quality 0 and no
/// position in it, or the last one. Taken as a fix, the tractor stood at 0, 0, the field's origin, AutoSteer steered from
/// there, and neither "GPS data lost" nor the 1 s guidance check came, as both were fed. No position is no fix.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore and Clock are singletons.
public class NoPositionFromReceiverTests
{
    private const double SpeedMs = 2.2;
    private readonly LocalPlane _plane = new(new Wgs84(43.7128, -74.006), new SharedFieldProperties());
    private TestClock _clock = null!;
    private GpsService _gps = null!;
    private AutoSteerService _steer = null!;
    private GpsPipelineService _pipeline = null!;
    private readonly List<GpsCycleResult> _cycles = new();
    private (byte Status, double AngleDeg) _asked; // the last PGN 254

    [SetUp]
    public void SetUp()
    {
        Clock.Set(_clock = new TestClock());
        var config = new ConfigurationStore();
        ConfigurationStore.SetInstance(config);
        config.Vehicle.Wheelbase = 2.7;
        config.Vehicle.MaxSteerAngle = 35;
        config.Vehicle.AntennaPivot = config.Vehicle.AntennaOffset = config.Vehicle.AntennaHeight = 0;
        _cycles.Clear();
        _gps = new GpsService();
        var tool = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.When(u => u.SendToModules(Arg.Any<byte[]>())).Do(c =>
        {
            if (c.Arg<byte[]>() is { } p && p[3] == 254) _asked = (p[7], (short)(p[8] | p[9] << 8) / 100.0);
        });
        _steer = new AutoSteerService(new TrackGuidanceService(), udp, _gps, config);
        _pipeline = new GpsPipelineService(_gps, tool, new TrackGuidanceService(),
            new SectionControlService(tool, coverage, config), coverage, _steer, new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(), new PipelineIntents(), new GpsHeadingFusionService(config),
            NullLogger<GpsPipelineService>.Instance, config, new PositionEstimator()) { SynchronousMode = true };
        _pipeline.CycleCompleted += _cycles.Add;
        _gps.Start();
        _steer.Start();
        _pipeline.Start();
        _pipeline.SetLocalPlane(_plane);
        _pipeline.SetHasActiveField(true);
        _pipeline.SetActiveTrack(new AgOpenWeb.Models.Track.Track { Name = "AB", Points = [new Vec3(100, -100, 0), new Vec3(100, 400, 0)], NoPassOffset = true }, 0, 0);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _steer.Stop();
        _gps.Stop();
        Clock.Reset();
    }

    // Where the tractor is at a step: going north at 8 km/h, on the line.
    private static double North(int step) => 50 + step * SpeedMs * 0.1;

    // The sentence of the AiO board at a step, or a receiver's own GGA. quality "" leaves the field empty; place: "none" or "last".
    private void Send(int step, string quality, string place = "", bool gga = false)
    {
        _clock.AdvanceMs(100);
        string where = ",,,";
        if (place != "none")
        {
            var at = _plane.ConvertGeoCoordToWgs84(new GeoCoord(North(place == "last" ? 79 : step), 100));
            double lat = Math.Abs(at.Latitude), lon = Math.Abs(at.Longitude);
            where = string.Create(CultureInfo.InvariantCulture,
                $"{(int)lat:00}{(lat - (int)lat) * 60:00.0000000},N,{(int)lon:000}{(lon - (int)lon) * 60:00.0000000},W");
        }
        bool fix = quality is not ("0" or "");
        var t = TimeSpan.FromHours(10) + TimeSpan.FromSeconds(step * 0.1);
        string body = string.Create(CultureInfo.InvariantCulture,
            $"{(gga ? "GNGGA" : "PANDA")},{t:hhmmss}.{t.Milliseconds / 10:00},{where},{quality},{(fix ? "14,0.6,100.0" : "00,99.9,")}")
            + (gga ? ",M,50.0,M,1.0,0001" : ",1.0,4.276,900,15,0,0.00");   // (the board's speed stays the last one)
        byte sum = 0;
        foreach (char c in body) sum ^= (byte)c;
        _steer.ProcessGpsDatagram(Encoding.ASCII.GetBytes($"${body}*{sum:X2}\r\n"), GpsSource.ModulePort);
    }

    private void DriveEngaged(string quality, bool bridge, bool gga = false)
    {
        ConfigurationStore.Instance.SmartSteering.RtkBridge = bridge;
        for (int i = 0; i < 60; i++) Send(i, quality, gga: gga);
        _steer.Engage();
        _pipeline.SetAutoSteerEngaged(true);
        for (int i = 60; i < 80; i++) Send(i, quality, gga: gga);
        Assert.That((_cycles[^1].Easting, _cycles[^1].Northing), Is.EqualTo((100.0, North(gga ? 78 : 79))).Within(0.3), "on the line before");
    }

    [Test]
    public void The_tractor_is_never_placed_or_steered_by_a_sentence_without_a_position(
        [Values("4", "5", "1")] string before, [Values("0", "")] string without, [Values("none", "last")] string place, [Values] bool gga, [Values] bool bridge)
    {
        if (without == "" && place == "last") Assert.Ignore("a position and no quality: the quality before stands");
        DriveEngaged(before, bridge, gga);
        if (gga) Send(80, without, place, gga); // a receiver's own epoch goes out as the next one starts
        _steer.SendPgnsForControlTick();
        var asked = _asked;
        int cycles = _cycles.Count;

        for (int i = 81; i < 111; i++) Send(i, without, place, gga);

        double worst = _cycles.Skip(cycles).Select(c => Math.Abs(c.Easting - 100) + Math.Max(0, Math.Abs(c.Northing - North(95)) - 5)).DefaultIfEmpty().Max();
        TestContext.Out.WriteLine($"cycles without a position {_cycles.Count - cycles}, furthest off {worst:F1} m, last at {_cycles[^1].Easting:F1} {_cycles[^1].Northing:F1}");
        _steer.SendPgnsForControlTick();
        TestContext.Out.WriteLine($"asked before {asked}, after 3 s {_asked}");
        Assert.That(worst, Is.LessThan(1), "the tractor is not somewhere else");
        Assert.That(_cycles, Has.Count.EqualTo(cycles), "no cycle: nothing is steered, painted or learnt from it");
        Assert.That(_steer.CheckGuidanceFreshness(Stopwatch.GetTimestamp() + Stopwatch.Frequency * 11 / 10), Is.True, "AutoSteer goes off after a second");
        _steer.SendPgnsForControlTick();
        Assert.That(_asked.Status, Is.Zero);
        Assert.That((_gps.HasNoPosition, _gps.IsGpsDataOk()), Is.EqualTo((true, false)), "heard, but no fix");
        if (!gga) Assert.That(_steer.LatestSnapshot?.Roll, Is.EqualTo(1.5).Within(1e-6), "the IMU's roll still comes: Zero Roll in a shed");
    }

    [Test]
    public void Back_with_satellites_the_tractor_is_where_it_is(
        [Values("4", "5", "1")] string before, [Values("4", "5", "1")] string after, [Values("silent", "none", "last")] string gap, [Values(5, 20, 100)] int tenths, [Values] bool bridge)
    {
        DriveEngaged(before, bridge);
        for (int i = 80; i < 80 + tenths; i++)
        {
            if (gap == "silent") _clock.AdvanceMs(100);
            else Send(i, "0", gap);
        }
        _steer.Disengage();
        _pipeline.SetAutoSteerEngaged(false);
        double first = double.NaN, worst = 0;
        for (int i = 80 + tenths; i < 130 + tenths; i++)
        {
            Send(i, after);
            double off = Math.Abs(_cycles[^1].Easting - 100) + Math.Abs(_cycles[^1].Northing - North(i));
            if (double.IsNaN(first)) first = off;
            worst = Math.Max(worst, off);
        }
        TestContext.Out.WriteLine($"off by {first:F2} m at the first fix, at worst {worst:F2} m in 5 s");
        Assert.That(worst, Is.LessThan(0.5));
    }
}
