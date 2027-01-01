// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Configurator;

/// <summary>The serial ports of the computer the app runs on: their names, opening one at 134 baud, on which a running
/// Teensy starts its bootloader, and opening one to talk over it. <paramref name="Cable"/>: an implement's terminal may be looked
/// for on it (null: on each). Registered by a head that has serial ports.</summary>
public sealed record HostSerialPorts(Func<IReadOnlyList<string>> Names, Func<string, bool> RebootTeensy, Func<string, int, Serial.IHostSerialPort>? Open = null, Func<string, bool>? Cable = null)
{
    /// <summary>A port with a cable on it: one of the computer's own or an adapter's. Not a device that speaks USB itself (a
    /// Teensy, a receiver, a CAN adapter) and not Bluetooth: nothing is sent to those unasked. <paramref name="device"/>: what
    /// Windows calls it (SERIALCOMM in the registry).</summary>
    public static bool IsCable(string port, string? device = null)
    {
        string[] not = ["ttyACM", "rfcomm", "usbmodem", "Bluetooth", "/dev/tty."];   // (each port of a Mac is there twice)
        return !not.Any(n => port.Contains(n, StringComparison.Ordinal))
            && device?.Contains("USBSER", StringComparison.OrdinalIgnoreCase) != true && device?.Contains("BthModem", StringComparison.OrdinalIgnoreCase) != true;
    }
}

/// <summary>
/// AgIO's module configurator without its window: puts a firmware on the AiO board's Teensy (over the network, or over
/// the host's USB) and sets up the GNSS receivers (UM982, u-blox F9P) through the module. One job at a time, on a
/// worker thread; the page asks for <see cref="Look"/> while it is open. A question ("write it?") stops the job until
/// <see cref="Reply"/>; unanswered for two minutes counts as no.
/// </summary>
public sealed class ModuleConfigurator : IDisposable
{
    private const byte PgnGnssReply = 0xB0, PgnFirmwareUpdate = 0xB1;
    private const int PortGps1Commands = 2233, PortGps2Commands = 2234;
    private const int KeptLines = 400;

    private readonly IUdpCommunicationService _udp;
    private readonly CorrectionCommandGate? _gate;
    private readonly HostSerialPorts? _serial;
    private readonly Serial.SerialLinks? _links;
    private readonly ILogger? _logger;
    private readonly FirmwareCatalog _catalog = new();
    private readonly NetFirmwareUpdater _net;
    private readonly object _sync = new();
    private readonly List<string> _log = new();
    private int _firstLine;             // the number of _log[0]
    private bool _loaded;

    private string _job = "";           // what runs now; empty when nothing does
    private bool _writing;              // a firmware is being written: not to be stopped or switched off
    private double _progress;
    private string _status = "";
    private CancellationTokenSource? _cancel;
    private string? _question;
    private TaskCompletionSource<bool>? _reply;

    private int _port = 1;              // 1 position receiver, 2 heading receiver
    private ReceiverKind _kind = ReceiverKind.Unknown;
    private readonly object _answerLock = new();
    private Func<int, byte[], bool>? _awaited;
    private readonly AutoResetEvent _answered = new(false);

    /// <summary>Whether the tractor steers or moves: nothing is written to a module or receiver then.</summary>
    public Func<bool> Working { get; set; } = () => false;

    /// <summary>How long the module is left alone after an update before it is asked again.</summary>
    internal TimeSpan RestartWait { get; set; } = TimeSpan.FromSeconds(15);

    public ModuleConfigurator(IUdpCommunicationService udp, INtripClientService? ntrip = null, HostSerialPorts? serial = null, ILogger<ModuleConfigurator>? logger = null, Serial.SerialLinks? links = null)
    {
        _links = links;
        _serial = serial;
        _udp = udp;
        _gate = ntrip?.CommandGate;
        _logger = logger;
        _net = new NetFirmwareUpdater((data, module) => _udp.SendToModulePort(data, NetFirmwareUpdater.Port, module));
        _udp.DataReceived += OnData;
    }

    public void Dispose()
    {
        _udp.DataReceived -= OnData;
        _cancel?.Cancel();
        _reply?.TrySetResult(false);
    }

    // ---- what the page shows ----

    public sealed record Firmware(int Id, string Name, string Group, bool Modified, bool Available);
    public sealed record State(string Job, bool Writing, double Progress, string Status, string? Question, string Receiver, int Port,
        bool Usb, IReadOnlyList<string> SerialPorts, IReadOnlyList<Firmware> Firmwares, IReadOnlyList<string> Presets, IReadOnlyList<string> Log, int Next);

