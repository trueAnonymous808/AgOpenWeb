// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services;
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
/// Whatever came in from the receiver and the IMU for half a minute (places, speeds, headings and rolls that cannot be, silences,
/// other fix qualities): half a minute of good messages later the tractor stands where it is, faces the way it drives and is
/// not reversing. A state kept from the bad ones locked AutoSteer out for good. Real GPS cycle, every kind of receiver, 1 to 20 Hz.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore and Clock are singletons.
public class BadSignalHealsTests
{
    private const double Lat0 = 43.7128, Lon0 = -74.006;
    private const double MetresPerDegLat = 111_132.0;

    private TestClock _clock = null!;
    private GpsService _gps = null!;
    private GpsPipelineService _pipeline = null!;
    private List<GpsCycleResult> _results = null!;

    [SetUp]
    public void SetUp()
    {
        Clock.Set(_clock = new TestClock());
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var config = ConfigurationStore.Instance;
        config.Vehicle.AntennaPivot = 0;
        config.Vehicle.AntennaOffset = 0;
        config.Vehicle.AntennaHeight = 0;
        config.Tool.Width = 6;
        config.NumSections = 1;
        config.Tool.SetSectionWidth(0, 600);
        config.Connections.IsDualGps = false;

        _gps = new GpsService();
        _gps.Start();
        var toolPosition = new ToolPositionService(config);
        var coverage = new CoverageMapService(config);
        var sectionControl = new SectionControlService(toolPosition, coverage, config);
        var autoSteer = new AutoSteerService(new TrackGuidanceService(),
            Substitute.For<IUdpCommunicationService>(), _gps, config);

        _pipeline = new GpsPipelineService(
            _gps, toolPosition, new TrackGuidanceService(),
            sectionControl, coverage, autoSteer,
            new YouTurnGuidanceService(),
            new YouTurnStateMachine(
                new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
                    Substitute.For<AgOpenWeb.Services.Geometry.IPolygonOffsetService>(), config),
                new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, config),
                NullLogger<YouTurnStateMachine>.Instance, config),
            Substitute.For<IAudioService>(),
            new PipelineIntents(),
            new GpsHeadingFusionService(config),
            NullLogger<GpsPipelineService>.Instance,
            config,
            new PositionEstimator());
        _pipeline.SetLocalPlane(new LocalPlane(new Wgs84(Lat0, Lon0), new SharedFieldProperties()));
        _pipeline.SynchronousMode = true;
        _pipeline.Start();
        _results = new List<GpsCycleResult>();
        _pipeline.CycleCompleted += r => _results.Add(r);
    }

    [TearDown]
    public void TearDown()
    {
        _pipeline.Stop();
        _gps.Stop();
        Clock.Reset();
    }

    [Test]
    public void Good_messages_heal_whatever_came_before([Values("dual", "imu", "gps")] string kind, [Values(50, 100, 125, 200, 1000)] int ms, [Range(1, 20)] int seed)
    {
        var rnd = new System.Random(seed * 1000 + ms);
        double U(double a, double b) => a + (b - a) * rnd.NextDouble();
        ConfigurationStore.Instance.Connections.IsDualGps = kind == "dual";
        double e = 0, n = 0, dt = ms / 1000.0, speed = U(0.8, 5), h = U(0, 360), imuZero = U(0, 360);
        double badUntil = 40, end = badUntil + System.Math.Max(30, 150 * dt);   // the heading is learnt fix by fix: 1 Hz takes longer
        double shiftE = 0, shiftN = 0; int quality = 4, badKind = -1, badLeft = 0;
        GpsCycleResult? r = null;
        for (double t = 0; t < end; t += dt)
        {
            double rad = h * System.Math.PI / 180;
            e += speed * dt * System.Math.Sin(rad); n += speed * dt * System.Math.Cos(rad);
            _clock.AdvanceMs(ms);
            bool bad = t > 10 && t < badUntil;
            if (!bad) { shiftE = shiftN = 0; quality = 4; badLeft = 0; }
            else if (badLeft-- <= 0)
            {
                badKind = rnd.Next(10);
                badLeft = rnd.Next(1, 12);
                if (badKind == 0) { shiftE = U(-40, 40); shiftN = U(-40, 40); }
                if (badKind == 1) quality = rnd.Next(0, 6);
                // An IMU that sends any heading for seconds (or, with one antenna alone, a place that leaps metres about) leaves
                // nothing that says which end is the front; above 9 km/h the driving itself does (WrongForward), below it the
                // operator taps the tractor. Single wrong headings heal at any speed.
                if ((badKind == 8 || (badKind == 9 && kind == "gps")) && speed * 3.6 < 9.5) badLeft = 0;
            }
            int now = bad ? badKind : -1;
            if (now == 2) continue;                          // silent
            double heading = now == 3 ? U(0, 360) : now == 4 ? h + 180 : h, v = now == 5 ? U(0, 40) : now == 6 ? 0 : speed;
            double roll = now == 7 ? U(-60, 60) : 1, imu = now == 8 ? U(0, 360) : h - imuZero + U(-0.05, 0.05);   // (never the very same: that is an IMU gone silent)
            double Deg(double a) => (a % 360 + 360) % 360;
            double nn = n + shiftN, ee = e + shiftE;
            if (now == 9) (ee, nn) = (ee + U(-3, 3), nn + U(-3, 3));
            _gps.UpdateGpsData(new GpsData
            {
                CurrentPosition = new Position { Latitude = Lat0 + nn / MetresPerDegLat, Longitude = Lon0 + ee / (111_319.5 * System.Math.Cos(Lat0 * System.Math.PI / 180)), Heading = Deg(heading), Speed = v },
                FixQuality = quality, IsValid = true, DifferentialAge = 1, SatellitesInUse = 20, Hdop = 0.6,
                HasDualHeading = kind == "dual", ImuValid = kind != "gps", ImuHeading = Deg(imu), ImuRoll = kind != "gps" ? roll : 0,
            });
            r = _results.LastOrDefault() ?? r;
        }

        Assert.That(r, Is.Not.Null);
        double off = System.Math.IEEERemainder(r!.Heading - h, 360);
        // One antenna and no IMU below 9 km/h: nothing says which end is the front (the operator taps the tractor), so there
        // it may take itself for reversing, along the way it really drives.
        if (kind == "gps" && speed * 3.6 < 9.5 && r.IsReverse)
        {
            Assert.That(System.Math.Abs(off), Is.GreaterThan(177), "heading along the way");
            return;
        }
        Assert.Multiple(() =>
        {
            Assert.That(r.IsReverse, Is.False, "reversing");
            Assert.That(System.Math.Abs(off), Is.LessThan(3), "heading");
            Assert.That(r.Speed, Is.EqualTo(speed).Within(0.1), "speed");
        });
    }
}
