// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// #106: the work / steer switch settings were read by nothing — nothing fed PGN 253's switch
/// bits to ModuleCommunicationService or called its CheckSwitches. Now each GPS cycle does,
/// like AgOpenGPS (CModuleComm.CheckWorkAndSteerSwitch). Edge-triggered, as there.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore singleton.
public class WorkSwitchTests
{
    private MainViewModelBuilder _builder = null!;
    private MainViewModel _vm = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _builder = new MainViewModelBuilder();
        _builder.ModuleCommunicationService = new ModuleCommunicationService(ConfigurationStore.Instance);
        _vm = _builder.Build();
    }

    // PGN 253 byte 11 bit 0 is the work switch, active low: closed → bit 0 = 0, which the
    // parser stores as WorkSwitchActive = true.
    private void WorkSwitch(bool closed) => Module(workClosed: closed, moduleSteering: false);

    // PGN 253 byte 11 bit 1 is the module's steer-switch state: 1 = not steering. The parser
    // stores the raw bit as SteerSwitchActive.
    private void ModuleSteering(bool steering) => Module(workClosed: false, moduleSteering: steering);

    private void Module(bool workClosed, bool moduleSteering)
    {
        _builder.AutoSteerService.LastSteerData.Returns(new SteerModuleData(
            ActualSteerAngle: 0, ImuHeading: 0, ImuRoll: 0, WorkSwitchActive: workClosed,
            SteerSwitchActive: !moduleSteering, RemoteButtonPressed: false, VwasFusionActive: false, PwmDisplay: 0));
        typeof(MainViewModel).GetMethod("UpdateModuleSwitches", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(_vm, null);
    }

    private void WithTrack() => _vm.SelectedTrack = new AgOpenWeb.Models.Track.Track
    {
        Name = "AB",
        Points = new List<AgOpenWeb.Models.Base.Vec3> { new(0, 0, 0), new(0, 100, 0) },
    };

    [Test]
    public void WorkSwitch_TurnsAutoSectionsOnAndOff()
    {
        var tool = ConfigurationStore.Instance.Tool;
        tool.IsWorkSwitchEnabled = true;
        tool.IsWorkSwitchActiveLow = true;
        tool.IsWorkSwitchManualSections = false;

        WorkSwitch(closed: false);
        Assert.That(_vm.IsSectionMasterOn, Is.False);

        WorkSwitch(closed: true);
        Assert.That(_vm.IsSectionMasterOn, Is.True, "closing the work switch turns auto sections on");

        WorkSwitch(closed: false);
        Assert.That(_vm.IsSectionMasterOn, Is.False, "opening it turns them off");
    }

    [Test]
    public void WorkSwitch_ManualSectionsMode_UsesTheManualButton()
    {
        var tool = ConfigurationStore.Instance.Tool;
        tool.IsWorkSwitchEnabled = true;
        tool.IsWorkSwitchActiveLow = true;
        tool.IsWorkSwitchManualSections = true;

        WorkSwitch(closed: false);
        WorkSwitch(closed: true);

        Assert.That(_vm.IsManualSectionMode, Is.True);
        Assert.That(_vm.IsSectionMasterOn, Is.False);
    }

    // Both switches drive the sections and move in the same PGN 253: each saw the button as it was before, and the two
    // toggles cancelled each other.
    [TestCase(false)]
    [TestCase(true)]
    public void Work_and_steer_switch_moving_together_work_the_sections_once(bool manual)
    {
        var tool = ConfigurationStore.Instance.Tool;
        tool.IsWorkSwitchEnabled = tool.IsSteerSwitchEnabled = true;
        tool.IsWorkSwitchActiveLow = true;
        tool.IsWorkSwitchManualSections = tool.IsSteerSwitchManualSections = manual;
        bool On() => manual ? _vm.IsManualSectionMode : _vm.IsSectionMasterOn;

        Module(workClosed: false, moduleSteering: false);
        Assert.That(On(), Is.False);

        Module(workClosed: true, moduleSteering: true);
        Assert.That(On(), Is.True, "both switched on together");

        Module(workClosed: false, moduleSteering: false);
        Assert.That(On(), Is.False, "both switched off together");
    }

    // The switches were looked at in the GPS cycle, and with no position there is none: sections put on by hand stayed on
    // with the implement lifted, until the position came back.
    [Test]
    public void The_work_switch_is_followed_while_there_is_no_position()
    {
        var tool = ConfigurationStore.Instance.Tool;
        tool.IsWorkSwitchEnabled = true;
        tool.IsWorkSwitchActiveLow = true;
        tool.IsWorkSwitchManualSections = true;
        _vm.IsSimulatorEnabled = false;
        var t = new DateTime(2026, 5, 1, 8, 0, 0);
        void Look(bool closed)
        {
            _builder.AutoSteerService.LastSteerData.Returns(new SteerModuleData(
                ActualSteerAngle: 0, ImuHeading: 0, ImuRoll: 0, WorkSwitchActive: closed,
                SteerSwitchActive: true, RemoteButtonPressed: false, VwasFusionActive: false, PwmDisplay: 0));
            _vm.UpdateGpsLost(false, t = t.AddMilliseconds(100));
        }

        Look(closed: false);
        for (int i = 0; i < 30; i++) Look(closed: false); // lost, and told
        Look(closed: true);
        Assert.That(_vm.IsManualSectionMode, Is.True, "the implement down");

        Look(closed: false);
        Assert.That(_vm.IsManualSectionMode, Is.False, "the implement lifted");
    }

    /// <summary>The steer switch put on with no position coming is refused then, and not taken by itself as the GPS comes back.
    /// The sections that follow the steer switch stay off with it.</summary>
    [Test]
    public void A_steer_switch_put_on_with_no_position_is_refused_then_and_not_taken_as_the_GPS_comes_back()
    {
        ConfigurationStore.Instance.AutoSteer.ExternalEnable = 1;
        ConfigurationStore.Instance.Tool.IsSteerSwitchEnabled = true;
        WithTrack();
        _vm.IsSimulatorEnabled = false;
        var told = new List<string>();
        _vm.FailureReported += told.Add;
        ModuleSteering(false);

        _builder.GpsService.IsPositionStale.Returns(true);
        var t = new DateTime(2026, 5, 1, 8, 0, 0);
        _builder.AutoSteerService.LastSteerData.Returns(new SteerModuleData(
            ActualSteerAngle: 0, ImuHeading: 0, ImuRoll: 0, WorkSwitchActive: false,
            SteerSwitchActive: false, RemoteButtonPressed: false, VwasFusionActive: false, PwmDisplay: 0));
        for (int i = 0; i < 15; i++) _vm.UpdateGpsLost(false, t = t.AddMilliseconds(100));
        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
        Assert.That(_vm.IsSectionMasterOn, Is.False, "its sections neither");
        Assert.That(told.Where(m => m.StartsWith("AutoSteer")),
            Is.EqualTo(new[] { "AutoSteer not available - no position from the receiver" }), "at once, and once");

        _builder.GpsService.IsPositionStale.Returns(false);
        ModuleSteering(true);
        Assert.That(_vm.IsAutoSteerEngaged, Is.False, "the GPS is back: not by itself");
        ModuleSteering(false);
        ModuleSteering(true);
        Assert.That(_vm.IsAutoSteerEngaged, Is.True, "off and on again: the driver's");
    }

    [Test]
    public void WorkSwitch_Disabled_DoesNothing()
    {
        ConfigurationStore.Instance.Tool.IsWorkSwitchEnabled = false;

        WorkSwitch(closed: false);
        WorkSwitch(closed: true);

        Assert.That(_vm.IsSectionMasterOn, Is.False);
    }

    [TestCase(1)] // switch
    [TestCase(2)] // button
    public void SteerSwitchOrButton_EngagesAndDisengagesAutoSteer(int externalEnable)
    {
        ConfigurationStore.Instance.AutoSteer.ExternalEnable = externalEnable;
        WithTrack();

        ModuleSteering(false);                 // module idle
        Assert.That(_vm.IsAutoSteerEngaged, Is.False);

        ModuleSteering(true);                  // button pressed / switch on at the module
        Assert.That(_vm.IsAutoSteerEngaged, Is.True, "the module switch engages AutoSteer");

        ModuleSteering(false);                 // switch off, button again, or a sensor kickout
        Assert.That(_vm.IsAutoSteerEngaged, Is.False, "the module stopping disengages AutoSteer");
    }

    [Test]
    public void TabletEngage_IsNotUndoneByTheModuleFollowing()
    {
        ConfigurationStore.Instance.AutoSteer.ExternalEnable = 2;
        WithTrack();
        ModuleSteering(false);

        _vm.ToggleAutoSteerCommand!.Execute(null); // engaged from the screen
        ModuleSteering(true);                      // the module follows (steer bit clears)

        Assert.That(_vm.IsAutoSteerEngaged, Is.True);
    }

    // Tool config → Steer switch with a module switch/button: the press engages AutoSteer and
    // the sections follow it. The section check used to read the AutoSteer state from before
    // the press (the engage was only queued), so engaging turned sections off and
    // disengaging turned them on.
    [TestCase(1)] // switch
    [TestCase(2)] // button
    public void SteerSwitchSections_FollowTheModuleButton(int externalEnable)
    {
        ConfigurationStore.Instance.AutoSteer.ExternalEnable = externalEnable;
        var tool = ConfigurationStore.Instance.Tool;
        tool.IsSteerSwitchEnabled = true;
        tool.IsSteerSwitchManualSections = false;
        WithTrack();

        ModuleSteering(false);
        Assert.That(_vm.IsSectionMasterOn, Is.False);

        ModuleSteering(true);
        Assert.That(_vm.IsAutoSteerEngaged, Is.True);
        Assert.That(_vm.IsSectionMasterOn, Is.True, "engaging from the module turns auto sections on");

        ModuleSteering(false);
        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
        Assert.That(_vm.IsSectionMasterOn, Is.False, "disengaging turns them off");
    }

    [Test]
    public void SteerSwitchSections_ManualMode_UsesTheManualButton()
    {
        ConfigurationStore.Instance.AutoSteer.ExternalEnable = 2;
        var tool = ConfigurationStore.Instance.Tool;
        tool.IsSteerSwitchEnabled = true;
        tool.IsSteerSwitchManualSections = true;
        WithTrack();

        ModuleSteering(false);
        ModuleSteering(true);

        Assert.That(_vm.IsManualSectionMode, Is.True);
        Assert.That(_vm.IsSectionMasterOn, Is.False);
    }

    [Test]
    public void SteerSwitchSections_EngageRefused_LeavesSectionsOff()
    {
        // No track: ToggleAutoSteer refuses, so (as in AgOpenGPS) the sections stay off.
        ConfigurationStore.Instance.AutoSteer.ExternalEnable = 2;
        ConfigurationStore.Instance.Tool.IsSteerSwitchEnabled = true;

        ModuleSteering(false);
        ModuleSteering(true);

        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
        Assert.That(_vm.IsSectionMasterOn, Is.False);
    }

    [Test]
    public void NoSteerSwitch_TheDefault_IgnoresTheModule()
    {
        Assert.That(ConfigurationStore.Instance.AutoSteer.ExternalEnable, Is.EqualTo(0), "default is no switch/button");
        WithTrack();

        ModuleSteering(false);
        ModuleSteering(true);

        Assert.That(_vm.IsAutoSteerEngaged, Is.False);
    }
}