    /// <summary>The state now, with the log lines from number <paramref name="from"/> on.</summary>
    public State Look(int from)
    {
        if (!_loaded) { _loaded = true; lock (_catalog) _catalog.LoadLocal(); }
        IReadOnlyList<string> ports;
        try { ports = _serial?.Names() ?? Array.Empty<string>(); } catch (Exception) { ports = Array.Empty<string>(); }
        List<Firmware> firmwares;
        lock (_catalog) firmwares = _catalog.Entries.Select((f, i) => new Firmware(i, f.Name, f.Group, f.Modified, f.Available)).ToList();
        var presets = Presets().Select(p => p.Name).ToList();
        lock (_sync)
        {
            int skip = Math.Clamp(from - _firstLine, 0, _log.Count);
            return new State(_job, _writing, _progress, _status, _question, _kind switch { ReceiverKind.Um982 => "UM982", ReceiverKind.UbloxF9P => "u-blox F9P", _ => "" },
                _port, TeensyLoader.Supported, ports, firmwares, presets, _log.Skip(skip).ToList(), _firstLine + _log.Count);
        }
    }

    private void Log(string line)
    {
        lock (_sync)
        {
            _log.Add(DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line);
            if (_log.Count <= KeptLines) return;
            _firstLine += _log.Count - KeptLines;
            _log.RemoveRange(0, _log.Count - KeptLines);
        }
    }

    private void Step(double progress, string status) { lock (_sync) { _progress = Math.Clamp(progress, 0, 1); _status = status; } }

    // ---- the jobs ----

    /// <summary>Starts a job by its name; false when one runs already or there is no such job.</summary>
    public bool Start(string what, string arg)
    {
        Func<CancellationToken, Task>? job = what switch
        {
            "refresh" => c => Task.Run(() => Refresh(c)),
            "net" => c => NetFlash(arg, c),
            "usb" => c => UsbFlash(arg, c),
            "bootloader" => _ => Task.Run(() => Bootloader(arg)),
            "port" => _ => { SetPort(arg == "2" ? 2 : 1); return Task.CompletedTask; },
            "detect" => _ => Task.Run(Detect),
            "preset" => _ => Task.Run(() => SendPreset(arg)),
            "save" => _ => Task.Run(SaveReceiver),
            "command" => _ => Task.Run(() => SendCommand(arg)),
            _ => null,
        };
        if (job is null) return false;
        CancellationTokenSource cancel;
        lock (_sync)
        {
            if (_job.Length > 0) return false;
            _job = what;
            _status = "";
            _progress = 0;
            _cancel?.Dispose();
            _cancel = cancel = new CancellationTokenSource();
        }
        _ = Run(job, cancel.Token);
        return true;
    }

    private async Task Run(Func<CancellationToken, Task> job, CancellationToken cancel)
    {
        try { await job(cancel).ConfigureAwait(false); }
        catch (Exception ex) { Log("Failed: " + ex.Message); Step(0, ""); }
        finally
        {
            lock (_sync) { _job = ""; _writing = false; _question = null; _reply = null; }
        }
    }

    /// <summary>The job is to end; one that writes a firmware over the network stops between two pieces (nothing is installed then).</summary>
    public void Stop() { lock (_sync) { _cancel?.Cancel(); _reply?.TrySetResult(false); } }

    /// <summary>The answer to <see cref="State.Question"/>.</summary>
    public void Reply(bool yes) { lock (_sync) _reply?.TrySetResult(yes); }

