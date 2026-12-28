// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Models.Track;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>A reversible plough is turned over at every end: it works to the same side of the field both ways, so its offset is to the
/// right of the tractor going and to the left coming back.</summary>
[TestFixture]
public class ReversiblePloughTests
{
    private const double D = Math.PI / 180;

    [Test]
    public void The_tractor_drives_the_same_side_of_the_pass_both_ways()
    {
        var tool = new ToolConfig { Offset = 0.9, IsReversible = true };
        Assert.That(PassGeometry.ToolShift(tool, true), Is.EqualTo(0.9));
        Assert.That(PassGeometry.ToolShift(tool, false), Is.EqualTo(0.9));
        tool.IsReversible = false;
        Assert.That(PassGeometry.ToolShift(tool, false), Is.EqualTo(-0.9));
    }

    [Test]
    public void On_a_line_it_is_turned_over_within_the_turn_and_back_in_the_next()
    {
        var side = new PloughSide();
        double line = 159 * D;
        Assert.That(side.Step(true, line, line, 0), Is.False);
        var over = new List<int>();
        bool was = false;
        // up the first pass, round to the right, down the second, round to the left
        for (int a = 0; a <= 180; a++) if (side.Step(true, line, line + a * D, 0.2) != was) { was = !was; over.Add(a); }
        for (int a = 180; a >= 0; a--) if (side.Step(true, line, line + a * D, 0.2) != was) { was = !was; over.Add(a); }
        Assert.That(over, Has.Count.EqualTo(2));
        Assert.That(over[0], Is.InRange(91, 105));
        Assert.That(over[1], Is.InRange(75, 89));
    }

    [Test]
    public void Standing_square_to_the_line_does_not_turn_it_to_and_fro()
    {
        var side = new PloughSide();
        side.Step(true, 0, 0, 0);
        int turned = 0; bool was = false;
        for (int i = 0; i < 200; i++) if (side.Step(true, 0, (90 + (i % 2 == 0 ? 5 : -5)) * D, 0) != was) { was = !was; turned++; }
        Assert.That(turned, Is.Zero);
    }

    [Test]
    public void With_no_line_the_way_first_driven_counts_and_follows_a_bend()
    {
        var side = new PloughSide();
        double h = 0.3;
        for (int i = 0; i < 1000; i++, h += 0.12 * D) Assert.That(side.Step(true, null, h, 0.2), Is.False, $"{i * 0.2:F0} m along");   // 120 degrees round in 200 m
        for (int a = 0; a < 180; a += 2) side.Step(true, null, h + a * D, 0.2);
        Assert.That(side.Step(true, null, h + Math.PI, 0.2), Is.True, "back beside it");
        for (int i = 0; i < 1000; i++, h -= 0.12 * D) Assert.That(side.Step(true, null, h + Math.PI, 0.2), Is.True, $"{i * 0.2:F0} m back");
    }

    [Test]
    public void An_implement_that_is_not_reversible_is_never_turned_over()
    {
        var side = new PloughSide();
        Assert.That(side.Step(true, 0, Math.PI, 0), Is.True);
        Assert.That(side.Step(false, 0, Math.PI, 0), Is.False);
        Assert.That(new ToolConfig { Offset = 0.9 }.OffsetFor(true), Is.EqualTo(0.9));
    }

    [Test]
    public void In_a_turn_the_plough_swings_to_its_other_side()
    {
        // half round to the right, from north to south, 6 m radius
        var turn = Enumerable.Range(0, 37).Select(i => { double a = i * 5 * D; return new Vec3(6 - 6 * Math.Cos(a), 6 * Math.Sin(a), a); }).ToList();
        for (int i = 1; i <= 8; i++) { turn.Insert(0, new Vec3(0, -i * 0.5, 0)); turn.Add(new Vec3(12, -i * 0.5, Math.PI)); }
        var plough = new ToolGeometry(ToolMount.RearFixed, 2.7, 0.9, -1, 0, 0, 0, 0, Reversible: true, FieldAlong: 0);
        var swept = ImplementSweptPath.Compute(turn, plough);
        double Middle(int i) => (swept.LeftEdge[i].Easting + swept.RightEdge[i].Easting) / 2;
        Assert.That(Middle(0) - turn[0].Easting, Is.EqualTo(0.9).Within(0.01), "right of the tractor, going north");
        Assert.That(Middle(turn.Count - 1) - turn[^1].Easting, Is.EqualTo(0.9).Within(0.01), "still to the east, going south");
    }
}
