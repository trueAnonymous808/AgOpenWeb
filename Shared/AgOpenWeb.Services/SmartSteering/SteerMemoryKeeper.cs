// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// Keeps <see cref="SteerMemory"/> in files: what the steering learnt on a field with the field, the RTK bridge's exams with
/// the vehicle profile. Loaded when a field or a profile is opened, saved every two minutes and when it is left. Easy Drive
/// keeps nothing.
/// <para><b>Thread.</b> The host loop; only the files are written off it, one after the other. Writing waits for the disk,
/// on a busy memory card for seconds, and the position goes through the loop: it stood still that long.</para>
/// </summary>
public sealed class SteerMemoryKeeper
{
    public const string FieldFileName = "SteerLearning.csv";
    public const string ExamsSuffix = ".RtkBridge.csv", ForwardSuffix = ".Forward.csv";
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(1);
    public const int SaveEveryTicks = 120;

    private readonly ConfigurationStore _store;
    private readonly SteerMemory? _memory;
    private readonly ILogger<SteerMemoryKeeper> _logger;
    private readonly IUiTimer _timer;
    private string _fieldFile = "", _examsFile = "", _forwardFile = "";
    private int _ticks, _forgotten;
    private Task _writing = Task.CompletedTask;

    public SteerMemoryKeeper(ConfigurationStore store, IGpsPipelineService pipeline, IUiTimerFactory timers, ILogger<SteerMemoryKeeper> logger)
    {
        _store = store;
        _memory = pipeline.Memory;
        _logger = logger;
        _timer = timers.Create();
        _timer.Interval = Every;
        _timer.Tick += (_, _) => Look();
    }

    /// <summary>The open field's folder and local plane.</summary>
    public Func<(string? Folder, LocalPlane? Plane)>? OpenField { get; set; }

    public void Start()
    {
        _forgotten = _store.SmartSteering.FieldForgetCount;
        if (_memory != null) FollowProfile();   // the front is wanted with the first fix
        _timer.Start();
    }

    /// <summary>The end of the program: the last minutes too.</summary>
    public void Stop()
    {
        _timer.Stop();
        Save();
        Written();
    }

    /// <summary>Waits for the files asked for so far, before one is read again or the program ends.</summary>
    internal void Written() => _writing.Wait(TimeSpan.FromSeconds(10));

    /// <summary>Called by the timer: another field, another profile, two minutes gone.</summary>
    public void Look()
    {
        if (_memory == null) return;
        var smart = _store.SmartSteering;
        FollowField();
        FollowProfile();
        if (smart.FieldForgetCount != _forgotten)
        {
            _forgotten = smart.FieldForgetCount;
            _memory.Field?.Learning.Clear();
            _ticks = SaveEveryTicks;
        }
        smart.FieldPlaces = _memory.Field?.Learning.Count ?? 0;
        if (_writing.IsCompleted && _memory.Forward is { Dirty: true }) SaveForward();   // the tractor stopped: the key may be turned any moment
        if (++_ticks < SaveEveryTicks) return;
        _ticks = 0;
        Save();
    }

    private void FollowField()
    {
        var (folder, plane) = _store.ProfilesHeld ? (null, null) : OpenField?.Invoke() ?? (null, null);
        string file = string.IsNullOrEmpty(folder) || plane == null ? "" : Path.Combine(folder, FieldFileName);
        var field = _memory!.Field;
        if (file == _fieldFile && ReferenceEquals(field?.Plane, file.Length > 0 ? plane : null)) return;
        SaveField();
        _fieldFile = file;
        if (file.Length == 0)
        {
            _memory.Field = null;
            return;
        }
        Written();
        var learning = new FieldLearning();
        Try(() => learning.Load(file), "read", file);
        _memory.Field = new FieldMemory(learning, plane!);
    }

    private void FollowProfile()
    {
        string profile = _store.ActiveVehicleProfilePath ?? "", file = profile.Length == 0 ? "" : Path.ChangeExtension(profile, null) + ExamsSuffix;
        if (file == _examsFile && _memory!.Forward != null) return;
        SaveExams();
        SaveForward();
        Written();
        _examsFile = file;
        Try(() => _memory!.Exams.Load(file), "read", file);
        _forwardFile = profile.Length == 0 ? "" : Path.ChangeExtension(profile, null) + ForwardSuffix;
        var forward = new ForwardMemory();
        if (_forwardFile.Length > 0) Try(() => forward = ForwardMemory.Load(_forwardFile), "read", _forwardFile);
        _memory!.Forward = forward;
    }

    private void Save()
    {
        SaveField();
        SaveExams();
        SaveForward();
    }

    private void SaveField()
    {
        // (a field deleted or moved meanwhile is not made again)
        string file = _fieldFile;
        if (_memory?.Field is { } f && f.Learning.Dirty && file.Length > 0)
            Write(() => { if (Directory.Exists(Path.GetDirectoryName(file))) f.Learning.Save(file); }, file);
    }

    private void SaveExams()
    {
        string file = _examsFile;
        if (_memory is { } m && m.Exams.Dirty && file.Length > 0 && !_store.ProfilesHeld) Write(() => m.Exams.Save(file), file);
    }

    private void SaveForward()
    {
        string file = _forwardFile;
        if (_memory?.Forward is { } f && file.Length > 0 && !_store.ProfilesHeld)
            Write(() => { if (Directory.Exists(Path.GetDirectoryName(file))) f.Save(file); }, file);
    }

    private void Write(Action what, string file) =>
        _writing = _writing.ContinueWith(_ => Try(what, "saved", file), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

    private void Try(Action what, string word, string file)
    {
        try
        {
            what();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[SteerMemory] {File} was not {Word}", Path.GetFileName(file), word);
        }
    }
}
