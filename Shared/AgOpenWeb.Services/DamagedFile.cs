// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.IO;

namespace AgOpenWeb.Services;

/// <summary>
/// An AgOpenGPS file that is damaged from some place on (a power cut while it was saved): what stands before that is
/// used, and the file is kept as it was beside the field's others.
/// </summary>
internal static class DamagedFile
{
    /// <summary>What a damaged line throws when it is read.</summary>
    public static bool IsDamage(Exception ex) => ex is FormatException or OverflowException or IndexOutOfRangeException or InvalidDataException;

    /// <summary>Once for each state of the file.</summary>
    public static void KeepCopy(string path)
    {
        try
        {
            string copy = path + ".bad-" + File.GetLastWriteTime(path).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (!File.Exists(copy)) File.Copy(path, copy);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a read-only stick: the field opens all the same
        }
    }
}
