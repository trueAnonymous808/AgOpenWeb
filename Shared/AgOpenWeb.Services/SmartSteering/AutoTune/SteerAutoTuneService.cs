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
    /// <summary>Every pass's distance off the line and the A/B comparison of the steering methods.</summary>
    public MethodComparison Comparison { get; }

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
        Comparison = new MethodComparison(store);
        Comparison.PassEnded += p => _logger.LogInformation("[AutoTune] Pass: {Method} {Rms:0.0} cm RMS, {Max:0} cm max, {Length:0} m", p.Method, p.RmsCm, p.MaxCm, p.LengthM);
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
        Guarded(() => Compare(false, false));
        Guarded(Tuner.Close);
    }

    // the GPS cycle's thread
    private void OnCycle(GpsCycleResult result)
    {
        if (result.Steer is not { } sample || _queue.Count >= MaxQueued) return;
        _queue.Enqueue(sample);
    }

    /// <summary>The fixes since the last time (called by the timer).</summary>
    public void Drain()
    {
        if (_queue.IsEmpty) return;
        Guarded(() =>
        {
            Tuner.WizardOpen = WizardOpen?.Invoke() ?? false;
            while (_queue.TryDequeue(out var sample))
            {
                Comparison.Feed(sample);
                Tuner.Paused = Comparison.Running;
                Tuner.Feed(sample);
            }
        });
    }

    public void SetOn(bool on)
    {
        _failed = false;   // switched on again after an error: tried again
        Guarded(() => Tuner.SetOn(on));
    }

    /// <summary>The A/B comparison started, or ended (with the best method, or the one from before).</summary>
    public void SetComparison(bool on, bool takeBest)
    {
        _failed = false;
        Guarded(() => Compare(on, takeBest));
    }

    private void Compare(bool on, bool takeBest)
    {
        if (on == Comparison.Running) return;
        if (on)
        {
            Tuner.Paused = true;   // before the method changes: what it had on trial goes back first
            Comparison.Start();
            return;
        }
        Comparison.Stop(takeBest);
        Tuner.Paused = false;
        Save();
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
            Comparison.Stop(false);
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
