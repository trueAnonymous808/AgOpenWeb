// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

// Remote actuation authority (Phase 2 safety layer). A single client may hold
// "control" at a time; only the fresh holder's commands are honored by the hub
// (everyone else is an observer). Presence must be refreshed (heartbeat) within the
// deadman window or the hold is revoked. A socket drop or a stale hold fires
// Revoked → the host runs its failsafe (Phase 3: disengage what the remote
// actuated). All state behind a lock; touched from the hub (per-connection) and
// the broadcaster sweep.
//
// Beside the holder there may be screens with full access: a phone the operator let in. They
// may send every command too, while a holder is there: the deadman and the failsafe stay
// with the holder's screen, so a phone put in a pocket stops nothing.

namespace AgOpenWeb.RemoteServer;

public sealed class ControlAuthority
{
    // No presence for this long (ms) while holding → deadman revoke. The client
    // heartbeats at ~2 Hz, so 1.5 s tolerates a missed beat without nuisance loss.
    private const long DeadmanMs = 1500;

    // The seat kept for a screen that lost control by accident, at most this long (ms): the host frees it sooner,
    // when the work it left on has ended (ControlLossGrace: a 10 s grace, a U-turn landing). A bound for a host
    // that never does.
    private const long KeptSeatMaxMs = 90_000;

    private readonly object _lock = new();
    private Guid? _holder;
    private string _holderName = "";
    private long _lastPresenceTicks;
    // Each connection's screen (a browser tab, kept over a reload: control.screen), once it has said it.
    private readonly Dictionary<Guid, string> _screens = new();
    private string? _keptFor;
    private string _keptName = "";
    private bool _keptStandIn;
    private long _keptAt;

    /// <summary>A screen that is in, or asks to be let in, with its name for the others.</summary>
    private readonly Dictionary<Guid, (string Name, long Seen)> _full = new();
    private readonly Dictionary<Guid, string> _asking = new();
    /// <summary>The key each page made for itself (kept by its browser), and those that need no asking:
    /// let in once, or in control before. Until the app is started again.</summary>
    private readonly Dictionary<Guid, string> _keys = new();
    private readonly HashSet<string> _known = new();
    /// <summary>Those of them that had the seat themselves, not as a stand-in.</summary>
    private readonly HashSet<string> _operators = new();
    /// <summary>The last operator whose screen went, and whether a screen with full access sits in its place.</summary>
    private string _ownerKey = "";
    private bool _standIn;
    /// <summary>The screen that last moved something by hand (Free Drive, a wizard's test, a terminal's key).</summary>
    private Guid? _handsOn;
    private const int MaxAsking = 4;

    /// <summary>Who has full access or asks for it changed (the holder did not).</summary>
    public event Action<ControlStateDto>? AccessChanged;

    /// <summary>A screen with full access that was moving something by hand is gone: what it moved
    /// must stop. The holder's own loss is <see cref="Revoked"/>.</summary>
    public event Action<string>? HandsOff;

    /// <summary>Authority state changed (acquired / released / revoked). Carries the
    /// new state so the host can broadcast it and drive the native banner.</summary>
    public event Action<ControlStateDto>? Changed;

    /// <summary>Authority lost involuntarily (disconnect / deadman). The host runs
    /// its failsafe. Not raised on a voluntary Release.</summary>
    public event Action<string>? Revoked;

    /// <summary>The seat kept for a screen was freed (<see cref="FreeKeptSeat"/>, or it lapsed): any screen may take
    /// it now. Carries the state, to tell the screens; not a change of holder.</summary>
    public event Action<ControlStateDto>? SeatFreed;

    /// <summary>The screen the empty seat is kept for, or null.</summary>
    public string? KeptFor
    {
        get { lock (_lock) return _keptFor; }
    }

    /// <summary>The deadman revoked this connection's hold: no presence for this many ms.
    /// Raised before <see cref="Revoked"/>, for the log (the hub adds the link's state).</summary>
    public event Action<Guid, long>? DeadmanTripped;

    /// <summary>True when <paramref name="conn"/> holds control, fresh or not.</summary>
    public bool IsHolder(Guid conn)
    {
        lock (_lock) return _holder == conn;
    }

    public ControlStateDto Snapshot()
    {
        lock (_lock)
            return State();
    }

    private ControlStateDto State() => new(_holder.HasValue, _holder?.ToString() ?? "", _holderName,
        _full.Select(f => new ScreenDto(f.Key.ToString(), f.Value.Name)).ToArray(),
        _asking.Select(a => new ScreenDto(a.Key.ToString(), a.Value)).ToArray());

