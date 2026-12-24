// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.AgShare;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.IsoXml;
using AgOpenWeb.Services.Kml;
using AgOpenWeb.Services.PathPlanning;
using AgOpenWeb.Services.SmartSteering;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>Files from elsewhere, and files cut short: what is right in them is used and nothing of the user's is lost.</summary>
[TestFixture]
public class DamagedFieldFilesTests
{
    private string _dir = null!;

    [SetUp] public void SetUp() => Directory.CreateDirectory(_dir = Path.Combine(Path.GetTempPath(), "aow-damaged-" + Guid.NewGuid().ToString("N")));
    [TearDown] public void TearDown() => Directory.Delete(_dir, true);

    private const string Line = "0.5\n10,20\n30,40\n0\n2\nTrue\n0\n";

    [Test]
    public void ACutOffTrackFile_KeepsTheTracksBeforeTheCut_AndACopy()
    {
        string path = Path.Combine(_dir, TrackFilesService.FileName);
        File.WriteAllText(path, "$TrackLines\nFirst\n" + Line + "Second\n0.5\n10,2");
        var tracks = TrackFilesService.Load(_dir);
        Assert.That(tracks.Select(t => t.Name), Does.Contain("First"));
        Assert.That(Directory.GetFiles(_dir, TrackFilesService.FileName + ".bad-*"), Has.Length.EqualTo(1));
        TrackFilesService.Load(_dir);
        Assert.That(Directory.GetFiles(_dir, "*.bad-*"), Has.Length.EqualTo(1), "one copy of the same damage");
    }

    [Test]
    public void ASoundTrackFile_LeavesNoCopy()
    {
        File.WriteAllText(Path.Combine(_dir, TrackFilesService.FileName), "$TrackLines\nFirst\n" + Line + "Second\n" + Line);
        Assert.That(TrackFilesService.Load(_dir), Has.Count.EqualTo(2));
        Assert.That(Directory.GetFiles(_dir, "*.bad-*"), Is.Empty);
    }

    [Test]
    public void ADamagedHeadlandLineFile_StillOpens()
    {
        File.WriteAllText(Path.Combine(_dir, HeadlandLineSerializer.FileName), "$HeadLines\nA\n1.5\n0\n0\nrubbish\n");
        Assert.That(() => HeadlandLineSerializer.Load(_dir), Throws.Nothing);
        Assert.That(Directory.GetFiles(_dir, "*.bad-*"), Has.Length.EqualTo(1));
    }

    [Test]
    public void AKmlWithPrefixedNames_IsRead_AndPointsOffTheEarthAreLeftOut()
    {
        string path = Path.Combine(_dir, "a.kml");
        File.WriteAllText(path, "<kml:kml xmlns:kml=\"http://www.opengis.net/kml/2.2\"><kml:Polygon><kml:coordinates>\n19.0,47.0,0 19.01,47.0,0 500,47.0,0 19.01,47.01,0 19.0,47.01,0\n</kml:coordinates></kml:Polygon></kml:kml>");
        var read = KmlBoundaryFile.Read(path);
        var ring = read.Polygons.Single();
        Assert.That(ring.All(p => p.Longitude < 20), Is.True);
        Assert.That(ring, Has.Count.GreaterThanOrEqualTo(4));
    }

    private static LocalPlane Plane() => new(new Wgs84(47, 19), new SharedFieldProperties());
    private static XmlNodeList Parts(string xml) { var d = new XmlDocument(); d.LoadXml("<PFD>" + xml + "</PFD>"); return d.DocumentElement!.ChildNodes; }
    private const string Ring = "<PNT C='47.0' D='19.0'/><PNT C='47.004' D='19.0'/><PNT C='47.004' D='19.004'/><PNT C='47.0' D='19.004'/>";
    private const string Hole = "<PNT C='47.001' D='19.001'/><PNT C='47.002' D='19.001'/><PNT C='47.002' D='19.002'/>";

    [Test]
    public void AnIsoXmlFieldWithAHoleInItsOwnOutline_HasBoth_AndAnEmptyOutlineIsPassedOver()
    {
        var b = IsoXmlParserHelpers.ParseBoundaries(Parts($"<PLN A='1'><LSG A='1'></LSG></PLN><PLN A='1'><LSG A='1'>{Ring}</LSG><LSG A='2'>{Hole}</LSG></PLN>"), Plane());
        Assert.That(b, Has.Count.EqualTo(2));
        Assert.That(b[0].Area, Is.GreaterThan(b[1].Area));
    }

