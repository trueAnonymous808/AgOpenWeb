// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>GPS data lost: after 2 s without position sentences the host switches autosteer
/// and the sections off and raises the flag the client's warning follows; data coming back
/// clears the flag and nothing re-engages by itself.</summary>
[TestFixture]
public class GpsLostTests
{
    private static readonly DateTime T0 = new(2026, 10, 8, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The status loop looks every 100 ms.</summary>
    internal static void Silent(MainViewModel vm, DateTime from, int ms)
    {
        for (int t = 0; t <= ms; t += 100) vm.UpdateGpsLost(false, from.AddMilliseconds(t));
    }

    // The operator, 2026-12-24: the program hitched for a moment, then "GPS lost" and the steering off.
    [Test]
    public void AProgramThatStoodStill_IsNoLostSignal()
    {
        var vm = new MainViewModelBuilder().Build();
        vm.IsSimulatorEnabled = false;
        vm.IsAutoSteerEngaged = true;

        Silent(vm, T0, 300);
        Silent(vm, T0.AddSeconds(4), 500);        // nothing ran in between, then the next sentence is waited for
        vm.UpdateGpsLost(true, T0.AddSeconds(4.6));

        Assert.That(vm.State.Connections.IsGpsLost, Is.False);
        Assert.That(vm.IsAutoSteerEngaged, Is.True);

        Silent(vm, T0.AddSeconds(4.7), 300);
        Silent(vm, T0.AddSeconds(9), MainViewModel.GpsLostAfterMs);   // and a receiver that stays silent is lost
        Assert.That(vm.State.Connections.IsGpsLost, Is.True);
    }

    [Test]
    public void ADroppedPacket_DoesNotRaiseTheFlag()
    {
        var vm = new MainViewModelBuilder().Build();
        vm.IsSimulatorEnabled = false;

        Silent(vm, T0, MainViewModel.GpsLostAfterMs - 100);
        vm.UpdateGpsLost(true, T0.AddMilliseconds(MainViewModel.GpsLostAfterMs + 100)); // the gap is reset by data

        Assert.That(vm.State.Connections.IsGpsLost, Is.False);
    }

    [Test]
    public void TwoSecondsWithoutData_StopsAutosteerAndSections()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSimulatorEnabled = false;
        vm.IsAutoSteerEngaged = true;
        vm.IsSectionMasterOn = true;

        Silent(vm, T0, MainViewModel.GpsLostAfterMs);

        Assert.Multiple(() =>
        {
            Assert.That(vm.State.Connections.IsGpsLost, Is.True);
            Assert.That(vm.IsAutoSteerEngaged, Is.False);
            Assert.That(vm.IsSectionMasterOn, Is.False);
        });
        b.AutoSteerService.Received(1).Disengage();
        b.SectionControlService.Received(1).SetAllSections(SectionButtonState.Off);
    }

    [Test]
    public void DataBack_ClearsTheFlag_AndLeavesAutosteerOff()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSimulatorEnabled = false;
        vm.IsAutoSteerEngaged = true;
        Silent(vm, T0, 5000);
        Assume.That(vm.State.Connections.IsGpsLost, Is.True);

        vm.UpdateGpsLost(true, T0.AddSeconds(6));

