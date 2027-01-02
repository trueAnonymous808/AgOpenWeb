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
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Configurator;
using AgOpenWeb.Services.Gps.Tdcp;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Serial;

/// <summary>An open serial port of the host. Both calls throw an IOException (or the like) once the port is gone.</summary>
public interface IHostSerialPort : IDisposable
{
    /// <summary>The bytes there are, waiting for the first at most a quarter of a second; 0 when none came.</summary>
    int Read(byte[] buffer);
    void Write(byte[] data);
}

/// <summary>
/// AgIO's serial ports: the GNSS receiver, the steer, machine and IMU modules, an output for the corrections, the radio
/// that brings them, and an implement's terminal (<see cref="ImplementTerminal"/>). What comes in goes the way of a datagram from the network; what goes to the modules goes to their
/// ports too. A port that is switched on stays wanted: unplugged, it is opened again when it is back.
/// </summary>
public sealed class SerialLinks : IDisposable
{
    public const string Gps = "gps", Steer = "steer", Machine = "machine", Imu = "imu", Corrections = "rtcm", Radio = "radio", Terminal = "terminal", Monitor = "monitor";
    /// <summary>The links kept in the settings, in the order they are shown.</summary>
    public static readonly IReadOnlyList<string> Uses = new[] { Gps, Steer, Machine, Imu, Corrections, Radio, Terminal };
    /// <summary>The speeds tried on "auto", the usual ones first.</summary>
    public static readonly IReadOnlyList<int> Bauds = new[] { 115200, 460800, 38400, 9600, 57600, 230400, 921600, 19200 };
    private const int CorrectionsPort = 2233, KeptLines = 500;
    // The sections as the control tick sends them (100 times a second with a field open) hold so long for an implement.
    private const int SectionsHold = 1000;

    private static readonly IPEndPoint Here = new(IPAddress.Loopback, 0);

    private readonly IUdpCommunicationService _udp;
    private readonly INtripClientService? _ntrip;
    private readonly ISettingsService _settings;
    private readonly HostSerialPorts? _host;
    private readonly ILogger? _logger;
    private readonly object _sync = new();
    private readonly Dictionary<string, Link> _links = new();
    private bool _started, _disposed;

    /// <summary>How long after a failed opening the next one is tried.</summary>
    internal TimeSpan Retry { get; set; } = TimeSpan.FromSeconds(3);
    /// <summary>How long a speed is listened to on "auto" before the next is tried.</summary>
    internal TimeSpan Listen { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The implement's terminal, on its port.</summary>
    public ImplementTerminal ImplementTerminal { get; } = new();
    /// <summary>For the implement: how many sections the implement has here, and the speed (m/s) as the GPS has it.</summary>
    public Func<(int Sections, double Speed, bool SpeedKnown)> Implement { get; set; } = () => (1, 0, false);
    private long _sections, _sectionsAt = long.MinValue;

    public SerialLinks(IUdpCommunicationService udp, ISettingsService settings, INtripClientService? ntrip = null, HostSerialPorts? host = null, ILogger<SerialLinks>? logger = null)
    {
        _udp = udp;
        _settings = settings;
        _ntrip = ntrip;
        _host = host;
        _logger = logger;
    }

    /// <summary>With the app: the ports left switched on are opened.</summary>
    public void Start()
    {
        if (_host?.Open is null || _started) return;
        _started = true;
        _udp.SentToModules += ToModules;
        if (_ntrip is not null) _ntrip.CorrectionsForwarded += ToReceiver;
        foreach (var s in _settings.Settings.SerialLinks.ToArray())
            if (s.On && Uses.Contains(s.Use) && s.Port.Length > 0) Run(s);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_started)
        {
            _udp.SentToModules -= ToModules;
            if (_ntrip is not null) _ntrip.CorrectionsForwarded -= ToReceiver;
        }
        Link[] all;
        lock (_sync) { all = _links.Values.ToArray(); _links.Clear(); }
        foreach (var l in all) l.Stop();
    }

    // ---- what the page shows and changes ----

