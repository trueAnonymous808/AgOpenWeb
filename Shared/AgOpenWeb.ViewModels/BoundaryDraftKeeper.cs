// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// Keeps the boundary being driven with its field, and offers it again: a power cut, or a field
/// closed in the middle of the recording, no longer costs the whole round. The same recording
/// started again on that field asks whether to go on; a kept one goes away when its boundary is
/// finished, or when another one is recorded over it. Used on the host loop.
/// </summary>
public sealed class BoundaryDraftKeeper
{
    /// <summary>The points of at most this long are lost (s).</summary>
    public const double SaveEveryS = 10;

    private readonly MainViewModel _vm;
    private readonly IFieldService _fields;
    private readonly IBoundaryRecordingService _recording;
    private readonly ILogger<BoundaryDraftKeeper> _logger;
    private string? _folder;         // the field of the recording going on
    private BoundaryType _type;
    private int _saved;              // points in the file by this recording
    private int _points;             // points it has
    private DateTime _savedAt;

    public BoundaryDraftKeeper(MainViewModel vm, IFieldService fields, IBoundaryRecordingService recording, ILogger<BoundaryDraftKeeper> logger)
    {
        _vm = vm;
        _fields = fields;
        _recording = recording;
        _logger = logger;
    }

    /// <summary>The clock, for tests.</summary>
    internal Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;

    public void Start()
    {
        _recording.StateChanged += OnStateChanged;
        _recording.PointAdded += OnPointAdded;
    }

    public void Stop()
    {
        _recording.StateChanged -= OnStateChanged;
        _recording.PointAdded -= OnPointAdded;
    }

    private void OnPointAdded(object? sender, BoundaryPointAddedEventArgs e)
    {
        _points = e.TotalPoints;
        if (_folder == null || (Now() - _savedAt).TotalSeconds < SaveEveryS) return;
        Save(_recording.RecordedPoints);
    }

    private void OnStateChanged(object? sender, BoundaryRecordingStateChangedEventArgs e)
    {
        if (e.State != BoundaryRecordingState.Idle)
        {
            _points = e.PointCount;
            if (_folder == null) Begin();
            else if (e.State == BoundaryRecordingState.Paused && e.PointCount != _saved) Save(_recording.RecordedPoints);
            return;
        }
        if (_folder is not { } folder) return;
        if (e.CancelledPoints is { } points) Save(points);
        // (stopped again with nothing driven: the kept one is still not gone on with)
        else if (_points >= 3) Try(() => BoundaryDraftFiles.Delete(folder, _type));
        _folder = null;
    }

    private void Begin()
    {
        string? folder = _fields.ActiveField?.DirectoryPath;
        if (string.IsNullOrEmpty(folder) || EasyDriveField.Is(folder)) return;
        _folder = folder;
        _type = _recording.CurrentBoundaryType;
        _saved = 0;
        _savedAt = Now();
        Try(() =>
        {
            var kept = BoundaryDraftFiles.Load(folder, _type);
            if (kept.Count == 0) return;
            _vm.ShowConfirmationDialog("Boundary",
                "The recording of this boundary was cut off. Go on with it? Drive on from its end.",
                () => { if (_folder == folder && _type == _recording.CurrentBoundaryType) _recording.Prepend(kept); });
        });
    }

    // no points: a kept recording stays until it is gone on with, or this one has some
    private void Save(System.Collections.Generic.IReadOnlyList<Models.BoundaryPoint> points)
    {
        if (_folder is not { } folder || points.Count == 0) return;
        Try(() => BoundaryDraftFiles.Save(folder, _type, points.ToArray()));
        _saved = points.Count;
        _savedAt = Now();
    }

    private void Try(Action act)
    {
        try { act(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _logger.LogWarning(ex, "[Boundary] The recording was not kept"); }
    }
}
