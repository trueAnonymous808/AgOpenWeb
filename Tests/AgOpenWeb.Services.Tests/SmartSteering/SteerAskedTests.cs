// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>
/// The angles the models look back over for the dead time: only what was really sent counts, and with AutoSteer off
/// the wheels stand where the driver holds them.
/// </summary>
[TestFixture]
[NonParallelizable] // the clock is a singleton
public class SteerAskedTests
{
    private TestClock _clock = null!;
    private SmartSteeringStep _step = null!;
    private double _wheels;
    private bool _deadZone;

    [SetUp]
    public void SetUp()
    {
        _deadZone = false;
        _wheels = 0;
        Clock.Set(_clock = new TestClock());
        var steer = Substitute.For<IAutoSteerService>();
        steer.IsInDeadZone.Returns(_ => _deadZone);
        steer.LastSteerDataUtc.Returns(_ => DateTime.UtcNow);
        steer.LastSteerData.Returns(_ => new SteerModuleData(_wheels, 0, 0, false, false, false, false, 0));
        _step = new SmartSteeringStep(new ConfigurationStore(), steer, NullLogger.Instance);
    }

    [TearDown] public void TearDown() => Clock.Reset();

    private double Fix(double? asked)
    {
        _clock.AdvanceSeconds(0.1);
        _step.Begin(simulator: false, goodData: true);
        if (asked is { } deg) _step.Finish(deg, 8, isReverse: false, roll: 0);
        _step.End();
        return _step.Seconds;
    }

    [Test]
    public void Switched_on_no_turn_is_on_its_way()
    {
        for (int i = 0; i < 20; i++) Fix(-30);      // a headland turn on AutoSteer
        _wheels = 1.5;
        for (int i = 0; i < 20; i++) Fix(null);     // off: driven by hand, the wheels nearly straight
        double on = Fix(-12);
        Assert.That(_step.AskedAt(on - 0.05, 99), Is.EqualTo(1.5).Within(1e-9), "before it: the wheels as the driver held them");
        Assert.That(_step.AskedAt(on - 0.3, 99), Is.EqualTo(1.5).Within(1e-9));
        Assert.That(_step.AskedAt(on, 99), Is.EqualTo(-12).Within(1e-9));
    }

    [Test]
    public void In_the_dead_zone_the_angle_sent_before_it_counts()
    {
        double t = 0;
        for (int i = 0; i < 10; i++) t = Fix(5);
        _deadZone = true;
        for (int i = 0; i < 40; i++) t = Fix(5.2 + i * 0.01);   // four seconds: longer than the angles are kept
        Assert.That(_step.AskedAt(t - 0.05, 99), Is.EqualTo(5).Within(1e-9));
        Assert.That(_step.AskedAt(t - 1, 99), Is.EqualTo(5).Within(1e-9));
    }

    [Test]
    public void Steering_the_angles_sent_are_kept()
    {
        double t = 0;
        for (int i = 0; i <= 30; i++) t = Fix(i);
        Assert.That(_step.AskedAt(t - 0.25, 99), Is.EqualTo(27).Within(1e-9));
    }
}
