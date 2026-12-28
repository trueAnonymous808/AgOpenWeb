// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.Section;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// A boundary recorded round a bend is thinned to fewer points, and the straight line between two of them cuts the
/// bend. What it cuts off has to stay well under what "Off outside boundary" lets a section's end be over the
/// boundary: at 0.10 m against 0.05 m the outermost section stayed shut along the bends of a lap driven with the
/// boom's end on the boundary, a strip a section wide (field jobs P3 to P6, EDGE-NOT-SPRAYED).
/// </summary>
[TestFixture]
public class RecordedBoundaryBendTests
{
    private static List<BoundaryPoint> Recorded(double radius)
    {
        int n = (int)Math.Ceiling(2 * Math.PI * radius);   // a point about every metre, as a boundary is recorded
        var ring = new List<BoundaryPoint>(n);
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            ring.Add(new BoundaryPoint(radius * Math.Sin(a), radius * Math.Cos(a), 0));
        }
        return ring;
    }

    // The furthest the ring lies inside the circle it was recorded on.
    private static double CutOff(List<BoundaryPoint> ring, double radius)
    {
        double most = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            var a = ring[i]; var b = ring[(i + 1) % ring.Count];
            most = Math.Max(most, radius - Math.Sqrt(Math.Pow((a.Easting + b.Easting) / 2, 2) + Math.Pow((a.Northing + b.Northing) / 2, 2)));
        }
        return most;
    }

    [TestCase(20)]
    [TestCase(60)]
    [TestCase(150)]
    [TestCase(400)]
    public void ThinningLeavesRoomUnderTheEdgeLeeway(double radius)
    {
        var ring = BoundaryResolution.Normalize(Recorded(radius));
        double cut = CutOff(ring, radius);
        TestContext.Out.WriteLine($"radius {radius:0} m: {Recorded(radius).Count} points to {ring.Count}, cuts off {cut * 100:0.0} cm");
        Assert.That(cut, Is.LessThan(SectionControlService.EdgeLeewayM * 0.7));
        Assert.That(ring.Count, Is.LessThan(Recorded(radius).Count / 2 + 2), "it is still thinned");
    }

    /// <summary>The boundary is thinned again each time its field is opened: nothing more may go.</summary>
    [Test]
    public void OpeningTheFieldAgainAndAgainCutsNoMoreOff()
    {
        var ring = BoundaryResolution.Normalize(Recorded(150));
        int first = ring.Count;
        for (int i = 0; i < 10; i++) ring = BoundaryResolution.Normalize(ring);
        Assert.That(ring, Has.Count.EqualTo(first));
        Assert.That(CutOff(ring, 150), Is.LessThan(SectionControlService.EdgeLeewayM * 0.7));
    }
}
