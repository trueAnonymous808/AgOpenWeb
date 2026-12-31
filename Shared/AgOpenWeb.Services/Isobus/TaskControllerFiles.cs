// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading.Tasks;
using AgOpenWeb.Services.Update;
using Microsoft.Win32;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// Where AOG-TaskController is: one comes with this program (ThirdParty/AOG-TaskController), a newer one may have been
/// downloaded or installed since, and the newest is used. Looks for a new release and, when the operator says so, gets it: on
/// Linux into the data folder, on Windows with its own installer, for which Windows asks.
/// </summary>
internal sealed class TaskControllerFiles
{
    public const string Releases = "https://api.github.com/repos/AgOpenGPS-Official/AOG-TaskController/releases/latest";
    public const string ProgramName = "AOG-TaskController";
    private const string VersionFile = "version.txt";
    private static readonly Version Unknown = new(0, 0);

    public sealed record Copy(string Path, Version Version);
    public sealed record View(string? Version, string? Newest, bool IsNewer, string State, double Progress, string? Error);
    private sealed record Release(Version Version, string Url, long Size, string Sha256);

    private readonly string _beside, _downloaded;
    private readonly bool _windows;
    private readonly Func<HttpClient> _web;
    private readonly Func<IEnumerable<Copy>> _installed;
    private readonly Func<string, Task> _install;
    private readonly object _lock = new();
    private Release? _newest;
    private string _state = "";
    private string? _error;
    private double _progress;

    public TaskControllerFiles() : this(AppContext.BaseDirectory, AppDataRoot.Documents) { }

    internal TaskControllerFiles(string program, string data, bool? windows = null, Func<HttpClient>? web = null, Func<IEnumerable<Copy>>? installed = null, Func<string, Task>? install = null)
    {
        _beside = Path.Combine(program, "taskcontroller");
        _downloaded = Path.Combine(data, "TaskController");
        Settings = Path.Combine(data, "Isobus");
        _windows = windows ?? OperatingSystem.IsWindows();
        _web = web ?? ReleaseFile.NewClient;
        _installed = installed ?? Installed;
        _install = install ?? RunInstaller;
    }

    /// <summary>What it keeps, its settings and the work it notes, is kept with the program's own data, apart from those of one
    /// that AgOpenGPS starts on the same computer.</summary>
    public string Settings { get; }

    private string FileName => _windows ? ProgramName + ".exe" : ProgramName;

    /// <summary>The newest one there is; of two alike, the one that came with this program.</summary>
    public Copy? Find()
    {
        var all = new List<Copy>();
        void Folder(string dir)
        {
            string file = Path.Combine(dir, FileName);
            if (File.Exists(file)) all.Add(new Copy(file, VersionIn(dir)));
        }
        Folder(_beside);
        if (Directory.Exists(_downloaded))
            foreach (string dir in Directory.EnumerateDirectories(_downloaded)) Folder(dir);
        all.AddRange(_installed());
        return all.OrderByDescending(c => c.Version).FirstOrDefault();   // (a stable order: the first of two alike)
    }

    public View Look(Copy? here)
    {
        lock (_lock)
            return new View(here == null || here.Version == Unknown ? null : here.Version.ToString(), _newest?.Version.ToString(),
                IsNewer(here), _state, _progress, _error);
    }

    private bool IsNewer(Copy? here) => _newest != null && _newest.Version > (here?.Version ?? Unknown);

    /// <summary>Asks for the newest release. Without the internet nothing is said: in the field that is usual.</summary>
    public Task Check() => Start("checking", async () =>
    {
        try
        {
            using var web = _web();
            var found = Parse(await web.GetStringAsync(Releases).ConfigureAwait(false));
            lock (_lock) _newest = found;
        }
        catch (Exception e) when (NotAnswered(e)) { }
    });

    // (a method: written out in the filter it could keep _lock locked, FilterKeepsNoLockTests)
    private static bool NotAnswered(Exception e) =>
        e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException;

    /// <summary>Downloads and installs the newest release. <paramref name="stop"/> is called once the download is found whole,
    /// before any file changes; <paramref name="after"/> at the end, whatever came of it.</summary>
    public Task Get(Action stop, Action after)
    {
        Release? release;
        var here = Find();
        lock (_lock) release = IsNewer(here) ? _newest : null;
        if (release == null) return Task.CompletedTask;
        return Start("downloading", async () =>
        {
            string temp = Directory.CreateTempSubdirectory("aog-tc-").FullName, file = Path.Combine(temp, _windows ? "setup.exe" : "package.tar.gz");
            bool stopped = false;
            try
            {
                using (var web = _web())
                    await ReleaseFile.DownloadAsync(web, release.Url, release.Size, release.Sha256, file, p => { lock (_lock) _progress = p; }).ConfigureAwait(false);
                lock (_lock) _state = "installing";
                stopped = true;
                stop();
                if (_windows) await _install(file).ConfigureAwait(false);
                else Unpack(file, release.Version);
                if (Find() is not { } now || now.Version < release.Version) throw new InvalidDataException("The new version was not installed");
            }
            finally
            {
                Delete(temp);
                if (stopped) after();
            }
        });
    }

