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
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// AgIO's ISOBUS window without the window: starts and stops AOG-TaskController (a program of its own that comes with this one, <see cref="TaskControllerFiles"/>)
/// with the CAN adapter chosen, and keeps what it writes. Switched on, it is started again with the app, and when it ends by itself
/// (it does when the adapter does not answer as it starts: at the start of the machine the network mostly comes later).
/// </summary>
public sealed class TaskControllerProcess : IDisposable
{
    public const string DownloadPage = "https://github.com/GwnDaan/AOG-TaskController";
    private const string ProgramName = TaskControllerFiles.ProgramName;
    private const int KeptLines = 1000;

    // It says every 2 s that it could not send, when no other device on the bus takes its messages.
    private const string NotSent = "Failed to send TC Status message";
    private const double SilentAfterS = 5, NotSentAnyMoreS = 5;

    private const string SocketCan = "SocketCAN";
    private const string Proemion = "Proemion";   // on the network: it has an address, no channels

    // The CAN adapters it knows and how many channels each has. On Linux the system drives them all: channel 1 is can0.
    private static readonly IReadOnlyList<(string Name, int Channels)> OnWindows = new[]
    {
        ("PEAK-PCAN", 16), ("InnoMaker-USB2CAN", 2), ("Rusoku-TouCAN", 16), ("SYS-TEC-USB2CAN", 2),
        ("candleLight", 8), ("Kvaser", 8), (Proemion, 0),
    };
    private static readonly IReadOnlyList<(string Name, int Channels)> OnLinux = new[] { (SocketCan, 4), (Proemion, 0) };

    private readonly ISettingsService _settings;
    private readonly ILogger? _logger;
    private readonly TaskControllerFiles _files;
    private readonly IReadOnlyList<(string Name, int Channels)> _adapters;
    private readonly object _sync = new();
    private readonly List<string> _log = new();
    private int _firstLine;
    private double _notSentSince = double.NaN, _notSentLast = double.NaN;
    private Process? _process;

    // Starting and ending, one at a time (_sync is only for what is told to the window)
    private readonly object _turn = new();
    private volatile bool _wanted;   // started and not told to stop: running, or about to be started again
    private bool _afterUpdate;       // stopped for an update only, and started again after it
    private bool _closed;            // the program ends: nothing is started any more
    private int _ended;              // how many times in a row it ended by itself
    private double _startedAt;
    private Timer? _again;
    internal double AgainAfterS = 10;                                             // then twice, then always three times that
    internal Func<string, Process[]> Others = Process.GetProcessesByName;         // (for the tests)
    private const double HeldS = 60;                                              // running this long it was a good start

    public TaskControllerProcess(ISettingsService settings, ILogger<TaskControllerProcess>? logger = null) : this(settings, logger, new TaskControllerFiles(), OperatingSystem.IsLinux()) { }

    internal TaskControllerProcess(ISettingsService settings, ILogger? logger, TaskControllerFiles files, bool linux)
    {
        _settings = settings;
        _logger = logger;
        _files = files;
        _adapters = linux ? OnLinux : OnWindows;
    }

    /// <summary>Programs can be started here (not on a phone or tablet).</summary>
    public static bool Supported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || (OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid());

    public sealed record Adapter(string Name, int Channels);
    public sealed record State(bool Supported, bool Installed, bool Running, string Adapter, int Channel, string Address, IReadOnlyList<Adapter> Adapters, IReadOnlyList<string> Log, int Next,
        string? Version, string? Newest, bool IsNewer, string Update, double Progress, string? UpdateError, bool BusSilent, bool Again);

