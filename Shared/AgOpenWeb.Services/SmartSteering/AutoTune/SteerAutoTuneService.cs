// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.SmartSteering.AutoTune;

/// <summary>
/// Runs the <see cref="SteerAutoTuner"/>.
/// <para><b>Threads.</b> The GPS cycle only puts its fix in the queue (<see cref="IGpsPipelineService.CycleCompleted"/>). The
/// timer empties it on the host loop: the tuner learns, decides and writes the settings there, where the operator's edits and
/// the profile loads and saves are too. An error stops the tuner for this session, never the position or the steering.</para>
/// </summary>
public sealed class SteerAutoTuneService
{
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(500);
    private const int MaxQueued = 600;

    private readonly ConfigurationStore _store;
    private readonly IConfigurationService _config;
    private readonly IGpsPipelineService _pipeline;
    private readonly ILogger<SteerAutoTuneService> _logger;
    private readonly IUiTimer _timer;
    private readonly ConcurrentQueue<SteerSample> _queue = new();
    private bool _failed, _running;

    public SteerAutoTuner Tuner { get; }

    /// <summary>A change was made or undone, for a message to the operator (<see cref="OperatorText.Wire"/>).</summary>
    public event Action<string>? Changed;

    /// <summary>Whether the Steer Wizard is open.</summary>
    public Func<bool>? WizardOpen { get; set; }

    public SteerAutoTuneService(ConfigurationStore store, IConfigurationService config, IGpsPipelineService pipeline, IUiTimerFactory timers,
        ILogger<SteerAutoTuneService> logger)
    {
        _store = store;
        _config = config;
        _pipeline = pipeline;
        _logger = logger;
        Tuner = new SteerAutoTuner(store, Save);
        Tuner.Noted += text => _logger.LogInformation("[AutoTune] {Text}", text.ToString());
        Tuner.Changed += text => Changed?.Invoke(text.Wire);
        _timer = timers.Create();
        _timer.Interval = Every;
        _timer.Tick += (_, _) => Drain();
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _pipeline.CycleCompleted += OnCycle;
        _timer.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _pipeline.CycleCompleted -= OnCycle;
        _timer.Stop();
        Guarded(Tuner.Close);
    }

    // the GPS cycle's thread
    private void OnCycle(GpsCycleResult result)
    {
        if (result.Steer is not { } sample || (!_store.SmartSteering.AutoTune && !Tuner.Busy) || _queue.Count >= MaxQueued) return;
        _queue.Enqueue(sample);
    }

    /// <summary>The fixes since the last time (called by the timer).</summary>
    public void Drain()
    {
        if (_queue.IsEmpty) return;
        Guarded(() =>
        {
            Tuner.WizardOpen = WizardOpen?.Invoke() ?? false;
            while (_queue.TryDequeue(out var sample)) Tuner.Feed(sample);
        });
    }

    public void SetOn(bool on)
    {
        _failed = false;   // switched on again after an error: tried again
        Guarded(() => Tuner.SetOn(on));
    }

    public void Restore() => Guarded(() => Tuner.Restore());
    public void TakeBaseline() => Guarded(Tuner.TakeBaselineNow);

    private void Guarded(Action work)
    {
        if (_failed)
        {
            _queue.Clear();
            return;
        }
        try
        {
            work();
        }
        catch (Exception ex)
        {
            _failed = true;
            _queue.Clear();
            _logger.LogError(ex, "[AutoTune] Stopped after an error");
            _store.SmartSteering.TuneReport = _store.SmartSteering.TuneReport with { Status = OperatorText.Say("Stopped after an error, switch it off and on again").Wire };
        }
    }

    private void Save()
    {
        try
        {
            _config.SaveProfiles(_store.ActiveVehicleProfileName, _store.ActiveToolProfileName);
        }
        catch (Exception ex)
        {
            _store.MarkChanged();   // the values are in use; saved with the next save
            _logger.LogWarning(ex, "[AutoTune] The new steering values were not saved");
        }
    }
}