    public sealed record Row(string Use, string Port, int Baud, bool On, bool Open, bool Hears, int FoundBaud, long BytesIn, long BytesOut, string Error, string Terminal, string FoundTerminal, string FoundPort);
    public sealed record TerminalChoice(string Id, string Name, bool Seen);
    private static readonly TerminalChoice[] Choices = TerminalKinds.All.Select(k => new TerminalChoice(k.Id, k.Name, k.Seen)).ToArray();
    public sealed record State(bool Supported, IReadOnlyList<string> Ports, IReadOnlyList<int> Bauds, IReadOnlyList<Row> Links, string Frequency, bool RadioIdle, IReadOnlyList<TerminalChoice> Terminals);

    public State Look()
    {
        IReadOnlyList<string> ports;
        try { ports = _host?.Open is null ? Array.Empty<string>() : _host.Names(); } catch (Exception) { ports = Array.Empty<string>(); }
        var rows = Uses.Select(use =>
        {
            var s = Setting(use);
            Link? l;
            lock (_sync) _links.TryGetValue(use, out l);
            bool mine = use == Terminal;   // the implement's: what was not chosen is looked for
            return new Row(use, mine && s.Port.Length == 0 ? AnyPort : s.Port, s.Baud, s.On, l?.IsOpen ?? false, l?.Hears ?? false, l?.FoundBaud ?? 0, l?.BytesIn ?? 0, l?.BytesOut ?? 0, l?.Error ?? "",
                mine && s.Terminal.Length == 0 ? TerminalKinds.Auto : s.Terminal, mine && s.Terminal == TerminalKinds.Auto ? ImplementTerminal.Name : "", mine && s.Port == AnyPort ? l?.Port ?? "" : "");
        }).ToList();
        return new State(_host?.Open is not null, ports, Bauds, rows, _settings.Settings.RadioFrequency, RadioIdle, Choices);
    }

    private SerialLinkSetting Setting(string use) =>
        _settings.Settings.SerialLinks.FirstOrDefault(s => s.Use == use) ?? new SerialLinkSetting { Use = use, Baud = use is Gps ? 0 : use is Corrections or Radio ? 9600 : 38400 };

    /// <summary>A link's port, speed (0: found by listening) and whether it is on. False: there is no such link, or the port is
    /// used by another one. An implement's terminal needs to be one that is known, or to be found out, and has its own speed.</summary>
    public bool Set(string use, string port, int baud, bool on, string terminal = "")
    {
        if (!Uses.Contains(use) || port.Length > 200) return false;
        baud = Math.Clamp(baud, 0, 4_000_000);
        if (baud == 0 && (use is Corrections or Radio)) baud = 9600;   // nothing to know the speed by
        var kinds = use == Terminal ? TerminalKinds.For(terminal) : [];
        if (use == Terminal) baud = kinds.Count == 1 ? kinds[0].Baud : 0;
        if (on && use == Terminal && kinds.Count == 0) return false;
        if (port == AnyPort && use != Terminal) return false;
        if (on && (port.Length == 0 || HasImplement(use, port) || _settings.Settings.SerialLinks.Any(s => s.On && s.Use != use && s.Port == port))) return false;
        if (on && use == Terminal && _settings.Settings.VtAdapter == port) return false;   // a CAN adapter's
        var set = new SerialLinkSetting { Use = use, Port = port, Baud = baud, On = on, Terminal = kinds.Count > 0 ? terminal : "", LastPort = Setting(use).LastPort, LastTerminal = Setting(use).LastTerminal };
        // a new list: the settings may be being written
        _settings.Settings.SerialLinks = _settings.Settings.SerialLinks.Where(s => s.Use != use).Append(set).ToList();
        _settings.Save();
        End(use);
        if (on && _started) Run(set);
        return true;
    }

    /// <summary>The radio's channel, sent to it as AgIO does (a Satel radio's command).</summary>
    public bool SetFrequency(string megahertz)
    {
        if (!double.TryParse(megahertz.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double f) || f < 100 || f > 1000) return false;
        string text = f.ToString("0.000##", CultureInfo.InvariantCulture);
        _settings.Settings.RadioFrequency = text;
        _settings.Save();
        lock (_sync) return _links.TryGetValue(Radio, out var l) && l.Send(Encoding.ASCII.GetBytes("SL&F=" + text + "\n"));
    }

