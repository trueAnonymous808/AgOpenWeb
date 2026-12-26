// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Pipeline;

/// <summary>
/// AutoSteer swinging onto a line far away with no room before the boundary: the operator is told to take over
/// (season simulation: AutoSteer switched on again in the middle of a U-turn, the tractor was 4 m out with nothing said).
/// </summary>
[TestFixture]
public class LeavingFieldTests
{
    private readonly IAudioService _audio = Substitute.For<IAudioService>();
    private AutoSteerRules _rules = null!;
    private double _t;

    [SetUp]
    public void SetUp()
    {
        _audio.ClearReceivedCalls();
        _rules = new AutoSteerRules(new ConfigurationStore(), _audio);
        _t = 0;
    }

    private static BoundaryPolygon Square(double half, bool driveThrough = false) => new()
    {
        Points = new List<BoundaryPoint> { new(-half, -half, 0), new(half, -half, 0), new(half, half, 0), new(-half, half, 0) },
        IsDriveThrough = driveThrough,
    };

    private static Boundary Field() => new() { OuterBoundary = Square(100) };

    // driving north, 3 m/s
    private SteerSample At(double northing, double off = 5, double wheels = 0, double sent = 0, bool engaged = true, bool turn = false, bool reverse = false) => new()
    {
        T = _t += 0.1, Northing = northing, OffLineM = off, WheelsDeg = wheels, SentDeg = sent, SpeedKmh = 10.8,
        Engaged = engaged, InUTurn = turn, Reverse = reverse,
    };

    [Test]
    public void SaidOnceBeforeTheBoundary()
    {
        var field = Field();
        Assert.That(_rules.LeavingField(field, At(80), 2.5), Is.Null, "20 m to go");
        Assert.That(_rules.LeavingField(field, At(90), 2.5), Does.Contain("Take over"));
        for (int i = 0; i < 100; i++) Assert.That(_rules.LeavingField(field, At(90), 2.5), Is.Null, "said once");
        _audio.Received(1).Play(SoundEffect.BoundaryAlarm);
    }

    [Test]
    public void SaidAgainAfterTheDangerWasOver()
    {
        var field = Field();
        _rules.LeavingField(field, At(90), 2.5);
        for (int i = 0; i < 40; i++) _rules.LeavingField(field, At(0), 2.5);
        Assert.That(_rules.LeavingField(field, At(90), 2.5), Is.Not.Null);
    }

    [Test]
    public void NotWhereNothingIsWrong()
    {
        var field = Field();
        Assert.Multiple(() =>
        {
            Assert.That(_rules.LeavingField(field, At(90, off: 0.1), 2.5), Is.Null, "on the line: the end of the pass is the U-turn's");
            Assert.That(_rules.LeavingField(field, At(90, off: double.NaN), 2.5), Is.Null, "no line");
            Assert.That(_rules.LeavingField(field, At(90, engaged: false), 2.5), Is.Null, "driven by hand");
            Assert.That(_rules.LeavingField(field, At(90, turn: true), 2.5), Is.Null, "in a U-turn");
            Assert.That(_rules.LeavingField(field, At(90, reverse: true), 2.5), Is.Null, "backing away");
            Assert.That(_rules.LeavingField(field, At(90, sent: 30), 2.5), Is.Null, "the wheels are on their way: it turns away in time");
            Assert.That(_rules.LeavingField(field, At(110), 2.5), Is.Null, "driving in from outside");
            Assert.That(_rules.LeavingField(null, At(90), 2.5), Is.Null, "no boundary");
        });
        _audio.DidNotReceive().Play(Arg.Any<SoundEffect>());
    }

    [Test]
    public void InACornerTighterThanTheTractorTurnsItIsSaidEarlier()
    {
        double max = new ConfigurationStore().Vehicle.MaxSteerAngle;
        var field = Field();
        Assert.Multiple(() =>
        {
            Assert.That(_rules.LeavingField(field, At(98, off: 0.35, wheels: max / 2, sent: max), 2.5), Is.Null, "the wheels still turn in");
            Assert.That(_rules.LeavingField(field, At(98, off: 0.15, wheels: max, sent: max), 2.5), Is.Null, "on the line");
            Assert.That(_rules.LeavingField(field, At(85, off: 0.35, wheels: max, sent: max), 2.5), Is.Null, "it comes round in time");
            Assert.That(_rules.LeavingField(field, At(98, off: 0.35, wheels: max, sent: max), 2.5), Is.Not.Null);
        });
    }

    [Test]
    public void AnObstacleTooButNotOneDrivenThrough()
    {
        var through = Field();
        through.InnerBoundaries.Add(Square(10, driveThrough: true));
        Assert.That(_rules.LeavingField(through, At(-20), 2.5), Is.Null);
        var pond = Field();
        pond.InnerBoundaries.Add(Square(10));
        Assert.That(_rules.LeavingField(pond, At(-20), 2.5), Is.Not.Null);
    }

    // Drives on north at 3 m/s from here: how far out of the field (its edge at 100 m) each message came.
    private List<double> DrivenOut(double from, double to, bool uTurnsOn, Func<double, SteerSample>? at = null)
    {
        var said = new List<double>();
        for (double n = from; n < to; n += 0.3)
            if (_rules.SteeringOutside(Field(), (at ?? (x => At(x, off: 0)))(n), uTurnsOn) != null) said.Add(n - 100);
        return said;
    }

    [Test]
    public void SteeringOnOutsideTheFieldIsSaidUntilTheOperatorTakesOver()
    {
        var said = DrivenOut(0, 250, uTurnsOn: true);
        Assert.That(said, Has.Count.EqualTo(4));
        Assert.That(said[0], Is.EqualTo(30).Within(1));
        Assert.That(said[1] - said[0], Is.EqualTo(30).Within(1), "10 s later");
        _audio.Received(4).Play(SoundEffect.BoundaryAlarm);

        Assert.That(DrivenOut(250, 400, true, n => At(n, off: 0, engaged: false)), Is.Empty, "taken over");
        Assert.That(DrivenOut(250, 400, true), Is.Empty, "switched on out there on purpose");
    }

    [Test]
    public void SteeringOutsideIsSaidOnceWithoutAutomaticUTurns_AndNotInOne()
    {
        Assert.That(DrivenOut(0, 250, uTurnsOn: false), Has.Count.EqualTo(1));
        Assert.That(DrivenOut(0, 250, true, n => At(n, off: 0, turn: n > 100)), Is.Empty);
        Assert.That(DrivenOut(0, 125, true), Is.Empty, "a boundary a little off");
    }
}
