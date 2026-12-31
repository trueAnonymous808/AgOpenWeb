// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.ViewModels.Tests;

[TestFixture]
public class SimulatorTests
{
    [Test]
    public void IsSimulatorEnabled_CanBeToggled()
    {
        var vm = new MainViewModelBuilder().Build();

        vm.IsSimulatorEnabled = true;
        Assert.That(vm.IsSimulatorEnabled, Is.True);

        vm.IsSimulatorEnabled = false;
        Assert.That(vm.IsSimulatorEnabled, Is.False);
    }

    [Test]
    public void ToggleSimulatorPanelCommand_TogglesPanelVisibility()
    {
        var vm = new MainViewModelBuilder().Build();

        bool initialVisible = vm.IsSimulatorPanelVisible;

        vm.ToggleSimulatorPanelCommand!.Execute(null);

        Assert.That(vm.IsSimulatorPanelVisible, Is.Not.EqualTo(initialVisible));
    }

    [Test]
    public void SimulatorSpeedKph_CanBeSet()
    {
        var vm = new MainViewModelBuilder().Build();

        vm.SimulatorSpeedKph = 15.0;
        Assert.That(vm.SimulatorSpeedKph, Is.EqualTo(15.0));
    }

    /// <summary>Opening a field puts the simulator on it, standing: the bar went on saying the speed from before.</summary>
    [Test]
    public void A_simulator_put_somewhere_else_stands_and_says_so()
    {
        var vm = new MainViewModelBuilder().Build();
        vm.IsSimulatorEnabled = true;
        vm.SimulatorSpeedKph = 10;

        vm.SetSimulatorCoordinates(40, -8);

        Assert.That(vm.SimulatorSpeedKph, Is.Zero);
        Assert.That(vm.State.Simulator.SpeedKph, Is.Zero, "what the page shows");
        Assert.That(vm.SimulatorSpeedDisplay, Does.StartWith(0.0.ToString("F1")));
    }
}