        Assert.That(vm.State.Connections.IsGpsLost, Is.False);
        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        b.AutoSteerService.Received(1).Disengage(); // once, on the loss; nothing on the return
    }

    [Test]
    public void StillLost_DoesNotRepeatTheStop()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSimulatorEnabled = false;
        vm.IsSectionMasterOn = true;

        for (int s = 0; s < 10; s++) vm.UpdateGpsLost(false, T0.AddSeconds(s));

        b.SectionControlService.Received(1).SetAllSections(SectionButtonState.Off);
    }

    // #316: a section switched on by its own button or hotkey, with neither master on.
    [Test]
    public void ASectionOnByItsOwnButton_IsSwitchedOffToo()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSimulatorEnabled = false;
        var states = new[] { new SectionControlState { Index = 0 }, new SectionControlState { Index = 1 } };
        states[1].ButtonState = SectionButtonState.On;
        states[1].IsOn = true;
        b.SectionControlService.SectionStates.Returns(states);
        Assume.That(vm.IsSectionMasterOn || vm.IsManualSectionMode, Is.False);

        Silent(vm, T0, MainViewModel.GpsLostAfterMs);

        b.SectionControlService.Received(1).SetAllSections(SectionButtonState.Off);
    }

    [Test]
    public void NothingOn_NothingToSwitchOff()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSimulatorEnabled = false;
        b.SectionControlService.SectionStates.Returns(new[] { new SectionControlState { Index = 0 } });

        Silent(vm, T0, MainViewModel.GpsLostAfterMs);

        b.SectionControlService.DidNotReceive().SetAllSections(Arg.Any<SectionButtonState>());
    }

    // The operator, 2026-12-24: "GPS lost, autosteer off" stood over the map in the simulator.
    [Test]
    public void OnTheSimulator_NothingIsLost()
    {
        var vm = new MainViewModelBuilder().Build();
        vm.IsSimulatorEnabled = true;
        vm.IsAutoSteerEngaged = true;

        for (int s = 0; s < 10; s++) vm.UpdateGpsLost(false, T0.AddSeconds(s));

        Assert.That(vm.State.Connections.IsGpsLost, Is.False);
        Assert.That(vm.IsAutoSteerEngaged, Is.True);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OnlyAReceiverThatWentSilent_IsWarnedOf(bool receiver)
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsSimulatorEnabled = !receiver;
        b.GpsService.IsGpsLive.Returns(receiver);
        vm.UpdateGpsLost(true, T0);
        vm.IsSimulatorEnabled = false;
        b.GpsService.IsGpsLive.Returns(false);

        Silent(vm, T0.AddSeconds(1), 4000);

        Assert.That(vm.State.Connections.IsGpsLost, Is.True);
        Assert.That(vm.State.Connections.IsReceiverLost, Is.EqualTo(receiver));
    }

    /// <summary>A receiver that sees no satellites sends its sentence with no position: the tractor stays where it was, "no
    /// fix" shows at once, nothing is recorded there, its light stays on, and the true reason is told.</summary>
    [Test]
    public void AReceiverWithoutSatellites_LeavesTheTractorWhereItWas_AndIsNamedAsTheReason()
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        var v = vm.State.Vehicle;
        v.UpdateFromGps(new Position { Easting = 100, Northing = 50, Latitude = 43.7, Longitude = -74 }, 4, 20, 0.6, 1);
        vm.IsAutoSteerEngaged = true;
        b.BoundaryRecordingService.IsRecording.Returns(true);
        b.GpsService.HasNoPosition.Returns(true);
        var told = new List<string>();
        vm.FailureReported += told.Add;

        b.GpsService.GpsDataUpdated += Raise.Event<EventHandler<GpsData>>(b.GpsService,
            new GpsData { FixQuality = 0, SatellitesInUse = 0, ImuRoll = 1.5, CurrentPosition = new Position { Latitude = 43.7, Longitude = -74 } });
        b.AutoSteerService.GuidanceLost += Raise.Event();

        Assert.That((v.Easting, v.Northing, v.FixQuality, v.SatelliteCount, v.Roll), Is.EqualTo((100.0, 50.0, 0, 0, 1.5)));
        b.BoundaryRecordingService.DidNotReceive().AddPoint(Arg.Any<double>(), Arg.Any<double>(), Arg.Any<double>());
        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        Assert.That(told, Has.Some.EqualTo("AutoSteer off: the receiver sees no satellites"));
    }

    /// <summary>Pressed with no position coming, AutoSteer went on: the module was told to steer until the check on fresh
    /// guidance took it off a second later.</summary>
    [TestCase(false, "AutoSteer not available - no position from the receiver")]
    [TestCase(true, "AutoSteer not available - the receiver sees no satellites")]
    public void With_no_position_AutoSteer_does_not_go_on_and_says_why(bool blind, string why)
    {
        var b = new MainViewModelBuilder();
        var vm = b.Build();
        vm.IsAutoSteerAvailable = true;
        var told = new List<string>();
        vm.FailureReported += told.Add;
        b.GpsService.HasNoPosition.Returns(blind);
        b.GpsService.IsPositionStale.Returns(true);

        vm.ToggleAutoSteerCommand!.Execute(null);

        Assert.That(vm.IsAutoSteerEngaged, Is.False);
        Assert.That(told, Is.EqualTo(new[] { why }));
        b.AutoSteerService.DidNotReceive().Engage();

        b.GpsService.IsPositionStale.Returns(false);
        vm.ToggleAutoSteerCommand.Execute(null);
        Assert.That(vm.IsAutoSteerEngaged, Is.True);

        b.GpsService.IsPositionStale.Returns(true);
        vm.ToggleAutoSteerCommand.Execute(null);
        Assert.That(vm.IsAutoSteerEngaged, Is.False, "off always, position or not");
    }
}
