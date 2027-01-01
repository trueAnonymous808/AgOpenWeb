// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Periodic autosave of the coverage map: the operator can't reproduce it without re-driving
// the field. (UnfinishedWork opens the field and the job again after a crash.)

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.ViewModels;

public partial class MainViewModel
{
    /// <summary>
    /// Autosave interval: what a power cut takes of the map. Only the tiles painted
    /// since the last save are written, a few KB, and the trail (some 160 KB after a
    /// day), so every 10 s costs little; at 30 s it was up to 80 m of work.
    /// </summary>
    private const int CoverageAutosaveIntervalSeconds = 10;

    private AgOpenWeb.Services.Interfaces.IUiTimer? _coverageAutosaveTimer;

    private SaveWatch? _saveWatch;

    /// <summary>
    /// Start the periodic coverage autosave. Safe to call repeatedly —
    /// idempotent. Called from OpenFieldAsync after coverage is loaded.
    /// </summary>
    private void StartCoverageAutosave()
    {
        if (_coverageAutosaveTimer != null)
            return;

        _coverageAutosaveTimer = _timerFactory.Create();
        _coverageAutosaveTimer.Interval = TimeSpan.FromSeconds(CoverageAutosaveIntervalSeconds);
        _coverageAutosaveTimer.Tick += OnCoverageAutosaveTick;
        _coverageAutosaveTimer.Start();
        _logger.LogDebug("[Coverage] Autosave timer started ({Interval}s)", CoverageAutosaveIntervalSeconds);
    }

    /// <summary>
    /// Stop the autosave timer. Called from CloseFieldAsync (before the
    /// final close-save flushes coverage) and from ClearFieldState. Safe
    /// to call when the timer was never started.
    /// </summary>
    private void StopCoverageAutosave()
    {
        if (_coverageAutosaveTimer == null)
            return;

        _coverageAutosaveTimer.Stop();
        _coverageAutosaveTimer.Tick -= OnCoverageAutosaveTick;
        _coverageAutosaveTimer = null;
        _logger.LogDebug("[Coverage] Autosave timer stopped");
    }

    private void OnCoverageAutosaveTick(object? sender, EventArgs e)
    {
        // Fire-and-forget on the background thread. The timer callback
        // itself returns immediately so the dispatcher isn't blocked.
        _ = TryAutosaveCoverageAsync();
    }

    /// <summary>The job the coverage is saved under: the active one; with none (field-only open) jobs/_unsaved, so a
    /// power cut loses none (#1244); null with none and nothing painted.</summary>
    private string? CoverageTask => _jobService.ActiveJob?.TaskName
        ?? (_coverageMapService.PatchCount > 0 ? Services.Fields.JobJsonService.UnsavedTaskName : null);

    /// <summary>
    /// Persist the coverage to disk (the active job's, or with none jobs/_unsaved) if a field is
    /// open and no save is currently in flight. Internal so UI tests can drive
    /// the autosave path directly without poking the timer.
    /// </summary>
    internal async Task TryAutosaveCoverageAsync()
    {
        // Pre-conditions, in order of cheapest-first.
        if (!IsFieldOpen)
            return;

        var field = ActiveField;
        if (field == null || string.IsNullOrEmpty(field.DirectoryPath))
            return;

        if (CoverageTask is not { } taskName)
            return;

        var watch = _saveWatch ??= new SaveWatch(ReportFailure);
        if (!watch.Begin())
        {
            _logger.LogDebug("[Coverage] Autosave skipped: previous save still in flight");
            return;
        }

        var (savePath, asked) = (field.DirectoryPath, _coverageMapService.TimesCleared); // cleared by the time it runs: not saved
        try
        {
            // RLE compression can take seconds on a large field; the GPS cycle must not block on it.
            await (watch.Running = Task.Run(() => _coverageMapService.SaveToFile(savePath, taskName, asked)));
            _logger.LogDebug("[Coverage] Autosaved coverage to {Path} job={Task}", savePath, taskName);
            watch.Worked();
        }
        catch (Exception ex)
        {
            // Never throw out of the timer callback: the next tick tries again.
            _logger.LogWarning(ex, "[Coverage] Autosave failed");
            _dispatcher.Post(() => watch.Failed(ex, Environment.TickCount64 / 1000.0));
        }
        finally
        {
            watch.End();
        }
    }
}