    /// <summary>The rate the implement is to spread, in kg/ha. False: its terminal is not there, takes none, or not this one.</summary>
    public bool SetRate(double kgHa)
    {
        if (!ImplementTerminal.SetRate(kgHa)) return false;
        lock (_sync) if (_links.TryGetValue(Terminal, out var l)) l.Wake();
        return true;
    }

    /// <summary>What is in the implement's hopper now, in kg, as the operator says; null: not known.</summary>
    public bool Fill(double? kg)
    {
        if (kg is < 0 or > 100_000 or double.NaN) return false;
        ImplementTerminal.Fill(kg);
        return true;
    }

    /// <summary>The port is needed by somebody else (a firmware being written): closed, and opened again after a while.</summary>
    public void LendPort(string port)
    {
        Link[] on;
        lock (_sync)
        {
            _lent[port] = Environment.TickCount64 + 60_000;
            on = _links.Values.Where(l => l.Port == port).ToArray();
        }
        foreach (var l in on) l.Pause(TimeSpan.FromSeconds(60));
    }

    // ---- an implement's terminal that is looked for ----

    /// <summary>In the settings, in the place of the implement's port: it is looked for.</summary>
    public const string AnyPort = "auto";
    private readonly Dictionary<string, long> _lent = new();

    // Its port was not chosen, and it was found on this one.
    private bool HasImplement(string use, string port)
    {
        lock (_sync) return use != Terminal && _links.TryGetValue(Terminal, out var l) && l.Port == port && l.Found;
    }

    /// <summary>Where it may be: a cable that nobody else has or is set to have. Where it was the last time comes first.</summary>
    private string[] FreePorts()
    {
        IReadOnlyList<string> all;
        try { all = _host!.Names(); } catch (Exception) { return []; }
        var set = _settings.Settings;
        string last = Setting(Terminal).LastPort;
        lock (_sync)
            return all.Where(p => p != set.VtAdapter && _host.Cable?.Invoke(p) != false && !set.SerialLinks.Any(s => s.Use != Terminal && s.Port == p)
                && !_links.Values.Any(l => l.Use != Terminal && l.Port == p) && !(_lent.TryGetValue(p, out long until) && Environment.TickCount64 < until)).OrderBy(p => p != last).ToArray();
    }

    private void Remember(string port, string terminal)
    {
        var now = Setting(Terminal);
        if (now.LastPort == port && now.LastTerminal == terminal) return;
        var with = new SerialLinkSetting { Use = Terminal, Port = now.Port, Baud = now.Baud, On = now.On, Terminal = now.Terminal, LastPort = port, LastTerminal = terminal };
        _settings.Settings.SerialLinks = _settings.Settings.SerialLinks.Select(s => s.Use == Terminal ? with : s).ToList();
        _settings.Save();
    }

    /// <summary>The program ends: an implement is told that all sections are off, and its port is closed.</summary>
    public void EndTerminal() => End(Terminal);

    private void Run(SerialLinkSetting s)
    {
        var kinds = s.Use == Terminal ? TerminalKinds.For(s.Terminal) : [];
        if (s.Use == Terminal && kinds.Count == 0) return;   // (one that only a newer version knows)
        var link = new Link(this, s.Use, s.Port, s.Baud, kinds, Math.Max(0, kinds.ToList().FindIndex(k => k.Id == s.LastTerminal)));
        lock (_sync)
        {
            if (_disposed) return;
            _links[s.Use] = link;
        }
        if (kinds.Count > 0) ImplementTerminal.Wanted(kinds[link.Kind], kinds.Count > 1);
        link.Start();
    }

    private void End(string use)
    {
        Link? old;
        lock (_sync) _links.Remove(use, out old);
        old?.Stop();
        if (use == Terminal) ImplementTerminal.Wanted(null);
    }

    // ---- the serial monitor ----

    private readonly object _monitorSync = new();
    private readonly List<string> _lines = new();
    private readonly StringBuilder _line = new();
    private int _firstLine;
    private string _watched = "";
    private long _lastWatch;

    public sealed record MonitorState(string Error, IReadOnlyList<string> Log, int Next);