    [Test]
    public void AnIsoXmlLineOfOnePointAndADirection_BecomesALine()
    {
        var t = IsoXmlParserHelpers.ParseAllGuidanceLines(Parts("<GGP A='1' B='Tower'><GPN A='1' B='Tower' C='2' G='90'><LSG A='5'><PNT C='47.001' D='19.001'/></LSG></GPN></GGP>"), Plane()).Single();
        Assert.That(t.PtB.Easting - t.PtA.Easting, Is.EqualTo(100).Within(0.01));
        Assert.That(t.PtB.Northing - t.PtA.Northing, Is.EqualTo(0).Within(0.01));
    }

    [TestCase("<PNT C='47.001' D='19.001'/><PNT C='' D='19.002'/>")]
    [TestCase("<PNT C='47.001' D='19.001'/><PNT C='47.001' D='19.001'/>")]
    public void AnIsoXmlLineWithoutADirection_IsNoLine(string points) =>
        Assert.That(IsoXmlParserHelpers.ParseAllGuidanceLines(Parts($"<GGP A='1' B='L'><GPN A='1' B='L' C='1'><LSG A='5'>{points}</LSG></GPN></GGP>"), Plane()), Is.Empty);

    [Test]
    public void TheShortestWayStraightAhead_IsStraight()
    {
        var path = new DubinsPathService(10).GeneratePath(new Vec3(0, 0, 0), new Vec3(0, 50, 0));
        double length = path.Zip(path.Skip(1), (a, b) => Math.Sqrt(Math.Pow(a.Easting - b.Easting, 2) + Math.Pow(a.Northing - b.Northing, 2))).Sum();
        Assert.That(length, Is.LessThan(52), "not once round the circle");
    }

    [TestCase("North: 40 / wet?", "North 40  wet")]
    [TestCase(@"..\..\else", "....else")]
    [TestCase("..", "AgShare")]
    [TestCase("", "AgShare")]
    [TestCase("End. ", "End")]
    public void ACloudFieldsName_MakesASafeFolder(string name, string folder) =>
        Assert.That(AgShareDownloaderService.FolderName(name), Is.EqualTo(folder));

    [Test]
    public void AnotherFieldOfTheSameName_IsNotWrittenOver()
    {
        Guid mine = Guid.NewGuid(), other = Guid.NewGuid();
        string dir = Directory.CreateDirectory(Path.Combine(_dir, "Home")).FullName;
        File.WriteAllText(Path.Combine(dir, "agshare.txt"), mine.ToString());
        File.WriteAllText(Path.Combine(dir, "field.geojson"), "{}");
        Assert.That(AgShareDownloaderService.FolderFor(_dir, "Home", mine), Is.EqualTo(dir));
        Assert.That(AgShareDownloaderService.FolderFor(_dir, "Home", other), Is.EqualTo(dir + " (2)"));
    }

    [Test]
    public void ARenamedImplement_KeepsItsSteering()
    {
        var map = ToolTunes.Read("");
        map["Plough"] = "1;2;3";
        ToolTunes.SetOwnTool(map, "Plough");
        var after = ToolTunes.Read(ToolTunes.Renamed(ToolTunes.Write(map), "Plough", "Big plough"));
        Assert.That(after["Big plough"], Is.EqualTo("1;2;3"));
        Assert.That(after.ContainsKey("Plough"), Is.False);
        Assert.That(ToolTunes.OwnTool(after), Is.EqualTo("Big plough"));
    }

    [TestCase("4807.038", true)]
    [TestCase("48071.038", false)]    // minutes of 71
    [TestCase("480703807.038", false)]
    [TestCase("48N7.038", false)]
    public void ASentenceWhoseAngleIsNone_GivesNoFix(string latitude, bool good)
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        GpsData? got = null;
        var gps = Substitute.For<IGpsService>();
        gps.When(x => x.UpdateGpsData(Arg.Any<GpsData>())).Do(c => got = c.Arg<GpsData>());
        string body = $"PANDA,123456.00,{latitude},N,01131.000,E,4,12,0.9,100,0,5.5,90.0,0,0,0";
        int sum = body.Aggregate(0, (a, c) => a ^ c);
        new NmeaParserServiceFast(gps, ConfigurationStore.Instance).ParseSpan(Encoding.ASCII.GetBytes($"${body}*{sum:X2}"));
        Assert.That(got?.FixQuality ?? 0, Is.EqualTo(good ? 4 : 0));
    }
}
