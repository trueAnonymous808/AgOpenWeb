// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Text;

namespace AgOpenWeb.Services.Storage;

/// <summary>
/// Writes a whole file so that a power cut leaves the old one or the new one, never an empty or a cut off one: written beside
/// it, forced down to the disk, then renamed over it. Without the forcing a rename can reach the disk before the bytes do.
/// No copy of the one before is kept (<see cref="AtomicJsonFile"/> keeps one, for the settings).
/// </summary>
public static class AtomicFile
{
    public static void WriteText(string path, string contents) => Write(path, Encoding.UTF8.GetBytes(contents));

    public static void Write(string path, byte[] bytes) => Write(path, file => file.Write(bytes));

    public static void Write(string path, Action<Stream> write)
    {
        string temp = path + AtomicJsonFile.TempSuffix;
        using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            write(file);
            file.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
        DiskFolder.FlushOf(path);
    }
}
