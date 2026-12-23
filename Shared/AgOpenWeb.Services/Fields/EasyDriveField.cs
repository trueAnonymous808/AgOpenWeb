// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;

namespace AgOpenWeb.Services.Fields;

/// <summary>
/// The field Easy Drive works in: an ordinary field in a folder of its own outside the operator's
/// Fields folder, deleted when it is closed. Everything that writes to the open field writes here,
/// so nothing of an Easy Drive lands among the fields.
/// </summary>
public static class EasyDriveField
{
    /// <summary>The name shown for it (AgOpenGPS's).</summary>
    public const string Name = "Easy Drive";

    private static string Root => Path.Combine(Path.GetTempPath(), "AgOpenWeb-EasyDrive");

    /// <summary>Is this field folder an Easy Drive's?</summary>
    public static bool Is(string? fieldPath) =>
        !string.IsNullOrEmpty(fieldPath) && fieldPath.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>A new, empty folder for one Easy Drive.</summary>
    public static string CreateFolder()
    {
        string path = Path.Combine(Root, Guid.NewGuid().ToString("N"), Name);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Deletes one Easy Drive's folder; no other folder is touched.</summary>
    public static void Delete(string? fieldPath)
    {
        if (!Is(fieldPath)) return;
        string own = Path.GetDirectoryName(fieldPath)!;
        if (Directory.Exists(own)) Directory.Delete(own, recursive: true);
    }
}