    public State Look(int from)
    {
        var here = Supported ? _files.Find() : null;
        var files = _files.Look(here);
        var (adapter, channel) = Chosen();
        lock (_sync)
        {
            int skip = Math.Clamp(from - _firstLine, 0, _log.Count);
            return new State(Supported, here != null, Running, adapter, channel, _settings.Settings.IsobusAddress, _adapters.Select(a => new Adapter(a.Name, a.Channels)).ToList(),
                _log.Skip(skip).ToList(), _firstLine + _log.Count,
                files.Version, files.Newest, files.IsNewer, files.State, files.Progress, files.Error, Running && Silent(Now), _wanted && !Running);
        }
    }

    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>Nobody answers on the CAN bus: for a while now it could send nothing (a message counts as sent once another device
    /// has taken it: the cable is out, the implement has no power, or the two wires are swapped).</summary>
    internal bool Silent(double now) { lock (_sync) return now - _notSentLast < NotSentAnyMoreS && _notSentLast - _notSentSince >= SilentAfterS; }

    private bool Running { get { try { return _process is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }

    // what was chosen, held to what there is
    private (string Adapter, int Channel) Chosen()
    {
        var s = _settings.Settings;
        var a = _adapters.FirstOrDefault(x => x.Name == s.IsobusAdapter);
        if (a.Name is null) a = _adapters[0];
        return (a.Name, Math.Clamp(s.IsobusChannel, 1, Math.Max(1, a.Channels)));
    }

    /// <summary>The adapter and its channel (from 1), or the address of one on the network ("192.168.5.60", with ":port" if it
    /// has another than usual); not while it runs.</summary>
    public void Choose(string adapter, int channel, string? address = null)
    {
        lock (_turn)   // (not while it is being started with the one before)
        {
            if (Running || !_adapters.Any(a => a.Name == adapter)) return;
            if (address != null)
            {
                address = address.Trim();
                if (address.Length > 80 || address.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or ':' or '-'))) return;
                _settings.Settings.IsobusAddress = address;
            }
            _settings.Settings.IsobusAdapter = adapter;
            _settings.Settings.IsobusChannel = channel;
            _settings.Settings.IsobusChannel = Chosen().Channel;
            _settings.Save();
        }
    }

    /// <summary>Looks whether there is a newer AOG-TaskController (the window was opened).</summary>
    public Task Check() => Supported ? _files.Check() : Task.CompletedTask;

    /// <summary>Gets the newer one. What runs is stopped for the change and started again after it.</summary>
    public Task Update()
    {
        if (!Supported) return Task.CompletedTask;
        return _files.Get(
            () => { lock (_turn) { _afterUpdate = _wanted; End(); } },
            () => { lock (_turn) { if (_afterUpdate) Start(); _afterUpdate = false; } });
    }

    /// <summary>With the app: only when it was left switched on.</summary>
    public void StartIfLeftOn() { if (_settings.Settings.IsobusRuns) Start(); }

    public void Start()
    {
        lock (_turn)
        {
            if (Running) return;
            _ended = 0;
            TryStart(byItself: false);
        }
    }

    // It ended and nobody told it to: started again after a while, seldomer each time.
    private void Ended(Process p)
    {
        Log(">>> AOG-TaskController stopped");
        lock (_turn)
        {
            if (!_wanted || p != _process) return;
            if (Now - _startedAt > HeldS) _ended = 0;
            StartAgainLater();
        }
    }

    private void StartAgainLater()
    {
        _wanted = true;
        double wait = AgainAfterS * Math.Min(++_ended, 3);
        Log(string.Create(CultureInfo.InvariantCulture, $">>> AOG-TaskController is started again in {wait:0.#} s"));
        _again?.Dispose();
        _again = new Timer(_ => { lock (_turn) if (_wanted && !Running && !TryStart(byItself: true)) StartAgainLater(); }, null, TimeSpan.FromSeconds(wait), Timeout.InfiniteTimeSpan);
    }

    // false: something is in the way
    private bool TryStart(bool byItself)
    {
        if (!Supported || _closed) return false;
        try
        {
            if (_files.Find()?.Path is not { } path) { Log("AOG-TaskController is not installed"); return false; }
            var (adapter, channel) = Chosen();
            string where = adapter == Proemion ? _settings.Settings.IsobusAddress
                : adapter == SocketCan ? "can" + (channel - 1).ToString(CultureInfo.InvariantCulture) : channel.ToString(CultureInfo.InvariantCulture);
            if (where.Length == 0) { Log(OperatorText.Say("Give the address of the CAN adapter first").Wire); return false; }
            // One that was left running holds the CAN adapter. (Not when it only starts again: ours has ended, so that one is
            // another program's, and the two would end each other for ever.)
            var others = Others(ProgramName);
            foreach (var other in others)
                using (other)
                {
                    if (byItself) continue;
                    try { other.Kill(); other.WaitForExit(2000); }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }
                }
            if (byItself && others.Length > 0) return false;
            var start = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,   // unread, a full error pipe would stop it
                CreateNoWindow = true,
            };
            start.Environment["XDG_CONFIG_HOME"] = _files.Settings;   // (it reads this on Windows too)
            HeardOnThisDevice(Path.Combine(_files.Settings, ProgramName, "settings.json"));
            foreach (string a in new[] { "--can_adapter=" + adapter, "--can_channel=" + where })
                start.ArgumentList.Add(a);
            var p = new Process { StartInfo = start, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) => Heard(e.Data, Now);
            p.ErrorDataReceived += (_, e) => Heard(e.Data, Now);
            // Not at once: asked whether it still runs, the process itself says that it ended, to whoever asked and with what that one
            // holds (Look has _sync, and one that starts it _turn: each would wait for the other for good).
            p.Exited += (_, _) => ThreadPool.QueueUserWorkItem(_ => Ended(p));
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            lock (_sync) { _process?.Dispose(); _process = p; _notSentSince = _notSentLast = double.NaN; }
            _startedAt = Now;
            _wanted = true;
            Log(">>> AOG-TaskController started: " + adapter + ", " + where);
            Remember(true);
            return true;
        }
        catch (Exception ex) when (NotStarted(ex))
        {
            Log(ex.Message);
            _logger?.LogWarning(ex, "AOG-TaskController could not be started");
            return false;
        }
    }

    // (a method: written out in the filter it could keep _sync locked, FilterKeepsNoLockTests)
    private static bool NotStarted(Exception ex) =>
        ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException;

    // It answers to <subnet>.255 only, 192.168.5 as it comes, so on any other network it was never heard. It runs on this
    // device: 127.0.0 always reaches the program, with a network or without. The rest of its settings are the operator's.
    internal static void HeardOnThisDevice(string file)
    {
        JsonObject? all = null;
        try { if (File.Exists(file)) all = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; }
        catch (JsonException) { }   // damaged: it would not start with it
        all ??= new JsonObject();
        all["subnet"] = new JsonArray(127, 0, 0);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        Storage.AtomicJsonFile.WriteAtomic(file, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public void Stop()
    {
        lock (_turn)   // (one that is just being started remembers that it runs)
        {
            _afterUpdate = false;
            Remember(false);
            End();
        }
    }

    private void Remember(bool on)
    {
        if (_settings.Settings.IsobusRuns == on) return;
        _settings.Settings.IsobusRuns = on;
        _settings.Save();
    }

    private void End()
    {
        lock (_turn)
        {
            _wanted = false;
            _again?.Dispose();
            try
            {
                if (_process is not { HasExited: false } p) return;
                // asked first, so it can leave the bus in order
                if (!AskToEnd(p) || !p.WaitForExit(5000)) p.Kill(true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }   // it has just ended
        }
    }

    // It has no window to close on Linux: there SIGTERM is the way to ask.
    private static bool AskToEnd(Process p) => OperatingSystem.IsLinux() ? kill(p.Id, 15) == 0 : p.CloseMainWindow();

    [DllImport("libc")]
    private static extern int kill(int pid, int signal);

    /// <summary>The app stops: so does the program it started (and it starts again with the app).</summary>
    public void Dispose()
    {
        lock (_turn)
        {
            _closed = true;
            End();
            _process?.Dispose();
        }
    }

    /// <summary>A line it wrote, at this time (s).</summary>
    internal void Heard(string? line, double now)
    {
        if (line != null && line.Contains(NotSent, StringComparison.Ordinal))
            lock (_sync)
            {
                if (!(now - _notSentLast < NotSentAnyMoreS)) _notSentSince = now;
                _notSentLast = now;
            }
        Log(line);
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
}
