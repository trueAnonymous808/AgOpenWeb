// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// MainViewModel partial: the machine module or the ISOBUS task controller stops answering in
/// the middle of a job. Before, only the module dot in the status bar changed (and the ISOBUS
/// button went away), while the map went on painting: the Machine Module harness's Wi-Fi drop
/// (K4) painted 495 m² in 28 s with the valves shut, the ISOBUS harness's (K4) 772 m² no
/// implement was told about (MODULE-LOST-SILENT, ISOBUS-TC-LOST-SILENT).
/// <list type="bullet">
/// <item><b>Machine module</b> (one that answered since the app started, while it is ticked
/// in Network IO): the map stops painting (<see cref="ISectionControlService.HoldPainting"/>)
/// until it answers again, and the operator is told once, with a sound, while sections are
/// in use. The sections keep their state: the module shuts its valves by itself when it hears
/// nothing and opens them again when it does, and the map follows it.</item>
/// <item><b>ISOBUS implement</b>: the map paints what it reports, and nothing while it is gone
/// (<see cref="Services.Isobus.IsobusPainting"/>).</item>
/// </list>
/// </summary>
public partial class MainViewModel
{
    private bool _machineHeard;        // the machine module answered since the app started
    private bool _machineLost;         // ... and has stopped answering
    private bool _machineLostTold;     // the operator was told of this loss
    private readonly Services.Isobus.IsobusPainting _isobusPainting = new();
    private bool _isobusHeld;          // the implement is gone: nothing is painted

    /// <summary>Called from the 100 ms module-status loop with the machine module's state.</summary>
    internal void UpdateMachineModuleLost(bool machineOk)
    {
        if (machineOk)
        {
            _machineHeard = true;
            if (!_machineLost) return;
            _machineLost = false;
            _sectionControlService.HoldPainting = _isobusHeld;
            _logger.LogInformation("[Sections] Machine module answering again: painting resumes");
            if (_machineLostTold)
                ReportFailure("Machine module answering again: the map paints again");
            _machineLostTold = false;
            return;
        }

        bool expected = _machineHeard && ConfigStore.Connections.IsMachineConfigured;
        if (!_machineLost)
        {
            if (!expected) return;
            _machineLost = true;
            _sectionControlService.HoldPainting = true;
            _logger.LogWarning("[Sections] Machine module not answering: the map stops painting");
        }
        else if (!expected)
        {
            // Unticked in Network IO: the operator works without it, and the map paints again.
            _machineLost = _machineLostTold = false;
            _sectionControlService.HoldPainting = _isobusHeld;
            _logger.LogInformation("[Sections] Machine module unticked in Network IO: painting resumes");
            return;
        }

        if (!_machineLostTold && _sectionControlService.IsAnySectionOn)
        {
            _machineLostTold = true;
            _audioService.Play(SoundEffect.SectionOff);
            ReportFailure("Machine module not answering: its valves close by themselves, and the map stops painting until it answers again");
        }
    }

    /// <summary>Called from the 100 ms module-status loop with the task controller's state.</summary>
    internal void UpdateIsobusPainting(IsobusStatus status)
    {
        var decision = _isobusPainting.Step(status, ConfigStore.NumSections, _sectionControlService.GetSectionBits64(),
            _sectionControlService.SectionStates.Any(s => s.ButtonState != SectionButtonState.Off), Clock.Current.Now);
        _sectionControlService.PaintAsReported = IsFieldOpen ? decision.Sections : null;
        if (_isobusHeld != decision.Hold)
        {
            _isobusHeld = decision.Hold;
            _sectionControlService.HoldPainting = _isobusHeld || _machineLost;
        }
        if (decision.Tell == null) return;
        if (decision.Alarm) _audioService.Play(SoundEffect.SectionOff);
        ReportFailure(decision.Tell);
    }
}
