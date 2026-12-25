// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>The turns moved over the boundary by the operator (TurnGround): every kind, at the ends of the passes only.</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class TurnGroundTests
{
    private static BoundaryPolygon Polygon(params (double E, double N)[] points) =>
        new() { Points = points.Select(p => new BoundaryPoint(p.E, p.N, 0)).ToList() };

    private static Boundary Square(bool hard = false)
    {
        var b = new Boundary { OuterBoundary = Polygon((-100, -100), (100, -100), (100, 100), (-100, 100)) };
        b.OuterBoundary.IsHard = hard;
        return b;
    }

    private static readonly Models.Track.Track North = Models.Track.Track.FromABLine("AB", new Vec3(0, -200, 0), new Vec3(0, 200, 0));

    private static ConfigurationStore Config(double distance, int style = 0)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var c = ConfigurationStore.Instance;
        c.Vehicle.Wheelbase = 2.5;
        c.Tool.Width = 6;
        c.NumSections = 1;
        c.Tool.SetSectionWidth(0, 600);
        c.Guidance.UTurnRadius = 5;
        c.Guidance.UTurnStyle = style;
        c.Guidance.UTurnDistanceFromBoundary = distance;
        return c;
    }

    [Test]
    public void The_field_is_longer_at_the_ends_of_the_passes_and_no_wider()
    {
        var g = Config(-5).Guidance;
        var at = Square();
        at.InnerBoundaries.Add(Polygon((-10, -10), (10, -10), (10, 10), (-10, 10)));
        var ground = new TurnGround();
        var over = ground.For(at, North, g)!;
        Assert.Multiple(() =>
        {
            Assert.That(over.OuterBoundary!.IsPointInside(50, 104.9) && over.OuterBoundary.IsPointInside(50, -104.9), "over both ends");
            Assert.That(over.OuterBoundary!.IsPointInside(50, 105.1), Is.False);
            Assert.That(over.OuterBoundary.IsPointInside(100.1, 0) || over.OuterBoundary.IsPointInside(-100.1, 0), Is.False, "not over the sides");
            Assert.That(over.InnerBoundaries[0].IsPointInside(11.9, 0), "room kept round an obstacle");
            Assert.That(at.OuterBoundary!.Points, Has.Count.EqualTo(4), "the field itself is as it was");
            Assert.That(ground.For(at, North, g), Is.SameAs(over), "built once");
        });
        g.UTurnDistanceFromBoundary = 0;
        Assert.That(ground.For(at, North, g), Is.SameAs(at));
    }

    [Test]
    public void A_hard_boundary_is_not_crossed()
    {
        var hard = Square(hard: true);
        Assert.That(new TurnGround().For(hard, North, Config(-5).Guidance), Is.SameAs(hard));
    }

    [Test]
    public void A_field_with_a_bay_and_slanting_ends_grows_along_the_passes()
    {
        var b = new Boundary { OuterBoundary = Polygon((-100, -100), (100, -60), (100, 100), (20, 100), (20, 60), (-20, 60), (-20, 100), (-100, 100)) };
        var over = new TurnGround().For(b, North, Config(-5).Guidance)!.OuterBoundary!;
        Assert.Multiple(() =>
        {
            Assert.That(over.IsPointInside(0, 64.9) && !over.IsPointInside(0, 65.1), "the bay's end");
            Assert.That(over.IsPointInside(0, -84.9) && !over.IsPointInside(0, -85.1), "the slanting end");
            Assert.That(over.IsPointInside(19.5, 90), Is.False, "not into the bay from its sides");
        });
    }

    // How far north the turn at the north end reaches.
    private static double Reaches(double distance, int style)
    {
        var c = Config(distance, style);
        var ground = new TurnGround().For(Square(), North, c.Guidance)!;
        var offset = new PolygonOffsetService();
        var fence = ground.OuterBoundary!.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
        var line = offset.CalculatePointHeadings(offset.CreateInwardOffset(fence, c.Guidance.UTurnInset)!);
        var creation = new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, offset, c);
        var result = creation.CreateTurnPath(new Position { Easting = 9, Northing = 50 }, North, 0, 0, ground, line,
            new GuidanceWorkingState { HowManyPathsAway = 1, IsHeadingSameWay = true },
            new YouTurnWorkingState { IsEnabled = true, IsTurnLeft = false, NextTrackTurnOffset = 6 },
            uTurnSkipRows: 0, headlandCalculatedWidth: 0, headlandDistance: 0);
        Assert.That(result.Path, Is.Not.Null.And.Count.GreaterThan(10), $"style {style} at {distance}");
        return result.Path!.Max(p => p.Northing);
    }

    [Test]
    public void Every_kind_of_turn_moves_with_it([Values(0, 1, 2)] int style)
    {
        double inside = Reaches(6, style), at = Reaches(0, style), over = Reaches(-6, style);
        Assert.Multiple(() =>
        {
            Assert.That(at, Is.InRange(97, 100.3));
            Assert.That(at - inside, Is.EqualTo(6).Within(1.2));
            Assert.That(over - at, Is.EqualTo(6).Within(1.2));
        });
    }
}
