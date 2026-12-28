// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// After a power cut or a crash the work goes on where it was: which field and job are open is kept on the disk from the moment
/// they are opened, and forgotten when the field is closed or the program is ended in the usual way. Found at the start, that
/// field and that job are opened again. Sections and AutoSteer stay off until the driver switches them on.
///
/// <para>A field that brings the program down would do so at every start: after <see cref="MostTries"/> starts that did not last
/// half a minute it is left closed.</para>
///
/// <para>Also the settings changed and not saved: they are in effect as they are typed, and written to the profiles when the
/// program ends. A power cut lost them, so they are written after half a minute too, and the view (day or night, the camera) once
/// a minute when it changed.</para>
///
/// <para><b>Thread.</b> The host loop: its events and its timer come there.</para>
/// </summary>
public sealed class UnfinishedWork : IDisposable
{
    public const int MostTries = 3;
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);
    private const int Settled = 6;      // so many ticks: half a minute

    private readonly MainViewModel _vm;
    private readonly IPersistentStateService _state;
    private readonly IFieldService _fields;
    private readonly IJobService _jobs;
    private readonly ISettingsService _settings;
    private readonly IConfigurationService _config;
    private readonly ILogger<UnfinishedWork> _logger;
    private readonly IUiTimer _timer;
    private bool _open, _ended;
    private int _openTicks, _changedTicks, _stateTicks;
    private bool _stateChanged;
    private string? _toTell;

    public UnfinishedWork(MainViewModel vm, IPersistentStateService state, IFieldService fields, IJobService jobs, ISettingsService settings,
        IConfigurationService config, IUiTimerFactory timers, ILogger<UnfinishedWork> logger)
    {
        (_vm, _state, _fields, _jobs, _settings, _config, _logger) = (vm, state, fields, jobs, settings, config, logger);
        _timer = timers.Create();
        _timer.Interval = Every;
        _timer.Tick += (_, _) => Tick();
    }

    /// <summary>Whether somebody is there to read what is told (a page is open).</summary>
    public Func<bool> Watched { get; set; } = () => true;

    /// <summary>Follows what is opened and closed from now on, and opens what was left open.</summary>
    public Task Start()
    {
        _vm.FieldFullyLoaded += OnLoaded;
        _jobs.ActiveJobChanged += OnJob;
        _fields.ActiveFieldChanged += OnField;
        _state.State.PropertyChanged += OnState;
        _timer.Start();
        return GoOn();
    }

    private void OnLoaded(Field? field) => Note();
    private void OnJob(object? sender, Models.Job.Job? job) { if (job != null) Note(); }
    private void OnField(object? sender, Field? field) { if (field == null) Forget(); }

    private void OnState(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => _stateChanged = true;

    private void Note()
    {
        if (_ended || _fields.ActiveField is not { } field || EasyDriveField.Is(field.DirectoryPath)) return;
        string job = _jobs.ActiveJob?.TaskName ?? "";
        if (!_open) _openTicks = 0;
        _open = true;
        if (_state.State.OpenField == field.Name && _state.State.OpenJob == job) return;
        _state.State.OpenField = field.Name;
        _state.State.OpenJob = job;
        _state.Save();
    }

    private void Forget()
    {
        if (!_open) return;     // (opening a field closes the one before, also when there is none)
        _open = false;
        Clear();
    }

    private void Clear()
    {
        _state.State.OpenField = _state.State.OpenJob = "";
        _state.State.OpenTries = 0;
        _state.Save();
    }

    /// <summary>The program is being ended in the usual way: the next start opens nothing by itself.</summary>
    public void EndedAsUsual()
    {
        _ended = true;
        _timer.Stop();
        Clear();
    }

    private async Task GoOn()
    {
        var left = _state.State;
        string name = left.OpenField, job = left.OpenJob;
        if (name.Length == 0) return;
        string root = _settings.Settings.FieldsDirectory;
        string path = string.IsNullOrEmpty(root) ? "" : Path.Combine(root, name);
        if (path.Length == 0 || !Directory.Exists(path)) { Clear(); return; }
        if (left.OpenTries >= MostTries)
        {
            Clear();
            _toTell = $"The program stopped several times with the field {name} open: it was not opened again.";
            return;
        }
        left.OpenTries++;
        _state.Save();
        _logger.LogInformation("[Field] The program did not end in the usual way: going on with '{Field}', job '{Job}'", name, job);
        try
        {
            // Worked with no job: what was done is on the disk too, and becomes a job, gone on with here.
            if (job.Length == 0) job = _jobs.KeepUnsavedCoverage(name) ?? "";
            bool known = job.Length > 0 && _jobs.ListJobs(name).Any(j => j.TaskName == job);
            if (known) await _vm.OpenFieldResumingJobAsync(path, name, job);
            else await _vm.OpenFieldOnlyAsync(path, name);
            if (_fields.ActiveField == null) return;    // (why was told by the opening)
            _toTell = known
                ? "The program had stopped during work: the field and the job are open again. AutoSteer and the sections are off."
                : "The program had stopped during work: the field is open again. AutoSteer and the sections are off.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[Field] Going on with '{Field}' failed", name);
        }
    }

    internal void Tick()
    {
        if (_toTell is { } text && Watched())
        {
            _toTell = null;
            _vm.ReportFailure(text);
        }
        else if (Watched() && Services.Storage.DamagedFiles.TakeNotice() is { } damage) _vm.ReportFailure(damage);
        if (_open && _openTicks < Settled && ++_openTicks == Settled && _state.State.OpenTries > 0)
        {
            _state.State.OpenTries = 0;
            _state.Save();
        }
        _changedTicks = _config.Store.HasUnsavedChanges && !_config.Store.ProfilesHeld ? _changedTicks + 1 : 0;
        if (_changedTicks >= Settled)
        {
            _changedTicks = 0;
            _vm.SaveActiveProfiles();
        }
        if (++_stateTicks >= 2 * Settled && _stateChanged)
        {
            _state.Save();
            _stateTicks = 0;
            _stateChanged = false;      // (the save sets its own date)
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _vm.FieldFullyLoaded -= OnLoaded;
        _jobs.ActiveJobChanged -= OnJob;
        _fields.ActiveFieldChanged -= OnField;
        _state.State.PropertyChanged -= OnState;
    }
}