    private Task Start(string state, Func<Task> work)
    {
        lock (_lock)
        {
            if (_state.Length > 0) return Task.CompletedTask;
            _state = state;
            _error = null;
            _progress = 0;
        }
        return Task.Run(async () =>
        {
            string? error = null;
            try { await work().ConfigureAwait(false); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { error = "No answer from the internet"; }
            catch (Exception e) { error = e.Message; }
            lock (_lock) { _state = ""; _error = error; }
        });
    }

    // Linux: into a folder of its own, and only when it is whole do the older downloads go.
    private void Unpack(string file, Version version)
    {
        string to = Path.Combine(_downloaded, version.ToString()), all = Path.Combine(_downloaded, "unpacking");
        Delete(all);
        Directory.CreateDirectory(all);
        try
        {
            using (var bytes = File.OpenRead(file))
            using (var plain = new GZipStream(bytes, CompressionMode.Decompress))
                TarFile.ExtractToDirectory(plain, all, overwriteFiles: false);
            string found = Directory.EnumerateFiles(all, FileName, SearchOption.AllDirectories).FirstOrDefault()
                ?? throw new InvalidDataException("The new version was not installed");
            string dir = Path.GetDirectoryName(found)!;
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(found, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.WriteAllText(Path.Combine(dir, VersionFile), version.ToString());
            Delete(to);
            Directory.Move(dir, to);
        }
        finally { Delete(all); }
        foreach (string old in Directory.EnumerateDirectories(_downloaded))
            if (old != to) Delete(old);
    }

    private static void Delete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private Release? Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!Version.TryParse((doc.RootElement.GetProperty("tag_name").GetString() ?? "").TrimStart('v'), out var version)) return null;
        string? end = _windows ? "-win64.exe" : RuntimeInformation.ProcessArchitecture switch
        {
            _ when !OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() => null,
            Architecture.Arm64 => "-linux-aarch64.tar.gz",
            Architecture.X64 => "-linux-x86_64.tar.gz",
            _ => null,
        };
        if (end == null) return null;
        foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "", digest = a.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            // (without the sum it cannot be checked, so it is not offered)
            if (name.StartsWith(ProgramName, StringComparison.Ordinal) && name.EndsWith(end, StringComparison.Ordinal) && digest.StartsWith("sha256:", StringComparison.Ordinal))
                return new Release(version, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64(), digest[7..]);
        }
        return null;
    }

    private static Version VersionIn(string dir)
    {
        try { return Version.TryParse(File.ReadAllText(Path.Combine(dir, VersionFile)).Trim(), out var v) ? v : Unknown; }
        catch (IOException) { return Unknown; }
    }

    // Its own installer, without its pages; it needs an administrator, so Windows asks on this computer's screen.
    private static async Task RunInstaller(string file)
    {
        try
        {
            // (a service has no screen to be asked on, and the rights already)
            var start = Environment.UserInteractive ? new ProcessStartInfo(file, "/S") { UseShellExecute = true, Verb = "runas" } : new ProcessStartInfo(file, "/S") { UseShellExecute = false };
            using var p = Process.Start(start) ?? throw new InvalidDataException("The new version was not installed");
            await p.WaitForExitAsync().ConfigureAwait(false);
            if (p.ExitCode != 0) throw new InvalidDataException("The new version was not installed");
        }
        catch (Win32Exception) { throw new InvalidDataException("The new version was not installed"); }   // the answer to Windows was no
    }

    private static IEnumerable<Copy> Installed()
    {
        if (OperatingSystem.IsWindows()) return InstalledWindows();
        // elsewhere: on the search path or where programs built by hand go
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Append("/usr/local/bin").Append("/opt/AOG-TaskController/bin")
            .Where(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, ProgramName))).Select(dir => new Copy(Path.Combine(dir, ProgramName), VersionIn(dir)));
    }

    [SupportedOSPlatform("windows")]
    private static List<Copy> InstalledWindows()
    {
        var all = new List<Copy>();
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\" + ProgramName);
            if (key?.GetValue("")?.ToString() is not { Length: > 0 } dir) continue;
            string exe = Path.Combine(dir, "bin", ProgramName + ".exe");
            if (!File.Exists(exe)) continue;
            using RegistryKey? listed = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + ProgramName);
            all.Add(new Copy(exe, Version.TryParse(listed?.GetValue("DisplayVersion")?.ToString(), out var v) ? v : Unknown));
        }
        return all;
    }
}