    private async Task<bool> Ask(string question)
    {
        TaskCompletionSource<bool> reply;
        lock (_sync)
        {
            _question = question;
            _reply = reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        bool yes = await Task.WhenAny(reply.Task, Task.Delay(TimeSpan.FromMinutes(2))).ConfigureAwait(false) == reply.Task && reply.Task.Result;
        lock (_sync) { _question = null; _reply = null; }
        return yes;
    }

    private bool Refused()
    {
        if (!Working()) return false;
        Log("Not now: stop the tractor and switch autosteer off first");
        return true;
    }

    // ---- firmware ----

    private void Refresh(CancellationToken cancel)
    {
        Log("Downloading the list of firmwares...");
        // the catalog of the page stays readable meanwhile
        var fresh = new FirmwareCatalog();
        int n = fresh.Refresh((done, total, name) => Step(total > 0 ? (double)done / total : 0, name), cancel,
            problem => Log("Download failed - the saved list is used: " + problem));
        lock (_catalog) _catalog.LoadLocal();
        Step(1, "");
        Log("Downloaded: " + n);
        Log("Firmwares on this device: " + fresh.Entries.Count(e => e.Available));
    }

    private FirmwareEntry? Chosen(string arg)
    {
        FirmwareEntry? f = null;
        lock (_catalog)
            if (int.TryParse(arg, out int id) && id >= 0 && id < _catalog.Entries.Count) f = _catalog.Entries[id];
        if (f is null) Log("Choose a firmware first");
        else if (!f.Available) { Log("Not downloaded yet: download the list first"); f = null; }
        return f;
    }

    private void Bootloader(string port)
    {
        if (port.Length == 0 || _serial is null) return;
        _links?.LendPort(port);   // it may be the module's own port
        Log(_serial.RebootTeensy(port) ? "Bootloader requested: " + port : "Could not open: " + port);
    }

    // arg: firmware number, then the serial port a running Teensy may be on (or nothing)
    private async Task UsbFlash(string arg, CancellationToken cancel)
    {
        string[] p = arg.Split('|', 2);
        if (Refused() || Chosen(p[0]) is not { } fw) return;
        if (!await Ask("Write this firmware to the Teensy?\n\n" + fw + "\n\nDo not unplug it or switch it off while writing.").ConfigureAwait(false)) return;
        await Task.Run(() =>
        {
            IntelHex hex = IntelHex.Load(fw.LocalPath);
            if (!TeensyLoader.BootloaderPresent() && p.Length > 1 && p[1].Length > 0)
            {
                _links?.LendPort(p[1]);
                _serial?.RebootTeensy(p[1]);
            }
            _writing = true;
            TeensyLoader.Program(hex, Step, cancel);
        }, CancellationToken.None).ConfigureAwait(false);
        Log("Firmware written: " + fw);
        _logger?.LogInformation("Configurator: firmware written over USB: {Firmware}", fw);
    }

    // over the network, to a module whose firmware has the update in it
    private async Task NetFlash(string arg, CancellationToken cancel)
    {
        if (Refused() || Chosen(arg) is not { } fw) return;
        string? running = await Task.Run(() => _net.Query()).ConfigureAwait(false);
        if (running is null)
        {
            Log("No module answered over the network: the first time the firmware goes on over USB");
            return;
        }
        IPAddress module = _net.Module;
        Log("On the module now: " + running + " (" + module + ")");
        if (!fw.Modified) Log("Note: this firmware has no network update - later ones will need USB again");
        // another board's firmware drives the pins differently (the steering motor on another pin): asked apart
        if (!NetFirmwareUpdater.SameBoard(running, fw.Name))
        {
            Log("This firmware seems to be for another board: " + fw.Name);
            if (!await Ask("This firmware seems to be for another board than the one on the module.\n\nOn the module now: " + running + "\nSelected: " + fw.Name
                + "\n\nA firmware for another board uses other pins: the steering motor may not work or may move unexpectedly. Write it anyway?").ConfigureAwait(false)) return;
        }
        if (!await Ask("Write this firmware to the module over the network?\n\n" + fw
            + "\n\nThe tractor must stand, autosteer off. While it installs (about 30 seconds at the end) do not switch the module off: then it can only be programmed over USB again.").ConfigureAwait(false)) return;
        if (Refused()) return;
        string? sent = null;
        await Task.Run(() =>
        {
            IntelHex hex = IntelHex.Load(fw.LocalPath);
            sent = NetFirmwareUpdater.EmbeddedName(hex);
            _writing = true;
            _net.Update(hex, Step, cancel);
        }, CancellationToken.None).ConfigureAwait(false);
        Log("Sent and checked; the module installs it and restarts: " + fw);
        _logger?.LogInformation("Configurator: firmware sent over the network: {Firmware}", fw);
        // back with the new one? (the same module asked: another module on the subnet must not answer for it)
        await Task.Delay(RestartWait).ConfigureAwait(false);
        string? after = await Task.Run(() =>
        {
            for (int i = 0; i < 30; i++)
                if (_net.Query(1000, module) is { } n) return n;
            return null;
        }).ConfigureAwait(false);
        if (after is null) Log("The module has not answered yet - if it stays silent, program it over USB");
        else if (sent is null) Log("The module is back: " + after);
        else if (NetFirmwareUpdater.RunsSentFirmware(after, sent)) Log("The module runs the new firmware: " + after);
        else Log("The module runs another firmware than the one sent - the update did not take: " + after);
        Step(1, "");
        _logger?.LogInformation("Configurator: module after the update: {After}, sent: {Sent}", after ?? "no answer", sent ?? "?");
    }

    // ---- receiver ----

    private sealed record Preset(string Name, ReceiverKind For, Func<List<byte[]>> Build);

    private const byte AllLayers = ReceiverConfig.LayerRam | ReceiverConfig.LayerBbr | ReceiverConfig.LayerFlash;

    private List<Preset> Presets()
    {
        var list = new List<Preset>
        {
            new("UM982: TDCP raw data on", ReceiverKind.Um982, () => Um982(ReceiverConfig.Um982TdcpOn)),
            new("UM982: TDCP raw data off", ReceiverKind.Um982, () => Um982(ReceiverConfig.Um982TdcpOff)),
            new("u-blox F9P: TDCP raw data on", ReceiverKind.UbloxF9P, () => ReceiverConfig.ValSetFrames(ReceiverConfig.F9pTdcpItems(true), AllLayers)),
            new("u-blox F9P: TDCP raw data off", ReceiverKind.UbloxF9P, () => ReceiverConfig.ValSetFrames(ReceiverConfig.F9pTdcpItems(false), AllLayers)),
        };
        // Config-O-Matic's own receiver files, once downloaded
        foreach (string file in FirmwareCatalog.ReceiverFiles())
        {
            bool unicore = file.StartsWith("ConfigUM982", StringComparison.OrdinalIgnoreCase);
            list.Add(new("Config-O-Matic: " + file, unicore ? ReceiverKind.Um982 : ReceiverKind.UbloxF9P, () => unicore
                ? Um982(ReceiverConfig.ParseUnicoreCommands(FirmwareCatalog.ReceiverFile(file)))
                : ReceiverConfig.ValSetFrames(KeepBaud(ReceiverConfig.ParseUcenterDump(FirmwareCatalog.ReceiverFile(file))), AllLayers)));
        }
        return list;
    }

    // the port to the module keeps its baud rate: the firmware reads it at a fixed one
    private List<byte[]> Um982(IEnumerable<string> commands)
    {
        var list = new List<byte[]>();
        foreach (string c in commands)
        {
            if (c.StartsWith("CONFIG COM1 ", StringComparison.OrdinalIgnoreCase) || c.Equals(ReceiverConfig.Um982Save, StringComparison.OrdinalIgnoreCase))
                Log("Skipped: " + c);
            else list.Add(ReceiverConfig.UnicoreCommand(c));
        }
        return list;
    }

    private List<KeyValuePair<uint, ulong>> KeepBaud(List<KeyValuePair<uint, ulong>> items)
    {
        const uint uart1Baud = 0x40520001;
        foreach (var kv in items.Where(kv => kv.Key == uart1Baud)) Log("Skipped: CFG-UART1-BAUDRATE " + kv.Value);
        return items.Where(kv => kv.Key != uart1Baud).ToList();
    }

    private void SetPort(int port) { _port = port; _kind = ReceiverKind.Unknown; }

    private void OnData(object? sender, UdpDataReceivedEventArgs e)
    {
        byte[] d = e.Data;
        if (e.PGN == PgnFirmwareUpdate && d.Length >= 8 && d.Length >= 5 + d[4])
        {
            _net.Answer(d.AsSpan(5, d[4]).ToArray(), e.RemoteEndPoint.Address);
            return;
        }
        if (e.PGN != PgnGnssReply || d.Length < 7 || d[4] < 1 || d.Length < 5 + d[4]) return;
        int port = d[5];
        byte[] body = d.AsSpan(6, d[4] - 1).ToArray();
        Log("< GPS" + port + ": " + Describe(body));
        lock (_answerLock)
        {
            if (_awaited is null || !_awaited(port, body)) return;
            _awaited = null;
            _answered.Set();
        }
    }

    private static string Describe(byte[] d)
    {
        if (ReceiverConfig.TryParseAck(d, out bool ack, out byte cls, out byte id)) return (ack ? "ACK " : "NAK ") + cls.ToString("X2", CultureInfo.InvariantCulture) + " " + id.ToString("X2", CultureInfo.InvariantCulture);
        if (ReceiverConfig.TryParseMonVer(d, out string ver)) return "MON-VER " + ver;
        if (d.Length > 0 && (d[0] == '$' || d[0] == '#')) return Encoding.ASCII.GetString(d).Trim();
        return BitConverter.ToString(d.Take(32).ToArray()).Replace('-', ' ') + (d.Length > 32 ? " ..." : "");
    }

    // sends one message and waits for the answer that matches
    private bool SendAndWait(byte[] msg, Func<int, byte[], bool> match, int timeoutMs = 1500)
    {
        lock (_answerLock) _awaited = match;
        _answered.Reset();
        // port 2233 carries the corrections too: a command waits for the end of a correction frame being sent
        bool sent = _port == 2 || _gate is null
            ? _udp.SendToModulePort(msg, _port == 2 ? PortGps2Commands : PortGps1Commands, null)
            : _gate.Command(() => _udp.SendToModulePort(msg, PortGps1Commands, null));
        if (!sent)
        {
            Log("No way to the receiver: no module network");
            return false;
        }
        bool got = false;
        for (int waited = 0; waited < timeoutMs && !(got = _answered.WaitOne(100)); waited += 100) _gate?.Poll();
        lock (_answerLock) _awaited = null;
        return got;
    }

    private void Detect()
    {
        ReceiverKind found = ReceiverKind.Unknown;
        bool Any(int port, byte[] d)
        {
            if (port != _port || ReceiverConfig.KindFromAnswer(d) is var k && k == ReceiverKind.Unknown) return false;
            found = k;
            return true;
        }
        if (!SendAndWait(ReceiverConfig.UnicoreCommand(ReceiverConfig.Um982Version), Any)) SendAndWait(ReceiverConfig.PollMonVer(), Any);
        _kind = found;
        if (found == ReceiverKind.Unknown) Log("No answer: is the modified firmware on the Teensy?");
    }

    private void SendPreset(string name)
    {
        if (Refused() || Presets().FirstOrDefault(p => p.Name == name) is not { } preset) return;
        if (_kind != ReceiverKind.Unknown && _kind != preset.For)
        {
            Log("This setting is for another receiver");
            return;
        }
        List<byte[]> msgs;
        try { msgs = preset.Build(); }
        catch (Exception ex) { Log("The setting could not be read: " + ex.Message); return; }
        int ok = 0;
        for (int i = 0; i < msgs.Count; i++)
        {
            if (SendOne(msgs[i])) ok++;
            Step((i + 1.0) / msgs.Count, "");
        }
        Log(preset.Name);
        Log("Taken: " + ok);
        if (ok < msgs.Count) Log("Not confirmed: " + (msgs.Count - ok));
        if (ok == msgs.Count && preset.For == ReceiverKind.Um982) Log("Press Save in the receiver to keep it after switching off");
    }

    // a UBX frame waits for its ACK/NAK, a Unicore line for its "$command,...,response"
    private bool SendOne(byte[] m)
    {
        bool good = false;
        if (m.Length >= 8 && m[0] == 0xB5 && m[1] == 0x62)
            return SendAndWait(m, (_, d) =>
            {
                if (!ReceiverConfig.TryParseAck(d, out bool a, out byte c, out byte i) || c != m[2] || i != m[3]) return false;
                good = a;
                return true;
            }) && good;
        string cmd = Encoding.ASCII.GetString(m).Trim();
        return SendAndWait(m, (_, d) =>
        {
            if (!ReceiverConfig.TryParseUnicoreAnswer(Encoding.ASCII.GetString(d).Trim(), out string c, out bool ok)
                || !c.Equals(cmd, StringComparison.OrdinalIgnoreCase)) return false;
            good = ok;
            return true;
        }) && good;
    }

    private void SaveReceiver()
    {
        if (Refused()) return;
        // u-blox: the presets write RAM + BBR + flash already; nothing more to save
        bool ok = _kind == ReceiverKind.UbloxF9P || SendOne(ReceiverConfig.UnicoreCommand(ReceiverConfig.Um982Save));
        Log(ok ? "Saved in the receiver" : "Saving not confirmed");
    }

    private void SendCommand(string text)
    {
        text = text.Trim();
        if (text.Length == 0 || Refused()) return;
        if (text.StartsWith("CONFIG COM1 ", StringComparison.OrdinalIgnoreCase))
        {
            Log("Not sent: the baud rate to the module must stay as it is");
            return;
        }
        // "B5 62 06" and "B56206" are the same
        byte[] msg = Regex.IsMatch(text, "^(?:[0-9A-Fa-f]{2}\\s*)+$") ? Convert.FromHexString(Regex.Replace(text, "\\s+", "")) : ReceiverConfig.UnicoreCommand(text);
        Log("> " + text + (SendOne(msg) ? "  OK" : "  no confirmation"));
    }
}
