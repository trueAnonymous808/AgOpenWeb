// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// The machine module or the ISOBUS task controller stops answering mid-job. From the nightly
/// harnesses (20 Nov 2026): the Machine Module harness's K4 (the sprayer module's Wi-Fi down
/// 30 s while spraying) painted 495 m² over 28 s with the valves shut, with nothing said
/// (MODULE-LOST-SILENT); the ISOBUS harness's K4 (the task controller gone 30 s) painted
/// 772 m² no implement was told about, with nothing said (ISOBUS-TC-LOST-SILENT).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class ModuleLostTests
{
    private MainViewModelBuilder _b = null!;
    private MainViewModel _vm = null!;
    private readonly List<string> _told = new();
    private TestClock _clock = null!;

    [SetUp]
    public void SetUp()
    {
        Clock.Set(_clock = new TestClock());
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _b = new MainViewModelBuilder();
        _vm = _b.Build();
        _told.Clear();
        _vm.FailureReported += _told.Add;
    }

    [TearDown]
    public void TearDown() => Clock.Reset();

    // The task controller silent for longer than an implement works on without it (IsobusPainting.WorksOn).
    private void TheTaskControllerIsSilent()
    {
        _vm.UpdateIsobusPainting(default);
        _clock.Advance(AgOpenWeb.Services.Isobus.IsobusPainting.WorksOn);
        _vm.UpdateIsobusPainting(default);
    }

    private void Spraying(bool on) => _b.SectionControlService.IsAnySectionOn.Returns(on);

    [Test]
    public void MachineModuleGoesSilentWhileSpraying_TheMapStopsPainting_AndTheOperatorIsTold()
    {
        Spraying(true);
        _vm.UpdateMachineModuleLost(machineOk: true);
        Assert.That(_b.SectionControlService.HoldPainting, Is.False);

        _vm.UpdateMachineModuleLost(machineOk: false);

        Assert.That(_b.SectionControlService.HoldPainting, Is.True, "the valves are shut: nothing is painted");
        Assert.That(_told, Has.Count.EqualTo(1));
        Assert.That(_told[0], Does.StartWith("Machine module not answering"));
        _b.AudioService.Received(1).Play(SoundEffect.SectionOff);
        _b.SectionControlService.DidNotReceive().SetAllSections(Arg.Any<SectionButtonState>());

        // Still silent: told once.
        _vm.UpdateMachineModuleLost(machineOk: false);
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void MachineModuleAnswersAgain_PaintingResumes_AndTheOperatorIsTold()
    {
        Spraying(true);
        _vm.UpdateMachineModuleLost(true);
        _vm.UpdateMachineModuleLost(false);

        _vm.UpdateMachineModuleLost(true);

        Assert.That(_b.SectionControlService.HoldPainting, Is.False);
        Assert.That(_told, Has.Count.EqualTo(2));
        Assert.That(_told[1], Does.StartWith("Machine module answering again"));
    }

    [Test]
    public void NoMachineModuleEverHeard_NothingChanges()
    {
        // A set-up without a machine module (coverage only, or sections by hand): never held.
        Spraying(true);
        _vm.UpdateMachineModuleLost(false);
        _vm.UpdateMachineModuleLost(false);

        Assert.That(_b.SectionControlService.HoldPainting, Is.False);
        Assert.That(_told, Is.Empty);
    }

    [Test]
    public void LostWhileIdle_HeldAtOnce_ToldWhenASectionGoesOn()
    {
        Spraying(false);
        _vm.UpdateMachineModuleLost(true);
        _vm.UpdateMachineModuleLost(false);
        Assert.That(_b.SectionControlService.HoldPainting, Is.True);
        Assert.That(_told, Is.Empty, "nothing is being sprayed");

        Spraying(true);
        _vm.UpdateMachineModuleLost(false);
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void MachineModuleUntickedInNetworkIo_PaintsAgain()
    {
        Spraying(true);
        _vm.UpdateMachineModuleLost(true);
        _vm.UpdateMachineModuleLost(false);
        Assume.That(_b.SectionControlService.HoldPainting, Is.True);

        ConfigurationStore.Instance.Connections.IsMachineConfigured = false;
        _vm.UpdateMachineModuleLost(false);

        Assert.That(_b.SectionControlService.HoldPainting, Is.False, "the operator works without it");
    }

    private void AnIsobusImplementWasThere(ulong reported = 0xFFF)
    {
        ConfigurationStore.Instance.NumSections = 12;
        _b.SectionControlService.SectionStates.Returns(new[] { new SectionControlState { ButtonState = SectionButtonState.Auto } });
        _b.SectionControlService.GetSectionBits64().Returns(0xFFFUL);
        _vm.UpdateIsobusPainting(new IsobusStatus(true, true, 12, 1, reported));
    }

    [Test]
    public void TaskControllerGoesSilentWhileWorking_TheMapStopsPainting_AndTheOperatorIsTold()
    {
        _vm.IsFieldOpen = true;
        AnIsobusImplementWasThere();
        _vm.UpdateIsobusPainting(default);

        Assert.That(_told, Has.Count.EqualTo(1));
        Assert.That(_told[0], Does.Contain("ISOBUS task controller not answering"));
        _b.AudioService.Received(1).Play(SoundEffect.SectionOff);
        Assert.That(_b.SectionControlService.PaintAsReported, Is.EqualTo(new ImplementSections(0xFFF, 0xFFF)), "it works on for some seconds");
        Assert.That(_b.SectionControlService.HoldPainting, Is.False);

        _clock.Advance(AgOpenWeb.Services.Isobus.IsobusPainting.WorksOn);
        _vm.UpdateIsobusPainting(default);
        Assert.That(_b.SectionControlService.PaintAsReported, Is.Null);
        Assert.That(_b.SectionControlService.HoldPainting, Is.True);

        _vm.UpdateIsobusPainting(default);
        Assert.That(_told, Has.Count.EqualTo(1), "told once");

        _vm.UpdateIsobusPainting(new IsobusStatus(true, true, 12, 1, 0xFFF));
        Assert.That(_told, Has.Count.EqualTo(2));
        Assert.That(_told[1], Does.Contain("The ISOBUS implement is back"));
        Assert.That(_b.SectionControlService.HoldPainting, Is.False);
    }

    [Test]
    public void OneOfTheTwoBack_ItIsStillHeldForTheOther()
    {
        _vm.UpdateMachineModuleLost(true);
        AnIsobusImplementWasThere();
        _vm.UpdateMachineModuleLost(false);
        TheTaskControllerIsSilent();

        _vm.UpdateIsobusPainting(new IsobusStatus(true, true, 12, 1, 0xFFF));
        Assert.That(_b.SectionControlService.HoldPainting, Is.True, "the machine module is still lost");
        TheTaskControllerIsSilent();
        _vm.UpdateMachineModuleLost(true);
        Assert.That(_b.SectionControlService.HoldPainting, Is.True, "the implement is still gone");
        _vm.UpdateIsobusPainting(new IsobusStatus(true, true, 12, 1, 0xFFF));
        Assert.That(_b.SectionControlService.HoldPainting, Is.False);
    }

    [Test]
    public void TheImplementsOwnSectionsArePaintedInAFieldOnly([Values] bool fieldOpen)
    {
        _vm.IsFieldOpen = fieldOpen;
        AnIsobusImplementWasThere(reported: 0xFF0);
        Assert.That(_b.SectionControlService.PaintAsReported, Is.EqualTo(fieldOpen ? new ImplementSections(0x00F, 0) : null));
    }
}
