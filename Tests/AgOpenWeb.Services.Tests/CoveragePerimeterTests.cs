// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The worked-area perimeter the web client strokes over the coverage raster
/// (CoverageMapService.GetCoveragePerimeter).
/// </summary>
[TestFixture, NonParallelizable]
public class CoveragePerimeterTests
{
    private static CoverageMapService PaintStrip(double e0, double e1, double n0, double n1)
    {
        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var svc = new CoverageMapService(store);
        svc.SetFieldBounds(-100, 100, -100, 100);
        svc.StartMapping(0, new Vec2(e0, n0), new Vec2(e1, n0));
        for (double n = n0 + 1; n <= n1; n += 1)
            svc.AddCoveragePoint(0, new Vec2(e0, n), new Vec2(e1, n));
        svc.StopMapping(0);
        return svc;
    }

    [Test]
    public void Perimeter_line_is_half_a_stroke_inside_the_swept_edge()
    {
        // The client strokes the line 0.6 m wide: on the edge itself it painted 0.3 m past
        // each end of the tool (#325).
        var lines = PaintStrip(10, 16, 0, 20).GetCoveragePerimeter();

        Assert.That(lines, Has.Count.EqualTo(2));
        var eastings = lines.SelectMany(l => l).Select(p => p.Easting).Distinct().OrderBy(e => e).ToArray();
        Assert.That(eastings, Is.EqualTo(new[] { 10.3, 15.7 }).Within(1e-9));
    }

    /// <summary>
    /// The edge goes to every screen again and again: with a point every two metres it was half a megabyte twice a second at the
    /// end of a day, and a weak computer fell behind.
    /// </summary>
    [Test]
    public void A_straight_edge_is_a_few_points_and_a_bend_stays_within_five_centimetres()
    {
        Assert.That(PaintStrip(10, 16, -80, 80).GetCoveragePerimeter().Select(l => l.Count), Is.All.EqualTo(2));

        var store = new ConfigurationStore();
        ConfigurationStore.SetInstance(store);
        var svc = new CoverageMapService(store);
        svc.SetFieldBounds(-10, 220, -10, 220);
        Vec2 At(double r, double a) => new(r * Math.Sin(a), r * Math.Cos(a));
        svc.StartMapping(0, At(200, 0), At(206, 0));
        for (double a = 0.01; a < 1.5; a += 0.01) svc.AddCoveragePoint(0, At(200, a), At(206, a));
        svc.StopMapping(0);

        var inner = svc.GetCoveragePerimeter().MinBy(l => l.Max(p => p.GetLength()))!;
        Assert.That(inner, Has.Count.LessThan(100), "points of 150");
        for (int i = 1; i < inner.Count; i++)
        {
            var mid = new Vec2((inner[i - 1].Easting + inner[i].Easting) / 2, (inner[i - 1].Northing + inner[i].Northing) / 2);
            Assert.That(mid.GetLength(), Is.EqualTo(200.3).Within(0.055), "the 5 cm, and the chord of the points two metres apart");
        }
        Assert.That(inner[0].GetLength(), Is.EqualTo(200.3).Within(1e-6));
        Assert.That(Math.Atan2(inner[^1].Easting, inner[^1].Northing), Is.GreaterThan(1.48), "to its end");
    }

    [Test]
    public void Perimeter_of_a_section_narrower_than_the_stroke_runs_down_its_middle()
    {
        var lines = PaintStrip(10, 10.4, 0, 20).GetCoveragePerimeter();

        Assert.That(lines.SelectMany(l => l).Select(p => p.Easting), Is.All.EqualTo(10.2).Within(1e-9));
    }
}