    /// <summary>True only when <paramref name="conn"/> may operate (it holds control, or has full access
    /// while another screen holds it) AND its presence is fresh — the gate the hub applies to every
    /// restricted command.</summary>
    public bool HoldsFresh(Guid conn)
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
            return _holder == conn ? now - _lastPresenceTicks <= DeadmanMs
                : _holder.HasValue && _full.TryGetValue(conn, out var f) && now - f.Seen <= DeadmanMs;
        }
    }

    /// <summary>The page says who it is (its browser's key), on every new link. The operator whose screen was
    /// away gets its place back from a phone that stood in for it, or from a page nobody can see
    /// (<paramref name="holderHidden"/>: its presence would keep the machine going with no one there);
    /// one let in before is let in again.</summary>
    public void Introduce(Guid conn, string key, string name, bool holderHidden = false)
    {
        if (key.Length < 16) return;
        ControlStateDto? moved = null, access = null;
        lock (_lock)
        {
            _keys[conn] = key;
            if (_holder == conn) { if (!_standIn) Own(key); return; }
            if (!_holder.HasValue || !_known.Contains(key)) return;
            if ((_standIn && key == _ownerKey) || (holderHidden && _operators.Contains(key)))
            {
                if (_standIn) _full[_holder.Value] = (_holderName, _lastPresenceTicks);
                Seat(conn, Clean(name));
                moved = State();
            }
            else if (LetIn(conn, Clean(name))) access = State();
        }
        if (moved != null) Changed?.Invoke(moved);
        if (access != null) AccessChanged?.Invoke(access);
    }

    /// <summary>A screen asks for full access. In at once when it was let in before; otherwise a screen
    /// that may operate is asked (<see cref="Allow"/>, <see cref="Refuse"/>).</summary>
    public void Ask(Guid conn, string name)
    {
        ControlStateDto snap;
        lock (_lock)
        {
            if (!_holder.HasValue || _holder == conn || _full.ContainsKey(conn)) return;
            if (_keys.TryGetValue(conn, out var key) && _known.Contains(key)) LetIn(conn, Clean(name));
            else if (_asking.ContainsKey(conn) || _asking.Count >= MaxAsking) return;
            else _asking[conn] = Clean(name);
            snap = State();
        }
        AccessChanged?.Invoke(snap);
    }

    /// <summary>A screen that may operate lets in one that asked. False when none did.</summary>
    public bool Allow(Guid by, Guid conn)
    {
        if (!HoldsFresh(by)) return false;
        ControlStateDto snap;
        lock (_lock)
        {
            if (!_asking.TryGetValue(conn, out var name) || !LetIn(conn, name)) return false;
            if (_keys.TryGetValue(conn, out var key)) _known.Add(key);
            snap = State();
        }
        AccessChanged?.Invoke(snap);
        return true;
    }

    /// <summary>A screen that may operate turns down one that asked, or takes full access back. It must ask again.</summary>
    public bool Refuse(Guid by, Guid conn)
    {
        if (!HoldsFresh(by)) return false;
        lock (_lock) { if (_keys.TryGetValue(conn, out var key)) _known.Remove(key); }
        return StepBack(conn, "full access was taken back");
    }

    /// <summary>The screen only watches from here on: it gives up full access, or its request.</summary>
    public bool StepBack(Guid conn, string why)
    {
        ControlStateDto snap;
        bool hands;
        lock (_lock)
        {
            if (!(_full.Remove(conn) | _asking.Remove(conn))) return false;
            hands = LiftHands(conn);
            snap = State();
        }
        if (hands) HandsOff?.Invoke(why);
        AccessChanged?.Invoke(snap);
        return true;
    }

    /// <summary>This screen moves something by hand from here on.</summary>
    public void HandsOn(Guid conn) { lock (_lock) _handsOn = conn; }

    // (the callers hold the lock)
    private bool LetIn(Guid conn, string name)
    {
        if (!_holder.HasValue) return false;
        _asking.Remove(conn);
        _full[conn] = (name, Environment.TickCount64);
        return true;
    }

    /// <summary>Whether this screen may take the seat kept for one that went: that screen itself (<paramref name="again"/>),
    /// the operator's browser in another tab, or a phone with full access, which stands in for it.</summary>
    private bool MayPickUp(Guid conn, out bool again)
    {
        again = _screens.TryGetValue(conn, out var screen) && screen == _keptFor;
        return again || _full.ContainsKey(conn)
            || (_ownerKey.Length > 0 && _keys.TryGetValue(conn, out var key) && key == _ownerKey);
    }

    private void Seat(Guid conn, string name, bool standIn = false)
    {
        bool had = _full.Remove(conn);
        _asking.Remove(conn);
        _standIn = standIn || had && _ownerKey.Length > 0 && !(_keys.TryGetValue(conn, out var k) && k == _ownerKey);
        _holder = conn;
        _holderName = name;
        _lastPresenceTicks = Environment.TickCount64;
        if (!_standIn && _keys.TryGetValue(conn, out var key)) Own(key);
    }

    private void Own(string key) { _known.Add(key); _operators.Add(key); _ownerKey = key; }

    private bool LiftHands(Guid conn)
    {
        if (_handsOn != conn) return false;
        _handsOn = null;
        return true;
    }

    private static string Clean(string name)
    {
        var s = new string((name ?? "").Where(c => !char.IsControl(c)).Take(40).ToArray()).Trim();
        return s.Length == 0 ? "Remote" : s;
    }

    /// <summary>Take control. Granted if free or already held by this connection;
    /// denied if another connection holds it (first-come, single authority), or the empty seat is kept for
    /// another screen (#1221: the work its screen left on goes on, and only that screen picks it up, or one
    /// that may operate beside it: <see cref="MayPickUp"/>).</summary>
    public bool Acquire(Guid conn, string name)
    {
        ControlStateDto? snap = null;
        lock (_lock)
        {
            if (_holder.HasValue && _holder != conn) return false;
            bool again = false;
            if (_holder == null && _keptFor != null)
            {
                if (!MayPickUp(conn, out again)) return false;
                _keptFor = null;
            }
            if (_holder == conn) { _holderName = Clean(name); _lastPresenceTicks = Environment.TickCount64; }
            else Seat(conn, Clean(name), standIn: again && _keptStandIn);
            snap = State();
        }
        Changed?.Invoke(snap);
        return true;
    }

    /// <summary>Control passes from one connection to another at once, with no moment without a
    /// holder (so no failsafe). False when <paramref name="from"/> no longer holds it.</summary>
    public bool Transfer(Guid from, Guid to, string name)
    {
        ControlStateDto snap;
        lock (_lock)
        {
            if (_holder != from) return false;
            Seat(to, Clean(name));
            _standIn = false; // taken by a tap, not while the other was away
            if (_keys.TryGetValue(to, out var key)) Own(key);
            snap = State();
        }
        Changed?.Invoke(snap);
        return true;
    }

    /// <summary>The screen this connection belongs to (a browser tab; the same over its reloads and new links). The
    /// seat kept for that screen goes to it: returns true when it took control so.</summary>
    public bool SetScreen(Guid conn, string screen)
    {
        if (string.IsNullOrEmpty(screen)) return false;
        lock (_lock)
        {
            _screens[conn] = screen;
            if (_holder.HasValue || _keptFor != screen) return false;
        }
        return Acquire(conn, _keptName);
    }

    /// <summary>The work the lost screen left on has ended: free its seat for any screen.</summary>
    public void FreeKeptSeat()
    {
        lock (_lock)
        {
            if (_keptFor == null) return;
            _keptFor = null;
        }
        SeatFreed?.Invoke(Snapshot());
    }

    /// <summary>Heartbeat — keeps a hold alive (deadman reset), or full access usable. No-op for observers.</summary>
    public void Refresh(Guid conn)
    {
        lock (_lock)
        {
            if (_holder == conn) _lastPresenceTicks = Environment.TickCount64;
            else if (_full.TryGetValue(conn, out var f)) _full[conn] = (f.Name, Environment.TickCount64);
        }
    }

    /// <summary>Voluntary release. No failsafe (the holder chose to let go).</summary>
    public void Release(Guid conn)
    {
        if (ClearIfHolder(conn)) Changed?.Invoke(Snapshot());
    }

    /// <summary>Socket dropped. If it held control, fire the failsafe.</summary>
    public void Drop(Guid conn)
    {
        bool held = ClearIfHolder(conn, keep: true);
        lock (_lock) _screens.Remove(conn);
        if (held)
        {
            Revoked?.Invoke("client disconnected");
            Changed?.Invoke(Snapshot());
        }
        else StepBack(conn, "the screen that moved it is gone");
        lock (_lock) _keys.Remove(conn);
    }

    /// <summary>Called periodically by the broadcaster. Revokes a stale holder
    /// (deadman) and fires the failsafe. Returns true if it revoked one.</summary>
    public bool SweepStale()
    {
        bool revoked, lapsed;
        Guid holder = default;
        long silent = 0;
        bool hands;
        lock (_lock)
        {
            long now = Environment.TickCount64;
            hands = _handsOn is { } h && _full.TryGetValue(h, out var f) && now - f.Seen > DeadmanMs && LiftHands(h);
            silent = now - _lastPresenceTicks;
            revoked = _holder.HasValue && silent > DeadmanMs;
            if (revoked) { holder = _holder!.Value; Keep(holder, now); _holder = null; _holderName = ""; }
            lapsed = !revoked && _keptFor != null && now - _keptAt > KeptSeatMaxMs;
        }
        if (hands) HandsOff?.Invoke("the screen that moved it stopped answering");
        if (lapsed) FreeKeptSeat();
        if (revoked)
        {
            DeadmanTripped?.Invoke(holder, silent);
            Revoked?.Invoke("presence lost (deadman)");
            Changed?.Invoke(Snapshot());
        }
        return revoked;
    }

    /// <param name="keep">Lost by accident: the seat is kept for its screen.</param>
    private bool ClearIfHolder(Guid conn, bool keep = false)
    {
        lock (_lock)
        {
            if (_holder != conn) return false;
            if (keep) Keep(conn, Environment.TickCount64);
            _holder = null; _holderName = "";
            return true;
        }
    }

    /// <summary>Keep the seat for the screen of <paramref name="conn"/>, if it said which (under the lock). A connection
    /// that never did leaves the seat to any screen.</summary>
    private void Keep(Guid conn, long now)
    {
        _keptFor = _screens.TryGetValue(conn, out var screen) ? screen : null;
        _keptName = _holderName;
        _keptStandIn = _standIn;
        _keptAt = now;
    }
}
