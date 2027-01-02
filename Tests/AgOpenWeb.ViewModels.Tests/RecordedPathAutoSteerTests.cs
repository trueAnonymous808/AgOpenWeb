// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Track;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A played recorded route is a line AutoSteer can follow (P7, as AgOpenGPS steers the module
/// along it): with no track, AutoSteer engages while the route plays; the GPS pipeline gets the
/// approach and the route together; starting and stopping playback turn AutoSteer off.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class RecordedPathAutoSteerTests
{
    private static (MainViewModel vm, MainViewModelBuilder b) Playing()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        var pts = new List<RecPathPoint>();
        for (int i = 0; i < 200; i++) pts.Add(new RecPathPoint(0, 20 + i * 0.5, 0, 8, true));
        vm.State.RecordedPath.RecordedPoints = pts;
        vm.State.Vehicle.Easting = 0; vm.State.Vehicle.Northing = 0; vm.State.Vehicle.Heading = 0;
        vm.PlayRecordedPathCommand!.Execute(null);
        Assert.That(vm.State.RecordedPath.IsDrivingRecordedPath, Is.True, "playback started");
        return (vm, b);
    }

    [Test]
    public void AutoSteer_engages_on_a_playing_route_with_no_track()
    {
        var (vm, b) = Playing();
        Assert.That(vm.SelectedTrack, Is.Null);
        Assert.That(vm.IsAutoSteerAvailable, Is.True);
        vm.ToggleAutoSteerCommand!.Execute(null);
        Assert.That(vm.IsAutoSteerEngaged, Is.True);
        b.GpsPipelineService.Received().SetRecordedPathGuidance(Arg.Is<IReadOnlyList<Vec3>?>(p => p != null && p.Count >= 2), Arg.Is<IReadOnlyList<Vec3>?>(p => p != null && p.Count == 200), Arg.Any<int>());
    }

    [Test]
    public void Stopping_playback_turns_AutoSteer_off_and_takes_the_route_away()
    {
        var (vm, b) = Playing();
        vm.ToggleAutoSteerCommand!.Execute(null);
        vm.StopPlaybackCommand!.Execute(null);
        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        Assert.That(vm.IsAutoSteerAvailable, Is.False, "no track, no route");
        b.GpsPipelineService.Received().SetRecordedPathGuidance(null, null, 0);
    }

    /// <summary>On the route itself: sections recorded on from 20 m to 60 m, off to 90 m and on again from there.</summary>
    private static (MainViewModel vm, MainViewModelBuilder b) OnTheRoute()
    {
        var (vm, b) = Playing();
        var r = vm.State.RecordedPath;
        for (int i = 80; i < 140; i++) r.RecordedPoints[i] = new RecPathPoint(0, 20 + i * 0.5, 0, 8, false);
        (r.IsFollowingDubinsToPath, r.IsFollowingRecPath) = (false, true);
        return (vm, b);
    }

    private static void Drive(MainViewModel vm, double from, double to)
    {
        for (double n = from; n <= to; n += 0.5) { vm.State.Vehicle.Northing = n; vm.UpdateRecordedPathPlayback(); }
    }

    [Test]
    public void The_sections_follow_the_recorded_ones_where_those_change()
    {
        var (vm, _) = OnTheRoute();
        Drive(vm, 20, 30);
        Assert.That(vm.IsSectionMasterOn, Is.True);
        Drive(vm, 30, 65);
        Assert.That(vm.IsSectionMasterOn, Is.False);
        Drive(vm, 65, 95);
        Assert.That(vm.IsSectionMasterOn, Is.True);
    }

    /// <summary>Switched off by the operator, or as the GPS was lost, the sections came on again at the next fix.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public void Sections_switched_off_while_a_route_plays_stay_off_until_the_recorded_ones_change(bool gpsLost)
    {
        var (vm, _) = OnTheRoute();
        vm.IsSimulatorEnabled = false;
        Drive(vm, 20, 30);
        if (gpsLost) GpsLostTests.Silent(vm, new DateTime(2026, 5, 1, 8, 0, 0), 2500);
        else vm.ToggleSectionMasterCommand!.Execute(null);
        Assert.That(vm.IsSectionMasterOn, Is.False);
        Drive(vm, 30.5, 55);
        Assert.That(vm.IsSectionMasterOn, Is.False, "not by itself");
        Drive(vm, 55, 95);
        Assert.That(vm.IsSectionMasterOn, Is.True, "where it was switched on as it was recorded");
    }

    /// <summary>The last screen gone: the sections went off, and on again at the next fix, with nobody to stop them.</summary>
    [Test]
    public void With_control_ended_the_route_stops_and_the_sections_stay_off()
    {
        var (vm, _) = OnTheRoute();
        Drive(vm, 20, 30);
        vm.ToggleAutoSteerCommand!.Execute(null);
        vm.OnBrowserControlEnded("the screen in control was closed", involuntary: true);
        Drive(vm, 30.5, 110);
        Assert.Multiple(() =>
        {
            Assert.That(vm.State.RecordedPath.IsDrivingRecordedPath, Is.False);
            Assert.That(vm.IsAutoSteerEngaged, Is.False);
            Assert.That(vm.IsSectionMasterOn, Is.False);
            Assert.That(vm.ControlLostNotice, Does.StartWith("AutoSteer and the sections turned off at"));
        });
    }
}
