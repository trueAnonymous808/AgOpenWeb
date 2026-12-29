// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;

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
    private static int _watched;

    /// <summary>One step above normal, for the whole program; whether it is there now. A priority somebody chose stays.</summary>
    public static bool Raise() => Move(ProcessPriorityClass.Normal, ProcessPriorityClass.AboveNormal)
        is ProcessPriorityClass.AboveNormal or ProcessPriorityClass.High or ProcessPriorityClass.RealTime;

    /// <summary><see cref="Raise"/> for as long as the program runs, but back among the others while it takes the processors
    /// itself (<see cref="OwnLoad"/>). <paramref name="say"/> gets a line for the log at each change.</summary>
    public static void Keep(Action<string> say)
    {
        if (Move(ProcessPriorityClass.Normal, ProcessPriorityClass.AboveNormal) != ProcessPriorityClass.AboveNormal) return;
        if (Interlocked.Exchange(ref _watched, 1) != 0) return;   // (stopped and started again in the launcher: one is enough)
        // A thread of its own, before all others of the program: the pool may be what is taken.
        new Thread(() => Watch(say)) { IsBackground = true, Name = "guidance-first", Priority = ThreadPriority.Highest }.Start();
    }

    private static void Watch(Action<string> say)
    {
        if (!OperatingSystem.IsWindows()) return;
        var load = new OwnLoad(Environment.ProcessorCount);
        var clock = Stopwatch.StartNew();
        var (then, taken) = (clock.Elapsed, Environment.CpuUsage.TotalTime);
        while (true)
        {
            Thread.Sleep(TimeSpan.FromSeconds(OwnLoad.LookSeconds));
            var (now, total) = (clock.Elapsed, Environment.CpuUsage.TotalTime);
            bool was = load.Ahead, ahead = load.Step((now - then).TotalSeconds, (total - taken).TotalSeconds);
            (then, taken) = (now, total);
            if (ahead == was) continue;
            if (ahead) Move(ProcessPriorityClass.Normal, ProcessPriorityClass.AboveNormal);
            else Move(ProcessPriorityClass.AboveNormal, ProcessPriorityClass.Normal);
            say(ahead ? "The program goes before the others again"
                : "The program takes the processors itself: it goes with the others, so that its page can answer");
        }
    }

    /// <summary>From one priority to the other, if it is at the first; the priority it has now, null where there is none to set.</summary>
    private static ProcessPriorityClass? Move(ProcessPriorityClass from, ProcessPriorityClass to)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var program = Process.GetCurrentProcess();
            if (program.PriorityClass == from) program.PriorityClass = to;
            return program.PriorityClass;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return null;   // (as before, then)
        }
    }
}
