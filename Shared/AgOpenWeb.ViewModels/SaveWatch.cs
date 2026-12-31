// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Threading;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// Tells the operator that the work cannot be written to the disk (full, pulled out, write protected), while it can still be
/// put right: at once, and again every minute as long as it lasts. It used to be found only in the log.
/// </summary>
public sealed class SaveWatch(Action<string> tell)
{
    public const double AgainS = 60;
    private double _toldS = double.NegativeInfinity;
    private int _saving;

    /// <summary>The last save, perhaps still writing.</summary>
    public System.Threading.Tasks.Task Running { get; set; } = System.Threading.Tasks.Task.CompletedTask;

    /// <summary>False while a save still runs in the background: the next tick is skipped, not queued, or long saves would pile up.</summary>
    public bool Begin() => Interlocked.CompareExchange(ref _saving, 1, 0) == 0;
    public void End() => Interlocked.Exchange(ref _saving, 0);

    /// <param name="nowS">Any clock that only goes forward, s.</param>
    public void Failed(Exception why, double nowS)
    {
        if (nowS - _toldS < AgainS) return;
        _toldS = nowS;
        tell(IsFull(why)
            ? "The work is not being saved: the storage is full. Free some space, a power cut would lose the work."
            : "The work is not being saved: the storage cannot be written. A power cut would lose the work.");
    }

    public void Worked() => _toldS = double.NegativeInfinity;

    /// <summary>What to say when the field was closed and could not be saved.</summary>
    public static string AtClose(Exception why) => IsFull(why)
        ? "The field could not be saved: the storage is full. The work since the last save is lost."
        : "The field could not be saved: the storage cannot be written. The work since the last save is lost.";

    /// <summary>ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL on Windows; ENOSPC, EDQUOT elsewhere.</summary>
    internal static bool IsFull(Exception why) =>
        why is IOException && (OperatingSystem.IsWindows() ? (why.HResult & 0xFFFF) is 0x70 or 0x27 : why.HResult is 28 or 122);
}
