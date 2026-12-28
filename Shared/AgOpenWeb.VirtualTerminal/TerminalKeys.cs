// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using SharpIsoTerm;

namespace AgOpenWeb.VirtualTerminal;

/// <summary>
/// The operator's soft keys and buttons on the terminals: a press always gets its end, whatever happens
/// while it is down. The library repeats a key that is down as held (ISO 11783-6) and ends the ones that
/// are down when the link breaks; this ends a key too that is no longer on the screen (an alarm came up),
/// before another implement is shown, and one let go just before the link was found broken, whose end
/// went the way of the link. It acknowledges an alarm that has no key of its own as well, which the
/// library has no call for.
/// </summary>
public sealed class TerminalKeys
{
    // The gateway's link is found broken after 1 s of silence: what was sent in that time may be lost.
    private const int LinkFoundBrokenMs = 1500;
    private const int AcknowledgeMs = 100; // a short press
    private const ushort NoObject = 0xFFFF;

    private readonly VirtualTerminalStack _stack;
    private readonly FrameSender _send;
    private readonly Action<Task<bool>> _observe;
    private readonly Func<long> _now;

    private readonly object _gate = new();
    private readonly HashSet<(int Terminal, bool Button, ushort Id)> _down = [];
    private readonly Dictionary<(int Terminal, bool Button, ushort Id), long> _ended = [];
    private readonly List<(int Terminal, bool Button, ushort Id)> _endAgain = [];
    private readonly string?[] _screens;
    private readonly IReadOnlyList<AlarmInfo>[] _alarms;

    /// <param name="send">To the bus the terminals are on.</param>
    /// <param name="observe">Takes every call made, to log one that fails.</param>
    /// <param name="now">Milliseconds, for the tests.</param>
    public TerminalKeys(VirtualTerminalStack stack, FrameSender send, Action<Task<bool>> observe, Func<long>? now = null)
    {
        _stack = stack;
        _send = send;
        _observe = observe;
        _now = now ?? (() => Environment.TickCount64);
        _screens = new string?[stack.Terminals.Count];
        _alarms = new IReadOnlyList<AlarmInfo>[stack.Terminals.Count];
        foreach (var vt in stack.Terminals)
        {
            int index = vt.Index;
            _alarms[index] = [];
            vt.Message += json => { if (json.StartsWith("{\"type\":\"screen\"", StringComparison.Ordinal)) OnScreen(index, json); };
            vt.AlarmsChanged += list => { lock (_gate) _alarms[index] = list; };
        }
    }

    private bool Has(int terminal) => terminal >= 0 && terminal < _screens.Length;

    private void Send((int Terminal, bool Button, ushort Id) key, KeyState state)
    {
        var vt = _stack.Terminals[key.Terminal];
        _observe(key.Button ? vt.ButtonAsync(key.Id, state) : vt.SoftKeyAsync(key.Id, state));
    }

    /// <summary>A key or button pressed. One that has just left the screen is not.</summary>
    public void Press(int terminal, bool button, ushort id)
    {
        if (!Has(terminal)) return;
        var key = (terminal, button, id);
        lock (_gate)
        {
            if (_down.Contains(key) || !Shown(_screens[terminal]).Contains((button, id))) return;
            _down.Add(key);
            _ended.Remove(key);
            _endAgain.Remove(key);
            Send(key, KeyState.Pressed);
        }
    }

    public void Release(int terminal, bool button, ushort id, bool aborted)
    {
        lock (_gate) End((terminal, button, id), aborted ? KeyState.Aborted : KeyState.Released);
    }

    /// <summary>Ends every key that is down as aborted, on one terminal or on all.</summary>
    public void AbortAll(int? terminal = null)
    {
        lock (_gate)
            foreach (var key in _down.Where(k => terminal is null || k.Terminal == terminal).ToList()) End(key, KeyState.Aborted);
    }

    private void End((int Terminal, bool Button, ushort Id) key, KeyState state)
    {
        if (!_down.Remove(key)) return;
        _ended[key] = _now();
        Send(key, state);
    }

    // What a terminal shows has changed: a key that was down and is gone from it is ended.
    private void OnScreen(int terminal, string json)
    {
        lock (_gate)
        {
            _screens[terminal] = json;
            if (_down.All(k => k.Terminal != terminal)) return;
            var shown = Shown(json);
            foreach (var key in _down.Where(k => k.Terminal == terminal && !shown.Contains((k.Button, k.Id))).ToList())
                End(key, KeyState.Aborted);
        }
    }

    /// <summary>The link to the bus is gone.</summary>
    public void OnLinkDown()
    {
        lock (_gate)
        {
            long now = _now();
            foreach (var (key, at) in _ended)
                if (now - at <= LinkFoundBrokenMs && !_endAgain.Contains(key)) _endAgain.Add(key);
            _ended.Clear();
        }
    }

    /// <summary>The link is back: the ends that may have been lost with it are sent once more.</summary>
    public void OnLinkUp()
    {
        lock (_gate)
        {
            foreach (var key in _endAgain)
                if (!_down.Contains(key)) Send(key, KeyState.Aborted);
            _endAgain.Clear();
        }
    }

    /// <summary>Acknowledges the alarm a terminal shows, as a terminal's ACK key does (ISO 11783-6): soft key
    /// activation of no object, key number 0, pressed and let go.</summary>
    public void Acknowledge(int terminal)
    {
        if (!Has(terminal)) return;
        AlarmInfo? alarm;
        lock (_gate)
        {
            if (_screens[terminal] is not { } json) return;
            using var screen = JsonDocument.Parse(json);
            var root = screen.RootElement;
            if (!root.TryGetProperty("ws", out var ws) || !root.TryGetProperty("mask", out var mask)) return;
            alarm = _alarms[terminal].FirstOrDefault(a => a.Mask == mask.GetInt32()
                && a.Name.ToString("X16", System.Globalization.CultureInfo.InvariantCulture) == ws.GetString());
        }
        if (alarm is null) return;
        int own = _stack.Terminals[terminal].Address;
        if (own < 0) return;
        void Key(KeyState state) => _send(0, 7u << 26 | 0xE6u << 16 | (uint)alarm.Address << 8 | (uint)own,
            [0, (byte)state, NoObject & 0xFF, NoObject >> 8, (byte)alarm.Mask, (byte)(alarm.Mask >> 8), 0, 0xFF], true);
        Key(KeyState.Pressed);
        _ = Task.Delay(AcknowledgeMs).ContinueWith(_ => Key(KeyState.Released), TaskScheduler.Default);
    }

    // The soft keys and the buttons that can be pressed on a screen.
    private static HashSet<(bool Button, ushort Id)> Shown(string? json)
    {
        var shown = new HashSet<(bool, ushort)>();
        if (json is null) return shown;
        using var screen = JsonDocument.Parse(json);
        var root = screen.RootElement;
        if (root.TryGetProperty("keys", out var mask) && mask.ValueKind == JsonValueKind.Object)
            foreach (var key in mask.GetProperty("keys").EnumerateArray())
                if (key.ValueKind == JsonValueKind.Object) shown.Add((false, (ushort)key.GetProperty("o").GetInt32()));
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
            foreach (var item in items.EnumerateArray())
                if (item.TryGetProperty("t", out var t) && t.GetString() == "hit" && item.GetProperty("kind").GetString() == "button"
                    && item.GetProperty("on").GetBoolean())
                    shown.Add((true, (ushort)item.GetProperty("o").GetInt32()));
        return shown;
    }
}
