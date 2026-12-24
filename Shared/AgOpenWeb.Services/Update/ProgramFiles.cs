// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace AgOpenWeb.Services.Update;

/// <summary>
/// The files of the program, changed for a new version that <see cref="ProgramUpdate"/> has unpacked beside them. Done when the
/// program starts, before anything is loaded or steers: a file in use can be renamed, so the old files go to
/// <see cref="OldFolder"/> and the new ones take their place. The old ones stay until the new version has started
/// (<see cref="Started"/>); if it never does, the next start puts them back.
/// </summary>
public static class ProgramFiles
{
    public const string NewFolder = "update-new", OldFolder = "update-old";
    private const string ReadyFile = "update-ready.json", StateFile = "update-state.json";

    public sealed record Ready(string Version);
    private sealed record State(string Version, bool Done, int Starts, List<string> Added);

    public static Ready? Waiting(string program) => Read<Ready>(Path.Combine(program, ReadyFile));

    /// <summary>The unpacked files are whole: the next start takes them.</summary>
    public static void SetReady(string program, string version) => Write(Path.Combine(program, ReadyFile), new Ready(version));

    /// <summary>Drop what is waiting (or was left half unpacked).</summary>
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
            if (!Directory.Exists(from)) { Forget(program); return false; }
            Change(program, from, ready.Version);
            log($"version {ready.Version} is in place");
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            log("the update could not be put in place: " + e.Message);
            return false;
        }
    }

    /// <summary>This version runs: the files of the one before are not needed any more.</summary>
    public static void Started(string program)
    {
        try
        {
            File.Delete(Path.Combine(program, StateFile));
            if (Directory.Exists(Path.Combine(program, OldFolder))) Directory.Delete(Path.Combine(program, OldFolder), true);
            if (Waiting(program) == null) Forget(program);   // (of a version that was taken back)
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* left over: the next update clears it */ }
    }

    private static void Change(string program, string from, string version)
    {
        string old = Path.Combine(program, OldFolder), statePath = Path.Combine(program, StateFile);
        if (Directory.Exists(old)) Directory.Delete(old, true);
        var files = Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(from, f)).ToList();
        var state = new State(version, false, 0, files.Where(f => !File.Exists(Path.Combine(program, f))).ToList());
        Write(statePath, state);
        try
        {
            foreach (string f in files)
            {
                string here = Path.Combine(program, f);
                if (File.Exists(here)) Move(here, Path.Combine(old, f));
                Move(Path.Combine(from, f), here);
            }
            Write(statePath, state with { Done = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            PutBack(program, state);
            Forget(program);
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

    private static void Write<T>(string path, T value)
    {
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
        File.Move(path + ".tmp", path, overwrite: true);
    }
}
