// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Profile;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// Keeps what the steering learnt (<see cref="SmartSteeringConfig.Learnt"/>) in the vehicle's profile file: once a minute,
/// when it changed, so a power cut does not lose it. Only those figures are written; settings the
/// operator changed are written by UnfinishedWork.
///
/// <para><b>Thread.</b> The host loop: its timer fires there, where profiles are loaded and saved too, so the figures always
/// go to the profile they belong to. The figures themselves come from the GPS cycle as an immutable object.</para>
/// </summary>
public sealed class LearntKeeper
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(1);

    private readonly ConfigurationStore _store;
    private readonly ILogger<LearntKeeper> _logger;
    private readonly IUiTimer _timer;
    private SteerLearnt? _saved;
    private string _savedPath = string.Empty, _savedZeros = string.Empty;

    public LearntKeeper(ConfigurationStore store, IUiTimerFactory timers, ILogger<LearntKeeper> logger)
    {
        _store = store;
        _logger = logger;
        _timer = timers.Create();
        _timer.Interval = Every;
        _timer.Tick += (_, _) => Keep();
    }

    public void Start() => _timer.Start();
    /// <summary>The end of the program: the last minute's figures too.</summary>
    public void Stop()
    {
        _timer.Stop();
        Keep();
    }

    /// <summary>Writes the figures if they changed since the last time (called by the timer).</summary>
    public void Keep()
    {
        if (_store.ProfilesHeld) return; // Easy Drive: nothing of it is kept
        var learnt = _store.SmartSteering.Learnt;
        string path = _store.ActiveVehicleProfilePath, zeros = _store.SmartSteering.ZeroHistory;
        if (string.IsNullOrEmpty(path) || (learnt.Equals(_saved) && zeros == _savedZeros && path == _savedPath)) return;
        // remembered before the write: a file that cannot be written is not tried again every minute
        _saved = learnt;
        _savedPath = path;
        _savedZeros = zeros;
        try
        {
            VehicleProfileJsonService.SaveLearnt(path, learnt, zeros);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SmartSteering] The learnt steering figures were not saved");
        }
    }
}
