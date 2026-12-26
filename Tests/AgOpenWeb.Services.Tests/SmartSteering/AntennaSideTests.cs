// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

[TestFixture]
public class AntennaSideTests
{
    private const double Rad = Math.PI / 180;

    // a tractor whose speed wanders and that slows down in its bends, an antenna ahead of the axle and to the side
    private static AntennaSide Drive(double sideM, double swingDeg, double periodS, double seconds, int seed, double slowsPerRad = 0.2)
    {
        var a = new AntennaSide();
        Fixes(sideM, swingDeg, periodS, seconds, seed, slowsPerRad, (t, e, n, h, imu, v) => a.Add(t, e, n, h, imu, v, true));
        return a;
    }

    private static void Fixes(double sideM, double swingDeg, double periodS, double seconds, int seed, double slowsPerRad,
        Action<double, double, double, double, double, double> fix)
    {
        var rnd = new Random(seed);
        double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        double e = 0, n = 0, drift = 0, last = 0;
        for (double t = 0; t < seconds; t += 0.1)
        {
            double h = swingDeg * Rad * Math.Sin(2 * Math.PI * t / periodS), rate = (h - last) / 0.1;
            drift += -0.02 * drift + 0.01 * G();
            double v = 2.2 + drift - slowsPerRad * Math.Abs(rate);
            e += v * 0.1 * Math.Sin((h + last) / 2);
            n += v * 0.1 * Math.Cos((h + last) / 2);
            last = h;
            double ae = e + 1.2 * Math.Sin(h) + sideM * Math.Cos(h), an = n + 1.2 * Math.Cos(h) - sideM * Math.Sin(h);
            fix(t, ae + 0.004 * G(), an + 0.004 * G(), h + 0.5 * Rad * G(), h + 1 + 0.05 * Rad * G(), v);
        }
    }

    [Test]
    public void Swinging_for_three_minutes_tells_the_side_within_two_centimetres([Values(-0.08, 0, 0.05)] double side)
    {
        for (int seed = 1; seed <= 8; seed++)
        {
            var a = Drive(side, 20, 5, 185, seed);
            TestContext.Out.WriteLine($"{seed}: {a.OffM * 100:F1} cm within {a.WithinM * 100:F1}");
            Assert.That(a.OffM, Is.EqualTo(side).Within(0.02));
            Assert.That(a.WithinM, Is.LessThan(0.03));
        }
    }

    [Test]
    public void How_sure_it_is_holds()
    {
        int held = 0, all = 60;
        for (int seed = 1; seed <= all; seed++)
        {
            var a = Drive(0.05, 12, 6, 125, seed + 100);
            if (Math.Abs(a.OffM - 0.05) <= a.WithinM) held++;
        }
        TestContext.Out.WriteLine($"{held} of {all}");
        Assert.That(held, Is.GreaterThanOrEqualTo(all * 9 / 10));
    }

    [Test]
    public void The_tractor_check_says_it_and_starts_anew_when_it_is_set()
    {
        var pipeline = Substitute.For<IGpsPipelineService>();
        var store = new ConfigurationStore();
        store.Vehicle.AntennaOffset = 0.1;
        var told = new List<string>();
        var watch = new WorkWatchService(store, pipeline, Substitute.For<INtripClientService>(), Substitute.For<IUiTimerFactory>(), NullLogger<WorkWatchService>.Instance);
        watch.Told += w => told.Add(OperatorText.English(w));
        watch.Start();
        double from = 0;
        void Swing(double leftWrong)
        {
            Fixes(leftWrong, 20, 5, 200, 4, 0.2, (t, e, n, h, imu, v) =>
            {
                pipeline.CycleCompleted += Raise.Event<Action<GpsCycleResult>>(new GpsCycleResult
                {
                    Steer = new SteerSample { T = from + t, Easting = e, Northing = n, HeadingRad = h, ImuHeadingDeg = imu / Rad, SpeedKmh = v * 3.6, RtkFixed = true, GoodData = true },
                });
                watch.Drain();
            });
            from += 200;
        }
        Swing(-0.12);
        Assert.That(store.SmartSteering.AntennaOffsetFound, Is.EqualTo(-0.02).Within(0.02));
        Assert.That(store.SmartSteering.TractorChecks[^1].State, Is.EqualTo(HealthState.Attention));
        Assert.That(told, Has.Count.EqualTo(1));
        TestContext.Out.WriteLine(told[0] + "\n" + OperatorText.English(store.SmartSteering.TractorChecks[^1].Detail));

        store.Vehicle.AntennaOffset = store.SmartSteering.AntennaOffsetFound;
        Swing(0);
        Assert.That(store.SmartSteering.AntennaOffsetFound, Is.NaN);
        Assert.That(store.SmartSteering.TractorChecks[^1].State, Is.EqualTo(HealthState.Ok));
        Assert.That(told, Has.Count.EqualTo(1));
    }

    [Test]
    public void Straight_ahead_it_does_not_claim_to_know()
    {
        var a = Drive(0.05, 0.3, 20, 300, 3);
        Assert.That(double.IsNaN(a.WithinM) || a.WithinM > 0.05, Is.True);
    }
}
