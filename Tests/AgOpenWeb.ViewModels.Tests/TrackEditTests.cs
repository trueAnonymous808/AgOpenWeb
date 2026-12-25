// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>The Draw AB window's OK: everything it holds in one command (AgOpenGPS FormABDraw).</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class TrackEditTests
{
    private MainViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        ConfigurationStore.Instance.NumSections = 1;
        ConfigurationStore.Instance.Tool.SetSectionWidth(0, 600);
        _vm = new MainViewModelBuilder().Build();
        var bnd = new Boundary
        {
            OuterBoundary = new BoundaryPolygon
            {
                Points = new List<BoundaryPoint> { new(0, 0, 0), new(100, 0, 0), new(100, 200, 0), new(0, 200, 0) }
            }
        };
        bnd.OuterBoundary.UpdateBounds();
        _vm.State.Field.CurrentBoundary = bnd;
        _vm.IsFieldOpen = true;
        _vm.SavedTracks.Add(Track.FromABLine("one", new Vec3(20, 0, 0), new Vec3(20, 200, 0)));
        _vm.SavedTracks.Add(Track.FromCurve("two", Enumerable.Range(0, 11).Select(i => new Vec3(50, 50 + 10 * i, 0)).ToList(), isClosed: false));
        _vm.SelectedTrack = _vm.SavedTracks[0];
    }

    private void Apply(string json)
    {
        var edit = TrackEdit.Parse(json);
        Assert.That(edit, Is.Not.Null, "the command is read");
        TrackEditor.Apply(_vm, edit!);
    }

    private const string One = """{"was":"one","at":0,"name":"one","vis":true,"active":false}""";
    private const string Two = """{"was":"two","at":1,"name":"two","vis":true,"active":false}""";

    [Test]
    public void ANewAbLineRunsThroughTheTapsAndIsTheActiveOne()
    {
        Apply($$"""{"lines":[{{One}},{{Two}},{"name":"AB 90.0°","vis":true,"active":true,"kind":"ab","ring":0,"p":[0,50,100,50]}]}""");

        var made = _vm.SelectedTrack!;
        Assert.That(_vm.SavedTracks, Has.Count.EqualTo(3));
        Assert.That(made.Name, Is.EqualTo("AB 90.0°"));
        Assert.That(made.Points.Select(p => p.Northing), Is.All.EqualTo(50).Within(1e-6));
        Assert.That(made.Points[0].Easting, Is.LessThan(-10));
        Assert.That(made.Points[^1].Easting, Is.GreaterThan(110));
    }

    [Test]
    public void ANewCurveGoesTheWayRoundThatWasPicked()
    {
        Apply("""{"lines":[{"name":"Cu","vis":true,"active":true,"kind":"curve","ring":0,"p":[0,50,0,150,100,100]}]}""");
        var far = _vm.SelectedTrack!;
        Assert.That(far.Name, Is.EqualTo("Cu"));
        Assert.That(far.Points.Max(p => p.Easting), Is.GreaterThan(95));
    }

    [Test]
    public void TheWholeBoundaryIsAClosedCurve()
    {
        Apply("""{"lines":[{"name":"Boundary Curve","vis":true,"active":true,"kind":"ring","ring":0,"p":[]}]}""");
        Assert.That(_vm.SelectedTrack!.IsClosed, Is.True);
    }

    [Test]
    public void ARingTheFieldHasNotIsRefused()
    {
        Apply("""{"lines":[{"name":"x","vis":true,"active":true,"kind":"ring","ring":3,"p":[]}]}""");
        Assert.That(_vm.SavedTracks, Has.Count.EqualTo(2));
    }

    [Test]
    public void DeleteRenameAndNamesSwapped()
    {
        Apply($$"""{"lines":[{"was":"two","at":1,"name":"one","vis":true,"active":true},{"was":"one","at":0,"del":true}]}""");
        Assert.That(_vm.SavedTracks.Select(t => t.Name), Is.EqualTo(new[] { "one" }));
        Assert.That(_vm.SelectedTrack!.IsCurve, Is.True);
    }

    [Test]
    public void OfTwoWithOneNameTheOneAtThatPlaceGoes()
    {
        _vm.SavedTracks.Add(Track.FromABLine("one", new Vec3(80, 0, 0), new Vec3(80, 200, 0)));
        Apply($$"""{"lines":[{{One}},{{Two}},{"was":"one","at":2,"del":true}]}""");
        Assert.That(_vm.SavedTracks, Has.Count.EqualTo(2));
        Assert.That(_vm.SavedTracks[0].Points[0].Easting, Is.EqualTo(20));
    }

    [Test]
    public void ACurveIsMadeLongerAtTheEndPressed()
    {
        Apply($$"""{"lines":[{{One}},{"was":"two","at":1,"name":"two","vis":true,"active":true,"a":1,"b":2}]}""");
        var pts = _vm.SelectedTrack!.Points;
        Assert.That(pts[0].Northing, Is.EqualTo(50 - 49).Within(0.01));
        Assert.That(pts[^1].Northing, Is.EqualTo(150 + 98).Within(0.01));
    }

    [Test]
    public void AHiddenLineIsNotFollowed_TheNextShownOneIs()
    {
        Apply($$"""{"lines":[{"was":"one","at":0,"name":"one","vis":false,"active":true},{{Two}}]}""");
        Assert.That(_vm.SavedTracks[0].IsVisible, Is.False);
        Assert.That(_vm.SelectedTrack!.Name, Is.EqualTo("two"));

        Apply("""{"lines":[{"was":"one","at":0,"name":"one","vis":false,"active":true},{"was":"two","at":1,"name":"two","vis":false}]}""");
        Assert.That(_vm.SelectedTrack, Is.Null);
    }

    [Test]
    public void SteeringGoesOffWhenAnotherLineIsChosen_AndStaysOnTheSameOne()
    {
        _vm.IsAutoSteerEngaged = true;
        Apply($$"""{"lines":[{"was":"one","at":0,"name":"first","vis":true,"active":true},{{Two}}]}""");
        Assert.That(_vm.IsAutoSteerEngaged, Is.True, "renamed only");
        Assert.That(_vm.SelectedTrack!.Name, Is.EqualTo("first"));

        Apply("""{"lines":[{"was":"first","at":0,"name":"first","vis":true},{"was":"two","at":1,"name":"two","vis":true,"active":true}]}""");
        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
        Assert.That(_vm.SelectedTrack!.Name, Is.EqualTo("two"));
    }

    [TestCase("")]
    [TestCase("[]")]
    [TestCase("{}")]
    [TestCase("""{"lines":[{"name":"x"}]}""")]
    [TestCase("""{"lines":[{"name":"x","kind":"ab","p":[1,2,3]}]}""")]
    [TestCase("""{"lines":[{"name":"x","kind":"curve","p":[1,2,3,4,5]}]}""")]
    [TestCase("""{"lines":[{"name":"x","kind":"ab","p":[1,2,3,1e999]}]}""")]
    [TestCase("""{"lines":[{"name":7,"was":"one"}]}""")]
    [TestCase("""{"lines":[null]}""")]
    public void WhatIsNotAsItShouldBeIsNotRead(string json) => Assert.That(TrackEdit.Parse(json), Is.Null);
}
