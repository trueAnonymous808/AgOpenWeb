// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Runtime.InteropServices;

namespace AgOpenWeb.Services.Storage;

/// <summary>
/// Forces a folder's own list of files down to the disk. On Linux the bytes of a renamed file may be safe while the rename is
/// not: 1 of 52 power cuts in a virtual machine brought back a file that had been reported as saved over. Windows keeps its
/// renames in its journal and has no such call.
/// </summary>
public static class DiskFolder
{
    /// <summary>After a rename in it; never throws: a drive that cannot do it is no worse off than before.</summary>
    public static void Flush(string? folder)
    {
        if (!(OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())) return;
        try
        {
            int fd = open(string.IsNullOrEmpty(folder) ? "." : folder, 0);   // O_RDONLY
            if (fd < 0) return;
            fsync(fd);
            close(fd);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>After a rename onto this path.</summary>
    public static void FlushOf(string path) => Flush(Path.GetDirectoryName(path));

    [DllImport("libc")] private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc")] private static extern int fsync(int fd);
    [DllImport("libc")] private static extern int close(int fd);
}
