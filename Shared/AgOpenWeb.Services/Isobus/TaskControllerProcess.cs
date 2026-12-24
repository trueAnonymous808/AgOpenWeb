// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// AgIO's ISOBUS window without the window: starts and stops AOG-TaskController (a program of its own, installed apart)
/// with the CAN adapter chosen, and keeps what it writes. Switched on, it is started again with the app.
/// </summary>
public sealed class TaskControllerProcess : IDisposable
{
    public const string DownloadPage = "https://github.com/GwnDaan/AOG-TaskController";
    private const string ProgramName = "AOG-TaskController";
    private const int KeptLines = 1000;

    /// <summary>The CAN adapters it knows and how many channels each has.</summary>
    public static readonly IReadOnlyList<(string Name, int Channels)> Adapters = new[]
    {
        ("PEAK-PCAN", 16), ("InnoMaker-USB2CAN", 2), ("Rusoku-TouCAN", 16), ("SYS-TEC-USB2CAN", 2),
    };

    private readonly ISettingsService _settings;
    private readonly ILogger? _logger;
    private readonly Func<string?> _find;
    private readonly object _sync = new();
    private readonly List<string> _log = new();
    private int _firstLine;
    private Process? _process;

    public TaskControllerProcess(ISettingsService settings, ILogger<TaskControllerProcess>? logger = null) : this(settings, logger, FindProgram) { }

    internal TaskControllerProcess(ISettingsService settings, ILogger? logger, Func<string?> find)
    {
        _settings = settings;
        _logger = logger;
        _find = find;
    }

    /// <summary>Programs can be started here (not on a phone or tablet).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid());

    public sealed record Adapter(string Name, int Channels);
    public sealed record State(bool Supported, bool Installed, bool Running, string Adapter, int Channel, IReadOnlyList<Adapter> Adapters, IReadOnlyList<string> Log, int Next);

    public State Look(int from)
    {
        bool installed = Supported && _find() != null;
        var (adapter, channel) = Chosen();
        lock (_sync)
        {
            int skip = Math.Clamp(from - _firstLine, 0, _log.Count);
            return new State(Supported, installed, Running, adapter, channel, Adapters.Select(a => new Adapter(a.Name, a.Channels)).ToList(),
                _log.Skip(skip).ToList(), _firstLine + _log.Count);
        }
    }

    private bool Running { get { try { return _process is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }

    // what was chosen, held to what there is
    private (string Adapter, int Channel) Chosen()
    {
        var s = _settings.Settings;
        var a = Adapters.FirstOrDefault(x => x.Name == s.IsobusAdapter);
        if (a.Name is null) a = Adapters[0];
        return (a.Name, Math.Clamp(s.IsobusChannel, 1, a.Channels));
    }

    /// <summary>The adapter and its channel (from 1); not while it runs.</summary>
    public void Choose(string adapter, int channel)
    {
        if (Running || !Adapters.Any(a => a.Name == adapter)) return;
        _settings.Settings.IsobusAdapter = adapter;
        _settings.Settings.IsobusChannel = channel;
        _settings.Settings.IsobusChannel = Chosen().Channel;
        _settings.Save();
    }

    /// <summary>With the app: only when it was left switched on.</summary>
    public void StartIfLeftOn() { if (_settings.Settings.IsobusRuns) Start(); }

    public void Start()
    {
        if (!Supported || Running) return;
        if (_find() is not { } path) { Log("AOG-TaskController is not installed"); return; }
        try
        {
            // one that was left running holds the CAN adapter
            foreach (var other in Process.GetProcessesByName(ProgramName))
                using (other)
                {
                    try { other.Kill(); other.WaitForExit(2000); }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
            var (adapter, channel) = Chosen();
            var start = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,   // unread, a full error pipe would stop it
                CreateNoWindow = true,
            };
            foreach (string a in new[] { "--can_adapter=" + adapter, "--can_channel=" + channel.ToString(CultureInfo.InvariantCulture), "--log_level=debug", "--log2file" })
                start.ArgumentList.Add(a);
            var p = new Process { StartInfo = start, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => Log(e.Data);
            p.ErrorDataReceived += (_, e) => Log(e.Data);
            p.Exited += (_, _) => Log(">>> AOG-TaskController stopped");
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            lock (_sync) { _process?.Dispose(); _process = p; }
            Log(">>> AOG-TaskController started: " + adapter + ", " + channel.ToString(CultureInfo.InvariantCulture));
            Remember(true);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            Log(ex.Message);
            _logger?.LogWarning(ex, "AOG-TaskController could not be started");
        }
    }

    public void Stop()
    {
        Remember(false);
        End();
    }

    private void Remember(bool on)
    {
        if (_settings.Settings.IsobusRuns == on) return;
        _settings.Settings.IsobusRuns = on;
        _settings.Save();
    }

    private void End()
    {
        try
        {
            if (_process is not { HasExited: false } p) return;
            // asked first, so it can leave the bus in order
            if (!p.CloseMainWindow() || !p.WaitForExit(5000)) p.Kill(true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }   // it has just ended
    }

    /// <summary>The app stops: so does the program it started (and it starts again with the app).</summary>
    public void Dispose()
    {
        End();
        _process?.Dispose();
    }

    private void Log(string? line)
    {
        if (string.IsNullOrEmpty(line)) return;
        lock (_sync)
        {
            _log.Add(line);
            if (_log.Count <= KeptLines) return;
            _log.RemoveAt(0);
            _firstLine++;
        }
    }

    private static string? FindProgram()
    {
        if (OperatingSystem.IsWindows()) return FindWindows();
        // elsewhere: on the search path or where programs built by hand go
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Append("/usr/local/bin").Append("/opt/AOG-TaskController/bin"))
            if (dir.Length > 0 && File.Exists(Path.Combine(dir, ProgramName))) return Path.Combine(dir, ProgramName);
        return null;
    }

    [SupportedOSPlatform("windows")]
    private static string? FindWindows()
    {
        foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using RegistryKey root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using RegistryKey? key = root.OpenSubKey(@"SOFTWARE\AOG-TaskController");
            if (key?.GetValue("")?.ToString() is { Length: > 0 } dir)
            {
                string exe = Path.Combine(dir, "bin", ProgramName + ".exe");
                if (File.Exists(exe)) return exe;
            }
        }
        return null;
    }
}
