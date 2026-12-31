// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// MainViewModel partial: GPS data lost. When the position sentences stop (the module
/// unplugged, the network gone, the simulator off) for <see cref="GpsLostAfterMs"/>,
/// autosteer disengages and the sections go off, and the client shows a line at the top
/// of the map until data flows again, if it was a receiver that went silent. AgOpenGPS stops
/// guidance and blanks the map when its sentence counter runs out; here the map stays,
/// and the operator re-engages once data is back.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Longer than a dropped packet or two at 10 Hz, so the warning doesn't flap.</summary>
    internal const int GpsLostAfterMs = 2000;

    /// <summary>A longer gap between two looks is the program or the computer that stood still.</summary>
    internal const int StoodStillMs = 1000;

    private DateTime? _gpsSilentSince, _gpsLookedAt;

    /// <summary>The fixes came from a receiver, not the simulator: only then can they be lost to a fault,
    /// and only then is the operator warned. No receiver connected, or the simulator turned off, is
    /// "No Fix" in the status line and nothing more.</summary>
    private bool _receiverHeard;

    /// <summary>Called from the 100 ms module-status loop with the GPS data-flow state.</summary>
    internal void UpdateGpsLost(bool gpsOk, DateTime now)
    {
        // While the program stood still nobody listened: the receiver's silence counts from now on, not from before.
        // The clock set from the internet looks the same. The log says how long, to find what held the program.
        if (_gpsLookedAt is { } last && ((now - last).TotalMilliseconds > StoodStillMs || now < last))
        {
            _gpsSilentSince = null;
            _logger.LogWarning("The program stood still for {Ms:F0} ms, or the clock was set (garbage collection so far {Gc:F0} ms)",
                (now - last).TotalMilliseconds, GC.GetTotalPauseDuration().TotalMilliseconds);
        }
        _gpsLookedAt = now;

        if (IsSimulatorEnabled) _receiverHeard = false;
        else if (_gpsService.IsGpsLive) _receiverHeard = true;

        // The simulator is the position source: a slow computer's late tick is no lost signal.
        if (gpsOk || IsSimulatorEnabled)
        {
            _gpsSilentSince = null;
            State.Connections.IsReceiverLost = false;
            if (State.Connections.IsGpsLost)
            {
                State.Connections.IsGpsLost = false;
                _logger.LogInformation("GPS data back");
            }
            return;
        }

        _gpsSilentSince ??= now;
        UpdateModuleSwitches(); // the implement lifted: the GPS cycle, which looks at them otherwise, does not run now
        if (State.Connections.IsGpsLost || (now - _gpsSilentSince.Value).TotalMilliseconds < GpsLostAfterMs)
            return;

        State.Connections.IsGpsLost = true;
        State.Connections.IsReceiverLost = _receiverHeard;
        string why = _gpsService.HasNoPosition ? "the receiver sees no satellites" : "GPS data lost";
        _logger.LogWarning("GPS data lost ({Why}); autosteer and sections off", why);

        if (IsAutoSteerEngaged)
        {
            IsAutoSteerEngaged = false;
            _autoSteerService.Disengage();
            SyncGuidanceStateToPipeline();
            _audioService.Play(SoundEffect.AutoSteerOff);
            LogAutoSteerOff(why);
        }

        if (SwitchAllSectionsOff())
            _audioService.Play(SoundEffect.SectionOff);
    }

    /// <summary>
    /// Both masters off and every section button Off, at once: the module gets no on bit from
    /// the next tick. Also a section switched on by its own button or hotkey with neither
    /// master on (#316). Used when the GPS is lost and when the field closes (AgOpenGPS
    /// JobClose: manual and auto off, AllSectionsAndButtonsToState(Off)). True when anything
    /// was on.
    /// </summary>
    private bool SwitchAllSectionsOff()
    {
        if (!(IsSectionMasterOn || IsManualSectionMode || AnySectionNotOff())) return false;
        IsSectionMasterOn = false;
        IsManualSectionMode = false;
        _sectionControlService.SetAllSections(SectionButtonState.Off);
        return true;
    }

    private bool AnySectionNotOff()
    {
        var states = _sectionControlService.SectionStates;
        for (int i = 0; i < states.Count; i++)
            if (states[i].ButtonState != SectionButtonState.Off || states[i].IsOn) return true;
        return false;
    }
}
