// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;

namespace AgOpenWeb.ViewModels;

/// <summary>MainViewModel partial: hands on, from the 100 ms module-status loop, what the machine module, the ISOBUS task
/// controller and an implement's terminal say; <see cref="ReportedPainting"/> does the rest.</summary>
public partial class MainViewModel
{
    private readonly ReportedPainting _reportedPainting;

    internal void UpdateMachineModuleLost(bool machineOk) =>
        _reportedPainting.Machine(machineOk, ConfigStore.Connections.IsMachineConfigured, ReportFailure);

    internal void UpdateIsobusPainting(IsobusStatus status) =>
        _reportedPainting.Isobus(status, ConfigStore.NumSections, IsFieldOpen, ReportFailure);

    internal void UpdateTerminal() =>
        _reportedPainting.Terminal(ConfigStore.NumSections, IsFieldOpen, (IsSectionMasterOn, IsManualSectionMode), ReportFailure, _coverageMapService.TotalWorkedArea);
}