    /// <summary>What comes in on a port, as text, from line number <paramref name="from"/> on. A port none of the links has open is
    /// opened for it, and closed when nobody has looked for a few seconds.</summary>
    public MonitorState Watch(int from, string port, int baud)
    {
        if (_host?.Open is null) return new MonitorState("", Array.Empty<string>(), 0);
        string wanted = port + "|" + baud.ToString(CultureInfo.InvariantCulture);
        bool other;
        lock (_monitorSync)
        {
            _lastWatch = Environment.TickCount64;
            other = _watched != wanted;
            _watched = wanted;
            if (other) _line.Clear();
        }
        Link? using_, mine;
        lock (_sync)
        {
            _links.TryGetValue(Monitor, out mine);
            using_ = _links.Values.FirstOrDefault(l => l.Use != Monitor && l.Port == port);
        }
        if (mine is not null && (other || using_ is not null)) { End(Monitor); mine = null; }
        if (using_ is null && mine is null && port.Length > 0) Run(new SerialLinkSetting { Use = Monitor, Port = port, Baud = baud > 0 ? baud : 115200 });
        lock (_monitorSync)
        {
            int skip = Math.Clamp(from - _firstLine, 0, _lines.Count);
            return new MonitorState((using_ ?? mine)?.Error ?? "", _lines.Skip(skip).ToList(), _firstLine + _lines.Count);
        }
    }

    private bool Watching(string port)
    {
        lock (_monitorSync) return Environment.TickCount64 - _lastWatch < 5000 && _watched.StartsWith(port + "|", StringComparison.Ordinal);
    }

    private void Show(byte[] data, int count)
    {
        lock (_monitorSync)
        {
            // Frames (PGN or RTCM) as hexadecimal numbers, lines as they are
            for (int i = 0; i < count; i++)
            {
                byte b = data[i];
                if (b == '\n' || _line.Length >= 160) EndLine();
                if (b is (byte)'\r' or (byte)'\n') continue;
                if (b == 0x80 && i + 1 < count && data[i + 1] == 0x81 && _line.Length > 0) EndLine();
                if (b is >= 0x20 and < 0x7F) _line.Append((char)b);
                else _line.Append('<').Append(b.ToString("X2", CultureInfo.InvariantCulture)).Append('>');
            }
        }
    }

    private void EndLine()
    {
        if (_line.Length == 0) return;
        _lines.Add(_line.ToString());
        _line.Clear();
        if (_lines.Count <= KeptLines) return;
        _firstLine += _lines.Count - KeptLines;
        _lines.RemoveRange(0, _lines.Count - KeptLines);
    }

    // ---- what goes out ----

    // To the modules on a cable, as AgIO shares it out: the IMU gets only the hello, nobody the network's own (201, 202).
    internal static bool Goes(string use, byte pgn) => pgn is not (201 or 202) && use switch
    {
        Steer => pgn != 229,
        Machine => pgn is not (251 or 252),
        Imu => pgn == 200,
        _ => false,
    };

    private void ToModules(byte[] data)
    {
        if (data.Length < 6 || data[0] != 0x80 || data[1] != 0x81) return;
        if (data[3] == 229 && data.Length > 13) TakeSections(BitConverter.ToInt64(data, 5));
        lock (_sync)
            foreach (var l in _links.Values)
                if (Goes(l.Use, data[3])) l.SendLatest(data);
    }

    private void TakeSections(long sections)
    {
        Interlocked.Exchange(ref _sectionsAt, Environment.TickCount64);
        if (Interlocked.Exchange(ref _sections, sections) == sections) return;
        lock (_sync) if (_links.TryGetValue(Terminal, out var l)) l.Wake();
    }

    // No field open, or the control tick stands still: all off.
    private ImplementTerminal.Wish ForTerminal()
    {
        var (count, speed, known) = Implement();
        long at = Interlocked.Read(ref _sectionsAt);
        bool fresh = at != long.MinValue && Environment.TickCount64 - at < SectionsHold;
        return new ImplementTerminal.Wish(fresh ? (ulong)Interlocked.Read(ref _sections) : 0, count, speed, known);
    }

    // The corrections go to their own output, else to the receiver's port
    private void ToReceiver(byte[] data)
    {
        Link? to;
        lock (_sync)
            if (!_links.TryGetValue(Corrections, out to)) _links.TryGetValue(Gps, out to);
        to?.Send(data);
    }

    /// <summary>The internet's corrections come: the radio's are not used, one base at a time.</summary>
    private bool RadioIdle => _ntrip?.IsConnected ?? false;

    // ---- what comes in ----

