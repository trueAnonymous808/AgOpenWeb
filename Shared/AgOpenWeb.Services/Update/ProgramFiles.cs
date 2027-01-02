// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AgOpenWeb.Services.Update;

/// <summary>
/// The files of the program, changed for a new version that <see cref="ProgramUpdate"/> has unpacked beside them. Done when the
/// program starts, before anything is loaded or steers: a file in use can be renamed, so the old files go to
/// <see cref="OldFolder"/> and the new ones take their place. If the new version never gets running (<see cref="Started"/>), the next
/// start puts the old ones back. They stay there afterwards too, until the next update: the operator can go back to them
/// (<see cref="SetBack"/>), and forward again.
/// </summary>
public static class ProgramFiles
{
    public const string NewFolder = "update-new", OldFolder = "update-old";
    private const string ReadyFile = "update-ready.json", StateFile = "update-state.json", BeforeFile = "update-before.json", Main = "AgOpenWeb.Desktop.dll";

    /// <param name="Back">It is the version before, in <see cref="OldFolder"/>.</param>
    public sealed record Ready(string Version, bool Back = false);
    // (a version from before there was a way back reads these too: what is new in them may be missed by it)
    private sealed record State(string Version, bool Done, int Starts, List<string> Added, Kept? Back = null);
    /// <param name="Added">What the version after it has brought along: it goes when this one comes back.</param>
    private sealed record Kept(string Version, List<string> Added);

    public static Ready? Waiting(string program) => Read<Ready>(Path.Combine(program, ReadyFile));

    /// <summary>The unpacked files are whole: the next start takes them.</summary>
    public static void SetReady(string program, string version) => Write(Path.Combine(program, ReadyFile), new Ready(version));

    /// <summary>The version that was here before this one and is kept; null: none.</summary>
    public static string? Before(string program) => KeptOne(program)?.Version;

    private static Kept? KeptOne(string program) => File.Exists(Path.Combine(program, OldFolder, Main)) ? Read<Kept>(Path.Combine(program, BeforeFile)) : null;

    /// <summary>The next start takes the version before. False: none is kept.</summary>
    public static bool SetBack(string program)
    {
        if (KeptOne(program) is not { } kept) return false;
        Forget(program);
        Write(Path.Combine(program, ReadyFile), new Ready(kept.Version, true));
        return true;
    }

    /// <summary>Drop what is waiting (or was left half unpacked). The version before stays.</summary>
    public static void Forget(string program)
    {
        File.Delete(Path.Combine(program, ReadyFile));
        if (Directory.Exists(Path.Combine(program, NewFolder))) Directory.Delete(Path.Combine(program, NewFolder), true);
    }

    /// <summary>First thing at a start. True: the files were changed (or put back), so the program must be started again.</summary>
    public static bool AtStart(string program, Action<string> log)
    {
        try
        {
            string statePath = Path.Combine(program, StateFile);
            if (Read<State>(statePath) is { } state)
            {
                // the start after the change is the new version's own; one more means that it never got running
                if (state.Done && state.Starts == 0) { Write(statePath, state with { Starts = 1 }); return false; }
                PutBack(program, state);
                log($"version {state.Version} did not start: the one before is back");
                return true;
            }
            if (Waiting(program) is not { } ready) return false;
            string from = Path.Combine(program, NewFolder);
            Kept? back = ready.Back ? KeptOne(program) : null;
            if (back is not null)
            {
                if (Directory.Exists(from)) Directory.Delete(from, true);
                Directory.Move(Path.Combine(program, OldFolder), from);
            }
            if (!Directory.Exists(from)) { Forget(program); return false; }
            Change(program, from, ready.Version, back);
            log($"version {ready.Version} is in place");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log("the update could not be put in place: " + e.Message);
            return false;
        }
    }

    /// <summary>This version runs: the files of the one before are not needed for it any more, and are kept for a way back.</summary>
    public static void Started(string program)
    {
        string old = Path.Combine(program, OldFolder), statePath = Path.Combine(program, StateFile);
        try
        {
            var state = Read<State>(statePath);
            File.Delete(statePath);   // first: from here on nothing is put back by itself
            if (state is { Done: true } && VersionOf(Path.Combine(old, Main)) is { } version) Write(Path.Combine(program, BeforeFile), new Kept(version, state.Added));
            if (KeptOne(program) is null)
            {
                File.Delete(Path.Combine(program, BeforeFile));
                if (Directory.Exists(old)) Directory.Delete(old, true);
            }
            if (Waiting(program) == null) Forget(program);   // (of a version that was taken back)
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* left over: the next update clears it */ }
    }

    /// <summary>The version of the program's main file; null: there is none that can be read.</summary>
    internal static Func<string, string?> VersionOf { get; set; } = path =>
    {
        try { return System.Reflection.AssemblyName.GetAssemblyName(path).Version?.ToString(); }
        catch (Exception e) when (e is IOException or BadImageFormatException or UnauthorizedAccessException) { return null; }
    };

    private static void Change(string program, string from, string version, Kept? back)
    {
        string old = Path.Combine(program, OldFolder), statePath = Path.Combine(program, StateFile);
        File.Delete(Path.Combine(program, BeforeFile));
        if (Directory.Exists(old)) Directory.Delete(old, true);
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(from, f)).ToList();
        var state = new State(version, false, 0, files.Where(f => !File.Exists(Path.Combine(program, f))).ToList(), back);
        Write(statePath, state);
        try
        {
            foreach (string f in files)
            {
                string here = Path.Combine(program, f);
                if (File.Exists(here)) Move(here, Path.Combine(old, f));
                Move(Path.Combine(from, f), here);
            }
            foreach (string f in back?.Added ?? [])
                if (!files.Contains(f) && File.Exists(Path.Combine(program, f))) Move(Path.Combine(program, f), Path.Combine(old, f));
            Write(statePath, state with { Done = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            PutBack(program, state);
            if (back is null) Forget(program);
            throw;
        }
        Forget(program);
    }

    private static void PutBack(string program, State state)
    {
        string old = Path.Combine(program, OldFolder);
        if (Directory.Exists(old))
            foreach (string f in Directory.EnumerateFiles(old, "*", SearchOption.AllDirectories).ToList())
            {
                string rel = Path.GetRelativePath(old, f), here = Path.Combine(program, rel);
                // (the running program's own files cannot be deleted, only renamed)
                if (File.Exists(here)) Move(here, Path.Combine(program, NewFolder, rel));
                Move(f, here);
            }
        foreach (string f in state.Added)
            if (File.Exists(Path.Combine(program, f))) Move(Path.Combine(program, f), Path.Combine(program, NewFolder, f));
        File.Delete(Path.Combine(program, StateFile));
        File.Delete(Path.Combine(program, ReadyFile));
        if (state is not { Back: { } back, Done: false }) return;
        // The way back was cut off: the version before is whole again, and kept as it was. (One that did not start is not.)
        if (Directory.Exists(old)) Directory.Delete(old, true);
        Directory.Move(Path.Combine(program, NewFolder), old);
        Write(Path.Combine(program, BeforeFile), back);
    }

    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Move(from, to, overwrite: true);
    }

    private static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (JsonException) { return null; }
    }

    private static void Write<T>(string path, T value) => AtomicFile.WriteText(path, JsonSerializer.Serialize(value));
}
