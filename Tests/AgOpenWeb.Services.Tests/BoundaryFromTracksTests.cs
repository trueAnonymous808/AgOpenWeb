// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.AgShare;
using TrackModel = AgOpenWeb.Models.Track.Track;

namespace AgOpenWeb.Services.Tests;

/// <summary>A boundary built from tracks: cut where they cross, and refused when they don't go all the way round.</summary>
[TestFixture]
public class BoundaryFromTracksTests
{
    private static TrackModel Line(double e1, double n1, double e2, double n2) => new()
    {
        Type = TrackType.ABLine, Points = new List<Vec3> { new(e1, n1, 0), new(e2, n2, 0) },
    };

    private static double AreaHa(BoundaryPolygon? ring)
    {
        if (ring == null) return 0;
        double sum = 0;
        for (int i = 0; i < ring.Points.Count; i++)
        {
            var a = ring.Points[i];
            var b = ring.Points[(i + 1) % ring.Points.Count];
            sum += a.Easting * b.Northing - b.Easting * a.Northing;
        }
        return Math.Abs(sum) / 2 / 10000;
    }

    private static BoundaryPolygon? Build(params TrackModel[] tracks) => new BoundaryBuilderService().BuildBoundaryFromTracks(tracks.ToList());

    [Test]
    public void FourCrossingLines_MakeTheField() =>
        Assert.That(AreaHa(Build(Line(-10, 0, 210, 0), Line(200, -10, 200, 110), Line(210, 100, -10, 100), Line(0, 110, 0, -10))), Is.EqualTo(2.0).Within(0.02));

    [Test]
    public void ACurveRoundThreeSides_IsCutWhereItIsCrossed()
    {
        // down the left side, along the bottom, up the right side; one line closes the top
        var points = new List<Vec3>();
        for (int n = 100; n > 0; n--) points.Add(new Vec3(0, n, 0));
        for (int e = 0; e < 200; e++) points.Add(new Vec3(e, 0, 0));
        for (int n = 0; n <= 100; n++) points.Add(new Vec3(200, n, 0));
        var curve = new TrackModel { Type = TrackType.Curve, Points = points };
        Assert.That(AreaHa(Build(curve, Line(-10, 90, 210, 90))), Is.EqualTo(1.8).Within(0.02));
    }

    [Test]
    public void AFieldWithAGap_IsRefused() =>
        Assert.That(Build(Line(-10, 0, 210, 0), Line(200, -10, 200, 110), Line(210, 100, -10, 100)), Is.Null);
}

/// <summary>AgShare's "download all" keeps a field made here that has the same name.</summary>
[TestFixture]
public class AgShareLocalFieldTests
{
    private string _dir = "";

    [SetUp]
    public void MakeFolder() => _dir = Directory.CreateTempSubdirectory("aow_agshare_").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_dir, true);

    [TestCase("field.geojson")]
    [TestCase("Field.txt")]
    public void AFieldMadeHere_IsThere(string file)
    {
        Assert.That(AgShareDownloaderService.HasLocalField(_dir, Guid.NewGuid()), Is.False);
        File.WriteAllText(Path.Combine(_dir, file), "made here, never shared");
        Assert.That(AgShareDownloaderService.HasLocalField(_dir, Guid.NewGuid()), Is.True);
    }

    [Test]
    public void AFieldDownloadedBefore_IsThere()
    {
        var id = Guid.NewGuid();
        File.WriteAllText(Path.Combine(_dir, "agshare.txt"), id.ToString());
        Assert.That(AgShareDownloaderService.HasLocalField(_dir, id), Is.True);
        Assert.That(AgShareDownloaderService.HasLocalField(_dir, Guid.NewGuid()), Is.False);
    }
}