    private void Heard(Link link, byte[] data, int count)
    {
        switch (link.Use)
        {
            case Gps:
                foreach (byte[] part in link.Receiver.Take(data, count)) { link.Understood(); _udp.TakeFromSerial(part, Here); }
                break;
            case Steer or Machine or Imu:
                foreach (byte[] pgn in link.Modules.Take(data, count)) { link.Understood(); _udp.TakeFromSerial(pgn, Here); }
                break;
            case Terminal:
                if (ImplementTerminal.Take(data, count)) link.Understood();
                break;
            case Radio:
                link.Understood();
                if (RadioIdle) break;
                byte[] chunk = data.AsSpan(0, count).ToArray();
                ToReceiver(chunk);
                if (_udp.GetGpsSourceAddress() is { } module && !IPAddress.IsLoopback(module)) _udp.SendToModulePort(chunk, CorrectionsPort, module);
                break;
        }
        if (Watching(link.Port)) Show(data, count);
    }

    /// <summary>One port and its two threads' work: reading (which also opens it), and writing, so that a slow port never holds
    /// up the steering.</summary>
    private sealed class Link
    {
        public readonly string Use;
        public string Port => _portName;
        private volatile string _portName;
        private readonly bool _anyPort;      // it is looked for
        private int _asked;                  // in how many languages on this one, without an answer
        public readonly ReceiverStream Receiver = new();
        public readonly PgnStream Modules = new();
        private readonly SerialLinks _all;
        private readonly int _baud;
        private readonly IReadOnlyList<TerminalKind> _kinds;   // the implement's: what it may be
        private int _kind;                                     // ... and is taken for now
        private volatile bool _kindFound;
        private readonly CancellationTokenSource _stop = new();
        private readonly Channel<byte[]> _out = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });
        private readonly Dictionary<byte, byte[]> _latest = new();
        private readonly SemaphoreSlim _toSend = new(0, 1);
        private readonly object _writing = new();   // the implement's: nothing after its last word
        private Thread? _thread;
        private volatile IHostSerialPort? _port;
        private long _pausedUntil, _understoodAt, _in, _outBytes;
        private int _found;

        public Link(SerialLinks all, string use, string port, int baud, IReadOnlyList<TerminalKind> kinds, int kind) { _all = all; _kinds = kinds; _kind = kind; Use = use; _anyPort = use == Terminal && port == AnyPort; _portName = _anyPort ? "" : port; _baud = baud; _understoodAt = long.MinValue; }

        public bool IsOpen => _port is not null;
        /// <summary>Something came lately that could be read.</summary>
        public bool Hears => Interlocked.Read(ref _understoodAt) is var t && t != long.MinValue && Environment.TickCount64 - t < 3000;
        public int Kind => _kind;
        public bool Found => _kindFound;
        public int FoundBaud => _kindFound ? _kinds[_kind].Baud : _found;
        public long BytesIn => Interlocked.Read(ref _in);
        public long BytesOut => Interlocked.Read(ref _outBytes);
        public volatile string Error = "";

        public void Understood() => Interlocked.Exchange(ref _understoodAt, Environment.TickCount64);

        public void Start()
        {
            _thread = new Thread(ReadLoop) { IsBackground = true, Name = "Serial " + Use };
            _thread.Start();
            _ = Task.Run(Use == Terminal ? TalkLoop : WriteLoop);
        }

        public void Stop()
        {
            _stop.Cancel();
            // The port is free again when this returns: the next one may open it. The implement shuts first, which takes a busy computer longer.
            _thread?.Join(Use == Terminal ? 5000 : 1500);
        }

        public void Pause(TimeSpan time)
        {
            Interlocked.Exchange(ref _pausedUntil, Environment.TickCount64 + (long)time.TotalMilliseconds);
            for (int i = 0; i < 60 && IsOpen; i++) Thread.Sleep(25);
        }

        private bool Paused => Environment.TickCount64 < Interlocked.Read(ref _pausedUntil);

        public bool Send(byte[] data) => IsOpen && _out.Writer.TryWrite(data) && Wake();

        // Of each message only the newest: a slow port gets fewer of them, never old ones. A copy: the sender uses its buffer again.
        public void SendLatest(byte[] data)
        {
            if (!IsOpen) return;
            lock (_latest) _latest[data[3]] = (byte[])data.Clone();
            Wake();
        }

        public bool Wake()
        {
            try { if (_toSend.CurrentCount == 0) _toSend.Release(); } catch (SemaphoreFullException) { }
            return true;
        }

        private void ReadLoop()
        {
            var buffer = new byte[4096];
            int turn = 0;
            bool told = false;
            while (!_stop.IsCancellationRequested)
            {
                if (Paused) { _stop.Token.WaitHandle.WaitOne(200); continue; }
                if (_anyPort && !ToPort()) { _stop.Token.WaitHandle.WaitOne(_all.Retry); continue; }
                int baud = _kinds.Count > 0 ? _kinds[_kind].Baud : _baud > 0 ? _baud : _found > 0 ? _found : Bauds[turn++ % Bauds.Count];
                try
                {
                    using var port = _all._host!.Open!(Port, baud);
                    _port = port;
                    Error = "";
                    if (told || _baud > 0 || _found > 0) _all._logger?.LogInformation("Serial {Use}: {Port} open at {Baud}", Use, Port, baud);
                    told = false;
                    long opened = Environment.TickCount64;
                    Interlocked.Exchange(ref _understoodAt, long.MinValue);
                    if (Use == Terminal) _all.ImplementTerminal.Opened();
                    while (!_stop.IsCancellationRequested && !Paused)
                    {
                        int n = port.Read(buffer);
                        if (n > 0) { Interlocked.Add(ref _in, n); _all.Heard(this, buffer, n); }
                        if (Use == Monitor && !_all.Watching(Port)) { _all.EndMonitor(this); _stop.Cancel(); return; }
                        // (an adapter that hangs is there again once it is opened anew)
                        if (Use == Terminal && Environment.TickCount64 - Math.Max(opened, Interlocked.Read(ref _understoodAt)) > Anew) { _kindFound = false; _asked = 0; break; }
                        if ((_kinds.Count > 1 || _anyPort) && !_kindFound)
                        {
                            if (Hears)
                            {
                                _kindFound = true;
                                _all._logger?.LogInformation("Serial {Use}: {Port} speaks {Name}", Use, Port, _kinds[_kind].Name);
                                _all.Remember(Port, _kinds[_kind].Id);
                            }
                            else if (Environment.TickCount64 - opened > _all.Listen.TotalMilliseconds)
                            {
                                _asked++;
                                _kind = (_kind + 1) % _kinds.Count;
                                _all.ImplementTerminal.Wanted(_kinds[_kind], true);
                                break;
                            }
                        }
                        if (_baud > 0 || _kinds.Count > 0) continue;
                        if (Hears) _found = baud;
                        else if (_found == 0 && Environment.TickCount64 - opened > _all.Listen.TotalMilliseconds) break;   // the next speed
                        else if (_found > 0 && Environment.TickCount64 - Math.Max(opened, Interlocked.Read(ref _understoodAt)) > 10_000) { _found = 0; break; }   // set to another speed since
                    }
                    if (Use == Terminal) ShutImplement(port, buffer);
                }
                catch (Exception ex)   // unplugged, in use, not there: whatever a driver throws, the port stays wanted
                {
                    if (_stop.IsCancellationRequested) return;
                    Error = ex.Message;
                    if (!told) _all._logger?.LogWarning("Serial {Use}: {Port}: {Message}", Use, Port, ex.Message);
                    told = true;
                    turn = Math.Max(0, turn - 1);
                    _port = null;
                    _asked = _kindFound ? 0 : _kinds.Count;   // (one that was found may be back at once)
                    _kindFound = false;
                    if (Use == Terminal) _all.ImplementTerminal.Closed();   // known now, not after the wait
                    _stop.Token.WaitHandle.WaitOne(_all.Retry);
                }
                finally
                {
                    _port = null;
                    if (Use == Terminal) _all.ImplementTerminal.Closed();
                }
            }
        }

        private const int Anew = 10_000;

        // The same port as long as it has not been asked in every language, then the next one. False: there is none.
        private bool ToPort()
        {
            string[] free = _all.FreePorts();
            int at = Array.IndexOf(free, Port);
            if (at >= 0 && _asked < _kinds.Count) return true;
            _asked = 0;
            _portName = free.Length == 0 ? "" : free[(at + 1) % free.Length];
            return free.Length > 0;
        }

        // The implement's: what is due, worked out as it is written, so that no old order waits anywhere.
        private async Task TalkLoop()
        {
            try
            {
                while (true)
                {
                    await _toSend.WaitAsync(50, _stop.Token).ConfigureAwait(false);
                    lock (_writing)
                        if (IsOpen)
                            foreach (byte[] d in _all.ImplementTerminal.Due(_all.ForTerminal())) Write(d);
                }
            }
            catch (OperationCanceledException) { }
        }

        // Before the port is closed: all sections off, once more if it does not say so (also that the last word is out).
        private void ShutImplement(IHostSerialPort port, byte[] buffer)
        {
            for (int i = 0; i < 2 && (i == 0 || !_all.ImplementTerminal.AllShut); i++)
            {
                IReadOnlyList<byte[]> last;
                lock (_writing) last = _all.ImplementTerminal.Farewell();
                foreach (byte[] d in last)
                {
                    port.Write(d);
                    long until = Environment.TickCount64 + 250;
                    while (Environment.TickCount64 < until && !(_all.ImplementTerminal.AllShut && Environment.TickCount64 > until - 200))
                        if (port.Read(buffer) is > 0 and var n) _all.ImplementTerminal.Take(buffer, n);
                }
            }
        }

        private async Task WriteLoop()
        {
            try
            {
                while (true)
                {
                    await _toSend.WaitAsync(_stop.Token).ConfigureAwait(false);
                    byte[][] latest;
                    lock (_latest) { latest = _latest.Values.ToArray(); _latest.Clear(); }
                    foreach (byte[] d in latest) Write(d);
                    while (_out.Reader.TryRead(out byte[]? d)) Write(d);
                    if (latest.Length > 0) await Task.Delay(40, _stop.Token).ConfigureAwait(false);   // the control loop is faster than a cable needs
                }
            }
            catch (OperationCanceledException) { }
        }

        private void Write(byte[] data)
        {
            if (_port is not { } port) return;
            try { port.Write(data); Interlocked.Add(ref _outBytes, data.Length); }
            catch (Exception ex) { Error = ex.Message; }   // the reading side sees a port that is gone
        }
    }

    private void EndMonitor(Link link)
    {
        lock (_sync) if (_links.TryGetValue(Monitor, out var l) && ReferenceEquals(l, link)) _links.Remove(Monitor);
    }

    /// <summary>A receiver's bytes as datagrams would bring them: a binary frame or a sentence each.</summary>
    internal sealed class ReceiverStream
    {
        private readonly Rtcm3Frames _frames = new();
        private readonly NmeaLineFilter _lines = new();
        private readonly List<byte> _text = new();

        public List<byte[]> Take(byte[] data, int count)
        {
            var found = new List<byte[]>();
            _text.Clear();
            _frames.Feed(data, count, found, _text);
            if (_text.Count > 0)
                foreach (string line in _lines.Take(_text).Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    found.Add(Encoding.ASCII.GetBytes(line + "\r\n"));
            return found;
        }
    }

    /// <summary>The whole messages with a good checksum in a module's bytes: 0x80 0x81, source, number, length, data, checksum.</summary>
    internal sealed class PgnStream
    {
        private readonly List<byte> _wait = new();

        public List<byte[]> Take(byte[] data, int count)
        {
            for (int i = 0; i < count; i++) _wait.Add(data[i]);
            var found = new List<byte[]>();
            int at = 0;
            while (_wait.Count - at >= 6)
            {
                if (_wait[at] != 0x80 || _wait[at + 1] != 0x81) { at++; continue; }
                int total = _wait[at + 4] + 6;
                if (total > 64) { at++; continue; }   // no module sends one so long: a 0x80 0x81 in noise
                if (_wait.Count - at < total) break;
                int sum = 0;
                for (int i = 2; i < total - 1; i++) sum += _wait[at + i];
                // The hello replies of the AiO firmware carry a fixed 71 in the checksum's place
                if (_wait[at + total - 1] != (byte)sum && _wait[at + total - 1] != 71) { at++; continue; }
                found.Add(_wait.GetRange(at, total).ToArray());
                at += total;
            }
            _wait.RemoveRange(0, at);
            return found;
        }
    }
}
