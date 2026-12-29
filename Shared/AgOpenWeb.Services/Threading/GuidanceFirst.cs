// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;

namespace AgOpenWeb.Services.Threading;

/// <summary>
/// Puts the program before the others on a Windows computer that is short of processor time (an update, a virus scan, a
/// browser with much to draw): it needs little, but that at once. Measured with the program running and every processor
/// taken three times over: at the usual priority the modules got 84 to 88 steering packets a second in place of 100, with
/// gaps of up to 0.2 s, and a fix was in them after 11 ms, at worst 107; one step above it 100, gaps of up to 31 ms, and a
/// fix after 5 to 8 ms, at worst 11.
/// </summary>
public static class GuidanceFirst
{
    /// <summary>One step above normal, for the whole program; whether it is there now. A priority somebody chose stays.</summary>
    public static bool Raise()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var program = Process.GetCurrentProcess();
            if (program.PriorityClass == ProcessPriorityClass.Normal) program.PriorityClass = ProcessPriorityClass.AboveNormal;
            return program.PriorityClass is ProcessPriorityClass.AboveNormal or ProcessPriorityClass.High or ProcessPriorityClass.RealTime;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return false;   // (as before, then)
        }
    }
}
