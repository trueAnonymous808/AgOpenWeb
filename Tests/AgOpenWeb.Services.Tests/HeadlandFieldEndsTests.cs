// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Headland;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>The strip for the U-turns: only the ends across the lines are left, the sides are worked to the boundary.</summary>
[TestFixture]
public class HeadlandFieldEndsTests
{
    // the corners joined with a point every step metres, as a driven boundary has them
    private static BoundaryPolygon Field(double step, params (double E, double N)[] corners)
    {
        var points = new List<BoundaryPoint>();
        for (int i = 0; i < corners.Length; i++)
        {
            var (a, b) = (corners[i], corners[(i + 1) % corners.Length]);
            double len = Math.Sqrt((b.E - a.E) * (b.E - a.E) + (b.N - a.N) * (b.N - a.N));
            int parts = Math.Max(1, (int)(len / step));
            for (int k = 0; k < parts; k++)
                points.Add(new BoundaryPoint(a.E + (b.E - a.E) * k / parts, a.N + (b.N - a.N) * k / parts, Math.Atan2(b.E - a.E, b.N - a.N)));
        }
        return new BoundaryPolygon { Points = points };
    }

    private static double Area(List<Vec3> ring)
    {
        double sum = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Count]);
            sum += a.Easting * b.Northing - b.Easting * a.Northing;
        }
        return Math.Abs(sum / 2);
    }

    private static (int Ends, double Area) Build(BoundaryPolygon field, double heading, double offset)
    {
        var segments = HeadlandFieldEnds.Segments(field, heading, offset, 1);
        var (line, cuts) = HeadlandSegmentBuilder.Build(segments, field, NullLogger.Instance);
        Assert.That(cuts, Is.EqualTo(segments.Count), "every end cuts its strip off");
        return (segments.Count, Area(line));
    }

    [TestCase(1000)]
    [TestCase(2)]
    public void A_rectangle_loses_a_strip_at_both_ends_only(double step)
    {
        var field = Field(step, (0, 0), (200, 0), (200, 400), (0, 400));
        Assert.That(Build(field, 0, 18).Ends, Is.EqualTo(2));
        Assert.That(Build(field, 0, 18).Area, Is.EqualTo(200 * (400 - 36)).Within(20));
        Assert.That(Build(field, Math.PI / 2, 18).Area, Is.EqualTo(400 * (200 - 36)).Within(20), "the lines the other way: the other sides are the ends");
    }

    [Test]
    public void A_slanted_end_gets_the_same_depth_square_to_it()
    {
        var field = Field(3, (0, 0), (200, 0), (200, 400), (0, 300));
        double slanted = Math.Sqrt(200 * 200 + 100 * 100);
        var (ends, area) = Build(field, 0, 12);
        Assert.That(ends, Is.EqualTo(2));
        // (the strip along the slant, near enough: its two corners differ by what the one gains and the other loses)
        Assert.That(area, Is.EqualTo(200 * 350 - 200 * 12 - slanted * 12).Within(120));
    }

    [Test]
    public void The_end_inside_an_L_shaped_field_does_not_cut_the_long_part()
    {
        var field = Field(4, (0, 0), (300, 0), (300, 150), (150, 150), (150, 400), (0, 400));
        var (ends, area) = Build(field, 0, 12);
        Assert.That(ends, Is.EqualTo(3));
        Assert.That(area, Is.EqualTo(300 * 150 + 150 * 250 - 12 * (300 + 150 + 150)).Within(400));
    }

    [Test]
    public void A_kink_on_a_side_is_no_field_end()
    {
        var field = Field(1000, (0, 0), (200, 0), (200, 200), (202, 200.5), (202, 400), (0, 400));
        Assert.That(HeadlandFieldEnds.Segments(field, 0, 12, 1), Has.Count.EqualTo(2));
    }
}
