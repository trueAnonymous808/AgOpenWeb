// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Models.Track;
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
    private ConfigurationStore _store = null!;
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
        _step = new SmartSteeringStep(_store = new ConfigurationStore(), steer, NullLogger.Instance) { CoarseSearch = false };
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

    [TestCase(SteerMethod.Hybrid, PursuitOf.UTurn, false, true)]
    [TestCase(SteerMethod.Hybrid, PursuitOf.RecordedPath, false, true)]
    [TestCase(SteerMethod.Hybrid, PursuitOf.Line, false, true)]
    [TestCase(SteerMethod.Hybrid, PursuitOf.UTurn, true, false)]          // learnt forwards only
    [TestCase(SteerMethod.PurePursuit, PursuitOf.UTurn, false, false)]    // chosen by hand: its settings do its work
    public void What_the_tyres_lose_is_made_up_for_under_the_models(SteerMethod method, PursuitOf along, bool reverse, bool madeUp)
    {
        _store.SmartSteering.Method = method;
        _store.SmartSteering.Learnt = new SteerLearnt { TurnShare = ShareOf(0.7, bothSides: false) };
        double Sent(double deg)
        {
            _clock.AdvanceSeconds(2);
            _step.Begin(simulator: false, goodData: true);
            double sent = _step.Finish(deg, 7.2, reverse, 0, along);
            _step.End();
            return sent;
        }
        Assert.That(Sent(19), madeUp ? Is.InRange(23.0, 27.0) : Is.EqualTo(19).Within(0.01));
        Assert.That(Sent(-19), Is.EqualTo(-19).Within(0.01), "nothing is lost to the left");
    }

    // Coming onto the line the wheels stand a degree and a half to one side for two seconds; on soft ground they turn the
    // tractor 0.7 of it. Nothing is out of place: what the tyres lose must not pass for an offset of the sensor.
    [TestCase(1.5)]
    [TestCase(-1.5)]
    public void What_the_tyres_lose_is_not_learnt_as_an_offset(double held)
    {
        _store.SmartSteering.Method = SteerMethod.PurePursuit;
        _store.SmartSteering.Learnt = new SteerLearnt { TurnShare = ShareOf(0.7, bothSides: true) };
        _store.Vehicle.Wheelbase = 2.5;
        var input = new TrackGuidanceInput
        {
            Track = new AgOpenWeb.Models.Track.Track { Points = { new Vec3(0, -100, 0), new Vec3(0, 100, 0) } },
            AvgSpeed = 7.2,
            ImuRoll = 0,
        };
        double heading = 0, most = 0;
        for (int i = 0; i < 40; i++)
        {
            double before = _wheels;
            _wheels = i is >= 10 and < 30 ? held : 0;
            heading += 2 * Math.Tan((before + _wheels) / 2 * 0.7 * Math.PI / 180) / 2.5 * 0.1;
            _clock.AdvanceSeconds(0.1);
            _step.Begin(simulator: false, goodData: true);
            input.PivotPosition = new Vec3(0, i * 0.2, heading);
            _step.Track(input, new TrackGuidanceOutput());
            _step.Finish(0, 7.2, isReverse: false, roll: 0);
            _step.End();
            most = Math.Max(most, Math.Abs(_step.OffsetDeg));
        }
        Assert.That(most, Is.LessThan(0.15), "with the whole angle of the wheels counted it was 0.25");
    }

    // what TurnShare keeps of a tractor that turns this much of its wheels' angle (to the right, or to both sides)
    private static string ShareOf(double part, bool bothSides)
    {
        var share = new TurnShare();
        double t = 0, h = 0;
        foreach (int side in bothSides ? new[] { 1, -1 } : new[] { 1 })
            foreach (double wheels in new double[] { 4, 8, 13, 22, 32 })
                for (int i = 0; i < 600; i++, t += 0.1)
                {
                    share.Learn(t, side * wheels, h * 180 / Math.PI, 2, 2.5, true);
                    h += 2 * Math.Tan(side * wheels * part * Math.PI / 180) / 2.5 * 0.1;
                }
        return share.Save();
    }

    [Test]
    public void The_model_drives_a_turn_only_where_the_wheels_angle_is_known()
    {
        for (int i = 0; i < 20; i++) Fix(-30);
        Assert.That(_step.TurnsByModel, Is.False, "always 0: a module without a sensor");
        _wheels = -4;
        Fix(-30);
        Assert.That(_step.TurnsByModel, Is.True);
        _wheels = 0;
        Fix(0);
        Assert.That(_step.TurnsByModel, Is.True, "straight again: the sensor is still there");
    }

    [Test]
    public void Switched_off_in_a_turn_the_turn_does_not_go_on_when_it_is_switched_on_again()
    {
        var turn = Enumerable.Range(0, 30).Select(i => new Vec3(i * 0.5, 0, Math.PI / 2)).ToList();
        _store.SmartSteering.Method = SteerMethod.Auto;
        Fix(0);
        _wheels = -4;   // (seen to move: there is a sensor)
        Fix(-4);
        for (int i = 0; i < 5; i++)
        {
            _clock.AdvanceSeconds(0.1);
            _step.Begin(simulator: false, goodData: true);
            Assert.That(_step.Turn(turn, new Vec3(3 + i * 0.2, 0, Math.PI / 2), 8, false, 35), Is.Not.NaN);
            _step.Finish(-4, 8, isReverse: false, roll: 0, PursuitOf.UTurn);
            _step.End();
        }
        Fix(-3);
        Assert.That(_step.TurnJustDriven, Is.True, "the line after it: the wheels are brought back first");
        Fix(null);
        Assert.That(_step.TurnJustDriven, Is.False, "switched off, and on again on another pass within a few seconds");
    }

    [Test]
    public void Steering_the_angles_sent_are_kept()
    {
        double t = 0;
        for (int i = 0; i <= 30; i++) t = Fix(i);
        Assert.That(_step.AskedAt(t - 0.25, 99), Is.EqualTo(27).Within(1e-9));
    }
}
