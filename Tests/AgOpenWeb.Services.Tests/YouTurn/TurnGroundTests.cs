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

    private static TurnStart Line(double aE, double aN, double bE, double bN) => new(new Vec2(aE, aN), new Vec2(bE, bN));

    [Test]
    public void The_turns_field_ends_at_a_marked_line_on_its_smaller_side()
    {
        var at = Square();
        at.TurnStarts = new[] { Line(-50, 70, 50, 70), Line(90, -50, 90, 50) };   // the second lies along the passes: no end of any
        var g = Config(0).Guidance;
        var ground = new TurnGround();
        var marked = ground.For(at, North, g)!;
        Assert.Multiple(() =>
        {
            Assert.That(marked, Is.TypeOf<MarkedGround>());
            Assert.That(marked.OuterBoundary!.IsPointInside(0, 69.9) && !marked.OuterBoundary.IsPointInside(0, 70.1), "to the line");
            Assert.That(marked.OuterBoundary!.IsPointInside(-99, 69.9) && !marked.OuterBoundary.IsPointInside(-99, 70.1), "from edge to edge");
            Assert.That(marked.OuterBoundary!.IsPointInside(95, 0) && marked.OuterBoundary.IsPointInside(0, -99), "the rest as it was");
            Assert.That(ground.For(at, North, g), Is.SameAs(marked), "built once");
            Assert.That(((MarkedGround)marked).Moved(10).OuterBoundary!.IsPointInside(0, 79.9), "moved out");
            Assert.That(((MarkedGround)marked).Moved(50).OuterBoundary!.IsPointInside(0, 100.1), Is.False, "not past the field");
        });
        at.TurnStarts = Array.Empty<TurnStart>();
        Assert.That(ground.For(at, North, g), Is.SameAs(at));
        at.TurnStarts = new[] { Line(-50, 170, 50, 170) };
        Assert.That(ground.For(at, North, g), Is.SameAs(at), "a line that is not in the field");
    }

    [Test]
    public void A_line_across_a_bay_ends_only_the_passes_it_crosses()
    {
        // two arms to the north with a bay between them; the line is across the left one
        var b = new Boundary { OuterBoundary = Polygon((-100, -100), (100, -100), (100, 100), (20, 100), (20, 0), (-20, 0), (-20, 100), (-100, 100)) };
        b.TurnStarts = new[] { Line(-80, 60, -40, 60) };
        var marked = new TurnGround().For(b, North, Config(0).Guidance)!.OuterBoundary!;
        Assert.That(marked.IsPointInside(-50, 61), Is.False);
        Assert.That(marked.IsPointInside(50, 99));
    }

    // Where the turn at the north end leaves its pass, with the turns' start marked.
    private static YouTurnCreationService.TurnPathResult TurnAt(TurnStart line, int style, double distance = 2, bool hard = false, int skip = 0)
    {
        var c = Config(distance, style);
        var field = Square(hard);
        field.TurnStarts = new[] { line };
        var ground = new TurnGround().For(field, North, c.Guidance)!;
        var offset = new PolygonOffsetService();
        var fence = ground.OuterBoundary!.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
        var turnLine = offset.CalculatePointHeadings(offset.CreateInwardOffset(fence, c.Guidance.UTurnInset)!);
        return new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, offset, c).CreateTurnPath(
            new Position { Easting = 9, Northing = 0 }, North, 0, 0, ground, turnLine,
            new GuidanceWorkingState { HowManyPathsAway = 1, IsHeadingSameWay = true },
            new YouTurnWorkingState { IsEnabled = true, IsTurnLeft = false, NextTrackTurnOffset = 6 * (skip + 1) },
            uTurnSkipRows: skip, headlandCalculatedWidth: 0, headlandDistance: 0);
    }

    // From the path itself, for every kind: the last point still on the pass it starts on.
    private static Vec3 LeavesAt(YouTurnCreationService.TurnPathResult turn)
    {
        var p = turn.Path!;
        return p.TakeWhile(q => Math.Abs(q.Easting - p[0].Easting) < 0.05).Last();
    }

    [Test]
    public void Every_kind_of_turn_starts_at_the_marked_line([Values(0, 1, 2)] int style, [Values] bool hard, [Values(0, 2)] int skip)
    {
        var turn = TurnAt(Line(-50, 60, 50, 60), style, hard: hard, skip: skip);
        Assert.That(turn.Path, Is.Not.Null.And.Count.GreaterThan(10));
        Assert.That(LeavesAt(turn).Northing, Is.EqualTo(60).Within(1.2));
        Assert.That(turn.AtMark);
        Assert.That(turn.Path!.Max(p => p.Northing), Is.LessThan(100));
    }

    [Test]
    public void At_a_slanting_line_the_turn_starts_where_its_pass_crosses_it([Values(0, 1, 2)] int style)
    {
        double Crossing(double e) => 60 + 0.4 * e;
        var turn = TurnAt(Line(-50, 40, 50, 80), style);
        Assert.That(turn.Path, Is.Not.Null);
        Assert.That(LeavesAt(turn).Northing, Is.EqualTo(Crossing(LeavesAt(turn).Easting)).Within(1.2));
    }

    [Test]
    public void With_too_little_room_beyond_the_line_the_turn_stays_in_the_field([Values(0, 1, 2)] int style)
    {
        var turn = TurnAt(Line(-50, 97, 50, 97), style);
        Assert.That(turn.Path, Is.Not.Null);
        Assert.That(turn.Path!.Max(p => p.Northing), Is.LessThan(98.7));
        Assert.That(LeavesAt(turn).Northing, Is.LessThan(97));
    }

    [Test]
    public void The_marked_lines_are_saved_with_the_field()
    {
        var dir = Directory.CreateTempSubdirectory("turnstart").FullName;
        try
        {
            var field = new Field { Name = "T", DirectoryPath = dir, Origin = new Position { Latitude = 47, Longitude = 19 }, Boundary = Square() };
            AgOpenWeb.Services.GeoJson.GeoJsonFieldService.Save(field, null);
            AgOpenWeb.Services.GeoJson.GeoJsonFieldService.SaveTurnStarts(dir, new[] { Line(-50, 60, 50, 65) });
            AgOpenWeb.Services.GeoJson.GeoJsonFieldService.Save(field, null);   // the field saved again keeps them
            var back = AgOpenWeb.Services.GeoJson.GeoJsonFieldService.Load(dir).field.Boundary!.TurnStarts;
            Assert.That(back, Has.Count.EqualTo(1));
            Assert.That(back[0].A.Easting, Is.EqualTo(-50).Within(0.01));
            Assert.That(back[0].B.Northing, Is.EqualTo(65).Within(0.01));
        }
        finally { Directory.Delete(dir, true); }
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
