// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using AgOpenWeb.Models;

namespace AgOpenWeb.Services.Storage;

/// <summary>
/// A field's or a job's file that cannot be read (a power cut, a worn card): the damaged one is set aside as
/// <c>{file}.corrupt.{time}</c> and the copy from before its last change (<see cref="AtomicJsonFile.BackupSuffix"/>) takes its
/// place. What was done is kept here until the operator can be told (<see cref="TakeNotice"/>): the files are read long before,
/// by the lists too, and by whichever thread came first.
/// <para><b>Thread.</b> Any.</para>
/// </summary>
public static class DamagedFiles
{
    private static readonly ConcurrentQueue<string> Notices = new();

    /// <summary>Puts the copy of <paramref name="path"/> in its place when <paramref name="readable"/> says it is whole. At no
    /// moment is there no file. False when there is no such copy: nothing was touched.</summary>
    public static bool Restore(string path, Func<string, bool> readable)
    {
        string copy = path + AtomicJsonFile.BackupSuffix;
        if (!File.Exists(copy) || !readable(copy)) return false;
        SetAside(path);
        AtomicFile.Write(path, File.ReadAllBytes(copy));
        return true;
    }

    /// <summary>Keeps the damaged file beside itself, to look at later. The file itself stays until it is written over.</summary>
    public static void SetAside(string path)
    {
        try
        {
            File.Copy(path, $"{path}.corrupt.{DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a full disk: going on matters more */ }
    }

    public static void Tell(OperatorText text) => Notices.Enqueue(text.Wire);

    /// <summary>The next thing to tell the operator, once; null when there is none.</summary>
    public static string? TakeNotice() => Notices.TryDequeue(out var text) ? text : null;
}
