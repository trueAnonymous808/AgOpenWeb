// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>A driven path (a contour, a recorded route) without the noise of its fixes, and without its bends cut.</summary>
[TestFixture]
public class SmoothedPathTests
{
    // straight on for 40 m, a quarter round, straight on; a point every metre
    private static List<Vec3> Path(double radius, double noiseM)
    {
        var random = new Random(5);
        double e = 0, n = 0, h = 0;
        var path = new List<Vec3>();
        for (double gone = 0; gone < 80 + radius * Math.PI / 2; gone++)
        {
            double Noise() => noiseM * (random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 2;
            path.Add(new Vec3(e + Noise(), n + Noise(), h));
            if (gone >= 40 && h < Math.PI / 2 - 1e-6) h += 1 / radius;
            e += Math.Sin(h); n += Math.Cos(h);
        }
        return path;
    }

    private static double WorstCurvatureError(IReadOnlyList<Vec3> path, IReadOnlyList<Vec3> real)
    {
        var a = path.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
        var b = real.Select(p => new Vec2(p.Easting, p.Northing)).ToList();
        double worst = 0;
        for (double s = 10; s < 70; s += 0.5) worst = Math.Max(worst, Math.Abs(PathAhead.MeanCurvature(a, s, s + 3) - PathAhead.MeanCurvature(b, s, s + 3)));
        return worst;
    }

    [Test]
    public void The_noise_of_the_fixes_goes_out_of_the_bends_measured()
    {
        var real = Path(40, 0);
        var driven = Path(40, 0.02);

        double before = WorstCurvatureError(driven, real), after = WorstCurvatureError(PathAhead.Smoothed(driven), real);

        Assert.That(after, Is.LessThan(before / 2), $"{before:F4} before");
    }

    [TestCase(8), TestCase(30)]
    public void The_points_put_between_those_of_a_route_lie_on_its_bend(double radius)
    {
        var real = Path(radius, 0);
        var points = real.Where((_, i) => i % 2 == 0).ToList();   // a route is recorded with a point every two metres
        var dense = new List<Vec3>(points);

        PathAhead.Densify(dense);

        double Turn(List<Vec3> p) => Enumerable.Range(1, p.Count - 2).Max(i => Math.Abs(PathAhead.Wrap(
            Math.Atan2(p[i + 1].Easting - p[i].Easting, p[i + 1].Northing - p[i].Northing) - Math.Atan2(p[i].Easting - p[i - 1].Easting, p[i].Northing - p[i - 1].Northing))));
        Assert.That(Turn(dense), Is.LessThan(Turn(points) / 2), "the heading's step from point to point");
        foreach (var p in points) Assert.That(dense.Any(d => d.Easting == p.Easting && d.Northing == p.Northing), "the route's own points stay");
        foreach (var p in real.Take(real.Count - 1)) Assert.That(dense.Min(d => Math.Sqrt((d.Easting - p.Easting) * (d.Easting - p.Easting) + (d.Northing - p.Northing) * (d.Northing - p.Northing))), Is.LessThan(0.26));
        for (int i = 1; i < dense.Count; i++) Assert.That(Math.Sqrt(Math.Pow(dense[i].Easting - dense[i - 1].Easting, 2) + Math.Pow(dense[i].Northing - dense[i - 1].Northing, 2)), Is.InRange(0.1, 0.6));
    }

    [TestCase(8), TestCase(12), TestCase(30)]
    public void A_bend_is_not_cut(double radius)
    {
        var real = Path(radius, 0);
        var smooth = PathAhead.Smoothed(real);

        Assert.That(smooth, Has.Count.EqualTo(real.Count));
        double worst = real.Zip(smooth, (a, b) => Math.Sqrt(Math.Pow(a.Easting - b.Easting, 2) + Math.Pow(a.Northing - b.Northing, 2))).Max();
        Assert.That(worst, Is.LessThan(0.03));
        Assert.That((smooth[0].Easting, smooth[0].Northing), Is.EqualTo((real[0].Easting, real[0].Northing)));
        Assert.That((smooth[^1].Easting, smooth[^1].Northing), Is.EqualTo((real[^1].Easting, real[^1].Northing)));
    }

    [Test]
    public void Points_in_one_place_and_short_paths_do_no_harm()
    {
        var same = Enumerable.Repeat(new Vec3(3, 4, 1), 12).ToList();
        Assert.That(PathAhead.Smoothed(same), Is.All.Matches<Vec3>(p => p.Easting == 3 && p.Northing == 4));
        Assert.That(PathAhead.Smoothed(new List<Vec3>()), Is.Empty);
        Assert.That(PathAhead.Smoothed(Path(10, 0).Take(3).ToList()), Has.Count.EqualTo(3));
    }
}
