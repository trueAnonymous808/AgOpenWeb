// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>The implement kept inside a soft boundary in turns, and its way shown on the map.</summary>
public class TurnWithToolTests
{
    private ConfigurationStore _c = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(_c = new ConfigurationStore());
        _c.Vehicle.ThreePointHitchLength = _c.Vehicle.FrontHitchLength = 1.5;
        _c.Tool.WorkingPointFromHitch = 0;
        _c.Tool.Length = 2;
        _c.Tool.IsToolRearFixed = true;
        _c.Tool.IsToolTrailing = _c.Tool.IsToolTBT = _c.Tool.IsToolFrontFixed = false;
        _c.Tool.Overlap = 0;
        _c.NumSections = 1;
        _c.Tool.SetSectionWidth(0, 900);
        _c.Guidance.UTurnDistanceFromBoundary = 1;
        _c.Guidance.UTurnRadius = 6;
    }

    private static Boundary Field(double top = 150) => new()
    {
        OuterBoundary = new BoundaryPolygon
        {
            Points = new[] { (-150.0, -150.0), (150, -150), (150, top), (-150, top) }.Select(p => new BoundaryPoint(p.Item1, p.Item2, 0)).ToList(),
        },
    };

    private YouTurnCreationService.TurnPathResult Turn(Boundary field, double from = 60)
    {
        var creation = new YouTurnCreationService(NullLogger<YouTurnCreationService>.Instance, new PolygonOffsetService(), _c);
        return creation.CreateTurnPath(new Position { Easting = 0, Northing = from }, Models.Track.Track.FromABLine("AB", new Vec3(0, -100, 0), new Vec3(0, 100, 0)),
            0, 0, field, new List<Vec3> { new(-130, -130, 0), new(130, -130, 0), new(130, 130, 0), new(-130, 130, 0) },
            new GuidanceWorkingState { IsHeadingSameWay = true }, new YouTurnWorkingState { IsTurnLeft = true }, 0, 20, 20);
    }

    private double Over(IReadOnlyList<Vec3> path, Boundary field) => TurnClearance.Evaluate(
        ImplementSweptPath.Compute(path, RigGeometry.Geometry(_c.Vehicle, _c.Tool, _c.ActualToolWidth)),
        field.OuterBoundary!.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList(), TurnClearance.KeepSide.Inside, 1).MaxIntrusion;

    [Test]
    public void Switched_on_the_implement_too_keeps_the_distance()
    {
        var field = Field();
        var plain = Turn(field);
        _c.Guidance.UTurnToolInside = true;
        var held = Turn(field);
        TestContext.Out.WriteLine($"nearer than the distance by {Over(plain.Path!, field):F2} m, held back {Over(held.Path!, field):F2} m");
        Assert.That(Over(plain.Path!, field), Is.GreaterThan(0.5));
        Assert.That(held.UsedFallback, Is.False);
        Assert.That(Over(held.Path!, field), Is.LessThanOrEqualTo(0));
    }

    [Test]
    public void No_room_to_hold_it_back_leaves_the_usual_turn()
    {
        var field = Field();
        var plain = Turn(field, from: 137);
        _c.Guidance.UTurnToolInside = true;
        var same = Turn(field, from: 137);
        Assert.That(plain.Path, Is.Not.Null);
        Assert.That(same.Path, Is.EqualTo(plain.Path));
    }

    [Test]
    public void The_way_of_the_implements_ends_is_red_only_outside_the_field()
    {
        var path = Turn(Field()).Path!;
        Assert.That(TurnPreview.Of(path, _c, Field()), Is.Null);
        _c.Guidance.UTurnPreview = true;
        var shown = TurnPreview.Of(path, _c, Field())!;
        Assert.That(shown.Left, Has.Count.EqualTo(path.Count));
        Assert.That((shown.Left[0].Easting - shown.Right[0].Easting, shown.Left[0].Northing - shown.Right[0].Northing).Item1, Is.EqualTo(-9).Within(0.1));
        double top = shown.Left.Concat(shown.Right).Max(p => p.Northing);
        Assert.That(TurnPreview.Of(path, _c, Field(top - 1))!.LeavesField, Is.True);
        Assert.That(TurnPreview.Of(path, _c, Field(top + 3))!.LeavesField, Is.False);
        _c.Guidance.UTurnStyle = 1;
        Assert.That(TurnPreview.Of(path, _c, Field()), Is.Null);
    }
}
