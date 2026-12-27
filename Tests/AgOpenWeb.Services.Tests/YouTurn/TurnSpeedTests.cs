// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Services.YouTurn;

using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>Too fast for the turn ahead: the operator is told once, before it (AgOpenGPS's "too fast" warning).</summary>
[TestFixture]
public class TurnSpeedTests
{
    [TestCase(6)]
    [TestCase(10)]
    public void TheTightestRadius_IsTheArcs(double radius) =>
        Assert.That(TurnSpeed.TightestRadius(UTurn(radius)), Is.EqualTo(radius).Within(radius * 0.03));

    [Test]
    public void AStraightPath_HasNoLimit()
    {
        var path = Enumerable.Range(0, 30).Select(i => new Vec3(0, i, 0)).ToList();
        Assert.That(TurnSpeed.LimitMs(TurnSpeed.TightestRadius(path), 2.5, 25), Is.EqualTo(double.PositiveInfinity));
    }

    [Test]
    public void ASlowSteering_TurnsSlower_AndAWideTurnFaster()
    {
        double normal = TurnSpeed.LimitMs(6, 2.5, 25), slow = TurnSpeed.LimitMs(6, 2.5, 6), wide = TurnSpeed.LimitMs(12, 2.5, 25);
        Assert.That(normal * 3.6, Is.InRange(9, 13), "the usual turning speeds bring no warning");
        Assert.That(slow, Is.LessThan(normal * 0.75));
        Assert.That(wide, Is.GreaterThan(normal * 1.2));
    }

    // What the limit stands for, driven: wheels that turn at the measured speed, started half the way before the arc.
    [TestCase(6, 6)]
    [TestCase(8, 10)]
    public void AtTheLimit_TheTractorSwingsNoFurtherThanSaid(double radius, double rateDegS)
    {
        const double wb = 2.5;
        double v = TurnSpeed.LimitMs(radius, wb, rateDegS), full = Math.Atan(wb / radius), t = full * 180 / Math.PI / rateDegS;
        double e = 0, n = -v * t / 2, h = 0, wheels = 0, most = 0;
        for (double s = 0; s < t + 1; s += 0.001)
        {
            wheels = Math.Min(full, wheels + rateDegS * Math.PI / 180 * 0.001);
            h += v * Math.Tan(wheels) / wb * 0.001;
            e += v * Math.Sin(h) * 0.001;
            n += v * Math.Cos(h) * 0.001;
            // beside the drawn way: straight north to (0, 0), then the arc round (radius, 0)
            double off = n < 0 ? Math.Abs(e) : Math.Abs(Math.Sqrt((e - radius) * (e - radius) + n * n) - radius);
            most = Math.Max(most, off);
        }
        Assert.That(most, Is.LessThan(TurnSpeed.SwingM * 1.25));
    }

    [Test]
    public void A_path_that_swings_out_first_is_slower_than_its_arc_alone()
    {
        // 6 m arcs: an eighth of a turn to the left, then half a turn to the right
        var path = new List<Vec3> { new(0, -10, 0), new(0, -5, 0) };
        double e = 0, n = -5, h = 0;
        void Go(double by, int side)
        {
            for (double a = 0; a < by; a += 0.05)
            {
                h += side * 0.05; e += Math.Sin(h) * 0.3; n += Math.Cos(h) * 0.3;
                path.Add(new Vec3(e, n, h));
            }
        }
        Go(Math.PI / 4, -1);
        Go(Math.PI, 1);
        double arc = TurnSpeed.LimitMs(6, 2.5, 11), both = TurnSpeed.LimitMs(path, 2.5, 11);
        Assert.That(TurnSpeed.SharpestReversal(path), Is.EqualTo(2.0 / 6).Within(0.04));
        Assert.That(TurnSpeed.SharpestReversal(UTurn(6)), Is.Zero);
        Assert.That(both, Is.LessThan(arc * 0.8));
        Assert.That(TurnSpeed.LimitMs(UTurn(6), 2.5, 11), Is.EqualTo(TurnSpeed.LimitMs(TurnSpeed.TightestRadius(UTurn(6)), 2.5, 11)));
    }

    [Test]
    public void TooFast_IsToldOnce_BeforeTheTurn()
    {
        var sm = Machine();
        var turn = new YouTurnWorkingState { TurnPath = UTurn(6) };

        Assert.That(Notice(sm, turn, -60, 16), Is.Null, "too far away yet");
        Assert.That(OperatorText.English(Notice(sm, turn, -25, 16)!), Does.StartWith("Too fast for the U-turn: slow down below "));
        Assert.That(Notice(sm, turn, -20, 16), Is.Null, "said once");
    }

    [Test]
    public void AtAUsualSpeed_NothingIsSaid()
    {
        var sm = Machine();
        var turn = new YouTurnWorkingState { TurnPath = UTurn(6) };
        for (int n = -40; n < -3; n += 2) Assert.That(Notice(sm, turn, n, 8), Is.Null);
    }

    [TestCase(16, true)]
    [TestCase(8, false)]
    public void A_turn_by_the_button_begins_at_once_and_too_fast_is_told_then(double kmh, bool told)
    {
        var effects = Machine().TriggerManual(false, true, Ctx(-40, kmh), new GuidanceWorkingState(), new YouTurnWorkingState());
        Assert.That(effects.TellOperator, Is.EqualTo(told));
        Assert.That(OperatorText.English(effects.StatusMessage!), Does.StartWith(told ? "Too fast for the U-turn: slow down below " : "Manual right U-turn started"));
    }

    private static string? Notice(YouTurnStateMachine sm, YouTurnWorkingState turn, double n, double kmh)
    {
        var effects = sm.Tick(Ctx(n, kmh), new GuidanceWorkingState(), turn);
        return effects.TellOperator ? effects.StatusMessage : null;
    }

    // North to (0, 0), half a circle to the right, and south again.
    private static List<Vec3> UTurn(double radius)
    {
        var path = new List<Vec3>();
        for (int i = 0; i <= 40; i++)
        {
            double a = Math.PI * i / 40;
            path.Add(new Vec3(radius - radius * Math.Cos(a), radius * Math.Sin(a), a));
        }
        for (int i = 1; i <= 6; i++) path.Add(new Vec3(2 * radius, -i, Math.PI));
        return path;
    }

    private static YouTurnStateMachine Machine()
    {
        var creation = new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance,
            Substitute.For<Services.Geometry.IPolygonOffsetService>(), ConfigurationStore.Instance);
        return new YouTurnStateMachine(creation, new YouTurnPathingService(NullLogger<YouTurnPathingService>.Instance, ConfigurationStore.Instance),
            NullLogger<YouTurnStateMachine>.Instance, ConfigurationStore.Instance);
    }

    private static YouTurnStateMachine.TickContext Ctx(double n, double kmh) => new(
        new Position { Easting = 0, Northing = n, Heading = 0, Speed = kmh / 3.6 },
        Models.Track.Track.FromABLine("AB-test", new Vec3(0, -100, 0), new Vec3(0, 100, 0)),
        new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = new List<Vec2> { new(-90, -90), new(90, -90), new(90, 90), new(-90, 90) }
                    .Select(p => new BoundaryPoint(p.Easting, p.Northing, 0)).ToList(),
            },
        },
        new List<Vec3> { new(-85, -85, 0), new(85, -85, 0), new(85, 85, 0), new(-85, 85, 0) },
        UTurnSkipRows: 0, IsSkipWorkedMode: false, HeadlandCalculatedWidth: 10.0, HeadlandDistance: 5.0);
}
