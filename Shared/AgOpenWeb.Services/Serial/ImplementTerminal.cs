// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// The talk with an implement's terminal, without the port and in whatever language it speaks (<see cref="ITerminalProtocol"/>):
/// what is due to be sent, and what its answers mean. An implement may start by itself when it is told to, so:
/// <list type="bullet">
/// <item>until it answers it is only asked whether it is there; then it hears first that all sections are off;</item>
/// <item>the sections are sent when they change, and again only while no answer shows them (an order may be lost on the cable;
/// one to open that is refused is not repeated for ever, one to shut is);</item>
/// <item>a section the driver shuts at the terminal stays shut, whatever the program orders next, until the program has switched
/// it off itself (<see cref="TakeByHand"/>);</item>
/// <item>a rate is sent once, when the operator sets it here, and is set when the terminal says so (<see cref="TerminalRate"/>);</item>
/// <item>the last word before the port is closed is all sections off (<see cref="Farewell"/>).</item>
/// </list>
/// Any thread.
/// </summary>
public sealed class ImplementTerminal : IImplementTerminal
{
    /// <summary>So long without an answer it is gone, and is greeted anew when it is back.</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(5);
    /// <summary>So long without an answer (one a second is asked for) nobody knows what it does.</summary>
    public static readonly TimeSpan QuietAfter = TimeSpan.FromSeconds(2.5);

    private const int AskEvery = 1000, AgainAfter = 700, AgainLater = 1000, Tries = 3, ShutFirst = 1000, Settled = 500;
    // One that only answers: how long it has for it (an order it may not answer at all), how often it is asked for its sections, and until they are as ordered
    private const int AnswerWithin = 200, AfterOrder = 100, SectionsEvery = 500, SectionsSoon = 150, MoreEvery = 200;

    /// <summary>What the program wants now.</summary>
    /// <param name="Open">The sections to be open, section 1 in bit 0.</param>
    /// <param name="Sections">How many the implement has here.</param>
    /// <param name="Speed">In m/s, as the GPS has it, not rounded.</param>
    public readonly record struct Wish(ulong Open, int Sections, double Speed, bool SpeedKnown);

    private readonly object _sync = new();
    private ITerminalProtocol? _talk;
    private ImplementSort _sort;
    private string _name = "";
    private bool _looking;
    private TerminalReadings _more;
    private double _fullest, _least;                   // what the terminal said is in its hopper: the most since it was filled, the least since
    private const double Filled = 50;                  // kg: a scale wavers by less on the move
    private long _moreAsked;
    private readonly SpreadAmount _spread = new();
    private bool _open, _ended;
    private bool _answers, _greet, _shutFirst;
    private long _heard, _asked, _greeted, _speedSent, _sectionsAsked, _sent;
    private readonly TerminalRate _rate = new();
    private ulong _ordered;
    private int _orderedCount, _tries;
    private bool _followed, _again;                    // an answer showed the order; it is to be sent once more
    private long _orderedAt;
    private readonly long[] _changed = new long[64];   // when a section was ordered something else last
    private int _sections;
    private ulong _said, _now;                         // the sections as it said them; the same, or none while it is stopped
    private bool _master, _masterSeen, _saysMaster;   // (it may not say at all whether it is started)
    private ulong _switches;                           // switched on at its own box, where it says so
    private bool _singly;                              // it has had one open further out than a shut one
    private ulong _held;                               // shut by hand: not ordered open
    private ulong _told;                               // ... and the program knows
    private ulong _byHand, _byStop;                    // shut by hand and not opened again since; the ones of them that went all at once
    private ulong _shut, _opened;                      // for TakeByHand

    /// <summary>The time in ms (a test has its own).</summary>
    internal Func<long> Time { get; set; } = () => Environment.TickCount64;

    public TerminalStatus Status
    {
        get
        {
            lock (_sync)
            {
                long silent = Time() - _heard;
                bool there = _open && _answers && silent < LostAfter.TotalMilliseconds;
                return new TerminalStatus(_talk is not null, there, there && silent >= QuietAfter.TotalMilliseconds, there ? _sections : 0, there ? _now : 0, there ? Can(_ordered) : 0,
                    there ? _rate.Says : null, there ? _rate.Ordered : null,
                    _sort, there ? _more : default, _spread.Kg, Hopper(there), there && _masterSeen && !_master);
            }
        }
    }

    public string Name { get { lock (_sync) return _looking && !_answers ? "" : _name; } }

    public (ulong Shut, ulong Opened) TakeByHand()
    {
        lock (_sync)
        {
            var news = (_shut, _opened);
            _told |= _shut;
            _shut = _opened = 0;
            return news;
        }
    }

    public void Worked(double? squareMetres) { lock (_sync) _spread.Worked(squareMetres, _more.Actual is > 0 and var comes ? comes : _rate.Says); }   // (0: not measured yet)

    public void Fill(double? kg, double? full = null) { lock (_sync) _spread.Fill(kg, full); }

    // As the terminal says, where it does; one that never said more than nothing has no scale.
    private HopperContents? Hopper(bool there) =>
        there && _fullest > 0 && _more.Hopper is { } said ? new(said, true, _fullest)
        : _spread.Left is { } left ? new(left, false, _spread.Full) : null;

    /// <summary>The operator sets the rate, in kg/ha. False: nobody is there to take it, it takes none, or not this one.</summary>
    public bool SetRate(double kgHa)
    {
        lock (_sync) return _open && !_ended && _answers && _talk is not null && Time() - _heard < QuietAfter.TotalMilliseconds && _rate.Set(_talk, kgHa);
    }

    public RateRefused? TakeRefusedRate() { lock (_sync) return _rate.TakeRefused(); }

    /// <summary>The operator has switched the link to this terminal on; null: off. <paramref name="looking"/>: it is only tried whether it is this one.</summary>
    public void Wanted(TerminalKind? kind, bool looking = false)
    {
        lock (_sync)
        {
            _talk = kind?.Talk();
            _name = kind?.Name ?? "";
            _looking = looking;
            _sort = kind?.Sort ?? default;
            _shut = _opened = 0;
            _rate.Forget();
        }
    }

    /// <summary>The port is open.</summary>
    public void Opened()
    {
        lock (_sync)
        {
            _open = true;
            _ended = false;
            Forget();
            _asked = Time() - AskEvery;
        }
    }

    /// <summary>The port is closed, or gone.</summary>
    public void Closed()
    {
        lock (_sync)
        {
            _open = false;
            Forget();
        }
    }

    private void Forget()
    {
        _talk?.Begin();
        _singly = _answers = _greet = _shutFirst = _followed = _again = _master = _masterSeen = _saysMaster = false;
        _sections = _orderedCount = 0;
        _rate.Lost();
        _more = default;
        _fullest = _least = 0;
        _switches = _ordered = _said = _now = _held = _told = _byHand = _byStop = _shut = _opened = 0;
    }

    /// <summary>What came in. True: some of it was an answer.</summary>
    public bool Take(byte[] bytes, int count)
    {
        lock (_sync)
        {
            if (_talk is null) return false;
            var answers = _talk.Take(bytes, count);
            foreach (var (started, sections, rate, more, switches) in answers)
            {
                if (_answers && Time() - _heard >= LostAfter.TotalMilliseconds) Forget();
                _heard = Time();
                if (!_answers) _answers = _greet = true;
                if (started is { } on) TakeMaster(on);
                if (sections is var (n, which)) TakeSections(n, which);
                if (switches is { } there)
                {
                    Back(there & ~_switches & _byHand);   // switched on there again: it waits for our order, and so does not open by itself
                    _switches = there;
                }
                _rate.Heard(rate);
                if (more is { } m) _more = new(Newer(m.Actual, _more.Actual), Newer(m.Width, _more.Width), Newer(m.Speed, _more.Speed), Newer(m.Area, _more.Area), Newer(m.Way, _more.Way), Newer(m.Hopper, _more.Hopper));
                if (more?.Hopper is { } kg)
                {
                    if (kg >= _fullest || kg > _least + Filled) _fullest = _least = kg;
                    else _least = Math.Min(_least, kg);
                }
            }
            return answers.Count > 0;
        }
    }

    private static double? Newer(double? said, double? before) => said is null ? before : said < 0 ? null : said;

    private void TakeMaster(bool on)
    {
        _saysMaster = true;
        if (on == _master) return;
        _master = on;
        if (on)
        {
            // Started at the terminal: the sections that went when it was stopped work again, and it is told them anew.
            if (_masterSeen) Back(_byHand & _byStop);
            _masterSeen = _again = true;
        }
        Seen();
    }

    private void TakeSections(int count, ulong open)
    {
        _sections = count;
        _said = open & Mask(count);
        Seen();
    }

    // What the implement has open now, against what it had before.
    private void Seen()
    {
        ulong open = _masterSeen && !_master ? 0 : _said, before = _now;
        _now = open;
        _singly |= Can(open) != open;
        ulong can = Can(_ordered);
        _followed |= open == _ordered;
        ulong gone = before & ~open & can;
        for (int i = 0; i < 64; i++)
            if ((gone >> i & 1) != 0 && Time() - _changed[i] < Settled) gone &= ~(1UL << i);   // (may be the answer to an order before)
        if (gone != 0)
        {
            _byHand |= gone;
            _byStop = (open & _ordered) == 0 ? _byStop | gone : _byStop & ~gone;
            _held |= gone;
            _told &= ~gone;
            _shut |= gone;
            _opened &= ~gone;
        }
        Back(open & ~before & _byHand);
    }

    // Of the sections ordered, those the implement can open. A spreader makes its width narrower from the outside in on each side: a section
    // opens only together with those inside of it (a real QUANTRON-E2 with four of them), and shuts with them without anybody's hand.
    private ulong Can(ulong ordered)
    {
        if (_singly || _sort is not (ImplementSort.Spreader or ImplementSort.Unknown)) return ordered;
        return FromInside(ordered, _sections);
    }

    internal static ulong FromInside(ulong ordered, int sections)
    {
        int half = sections / 2;
        for (int step = 1; step < half; step++)
        {
            int left = half - 1 - step, right = sections - half + step;
            if ((ordered >> (left + 1) & 1) == 0) ordered &= ~(1UL << left);
            if ((ordered >> (right - 1) & 1) == 0) ordered &= ~(1UL << right);
        }
        return ordered;
    }

    private void Back(ulong sections)
    {
        _byHand &= ~sections;
        _byStop &= ~sections;
        _held &= ~sections;
        _shut &= ~sections;
        _opened |= sections;
    }

    /// <summary>What is to be sent now. Asked for every 50 ms or so, and at once when the sections change.</summary>
    public IReadOnlyList<byte[]> Due(Wish wish)
    {
        lock (_sync)
        {
            if (!_open || _ended || _talk is null) return Array.Empty<byte[]>();
            long now = Time();
            if (_answers && now - _heard >= LostAfter.TotalMilliseconds) Forget();
            if (now - _sent < _talk.Gap) return Array.Empty<byte[]>();
            if (_talk.OneAtATime && _heard < _sent && now - _sent < (_sent == _orderedAt ? AfterOrder : AnswerWithin)) return Array.Empty<byte[]>();
            var frames = Due(_talk, wish, now);
            if (frames.Count > 0) _sent = now;
            return frames;
        }
    }

    private List<byte[]> Due(ITerminalProtocol talk, Wish wish, long now)
    {
        var frames = new List<byte[]>();
        bool one = talk.OneAtATime;
        if (now - _asked >= AskEvery)
        {
            _asked = now;
            if (talk.Alive() is { } alive) frames.Add(alive);
        }
        if (!_answers || one && frames.Count > 0) return frames;

        int count = Math.Clamp(wish.Sections, 1, 64);
        if (_greet)
        {
            _greet = false;
            _shutFirst = true;
            _greeted = _sectionsAsked = now;
            _speedSent = now - talk.SpeedEvery;
            _sections = 0;   // what it says from here on
            if (talk.Greeting() is { } greeting)
            {
                frames.Add(greeting);
                if (one) { _again = true; return frames; }   // (the order comes next)
            }
            Order(talk, 0, count, now, frames);
            if (one) return frames;
        }
        _shutFirst &= now - _greeted < ShutFirst && !(_sections > 0 && _now == 0);
        _held &= ~(_told & ~wish.Open);
        ulong open = _shutFirst ? 0 : wish.Open & Mask(count) & ~_held;
        if (open != _ordered || count != _orderedCount || _again) Order(talk, open, count, now, frames);
        else if (talk.Rest() is { } rest) frames.Add(rest);
        else if (!_followed && now - _orderedAt >= Again() || now - _orderedAt >= talk.OrderEvery)
        {
            _orderedAt = now;
            _tries++;
            frames.Add(talk.Order(_ordered, _orderedCount));
        }
        else if (one ? now - _sectionsAsked >= (_followed || _tries >= Tries ? SectionsEvery : SectionsSoon) : now - _sectionsAsked >= AskEvery && now - _orderedAt >= Settled)
        {
            _sectionsAsked = now;   // what the driver does there: should its own word of it get lost, or not come at all
            if (talk.AskSections() is { } which) frames.Add(which);
        }
        if (one && frames.Count > 0) return frames;
        if (_rate.Due(talk, now) is { } forRate)
        {
            frames.Add(forRate);
            if (one) return frames;
        }
        if (now - _speedSent >= talk.SpeedEvery)
        {
            _speedSent = now;
            if (talk.Speed(wish.Speed, wish.SpeedKnown) is { } speed) frames.Add(speed);
            if (one && frames.Count > 0) return frames;
        }
        if (now - _moreAsked >= MoreEvery)
        {
            _moreAsked = now;
            if (talk.AskMore() is { } more) frames.Add(more);
        }
        return frames;
    }

    // How long after an order it is sent once more while the terminal does not do it. One that takes none until it is started, and does
    // not say when that is, is told again and again; the others are told when they are started (TakeMaster).
    private int Again() => _tries < Tries || (_now & ~_ordered) != 0 ? AgainAfter : _saysMaster ? int.MaxValue : AgainLater;

    private void Order(ITerminalProtocol talk, ulong open, int count, long now, List<byte[]> frames)
    {
        for (int i = 0; i < 64; i++) if (((open ^ _ordered) >> i & 1) != 0) _changed[i] = now;
        _ordered = open;
        _orderedCount = count;
        _orderedAt = now;
        if (talk.OneAtATime) _sectionsAsked = now - SectionsSoon;   // asked at once
        _tries = 1;
        _followed = _again = false;
        _byHand &= ~open;
        frames.Add(talk.Order(open, count));
    }

    /// <summary>The last word before the port is closed: all sections off, and the question whether they are where that is not said
    /// by itself. Nothing when nobody is there to hear it. Nothing else is sent after it.</summary>
    public IReadOnlyList<byte[]> Farewell()
    {
        lock (_sync)
        {
            _ended = true;
            if (!_open || !_answers || _talk is null) return Array.Empty<byte[]>();
            _ordered = 0;
            byte[] off = _talk.Order(0, Math.Max(1, _orderedCount));
            return _talk.OneAtATime && _talk.AskSections() is { } which ? new[] { off, which } : new[] { off };
        }
    }

    /// <summary>It has said that no section is open.</summary>
    public bool AllShut
    {
        get { lock (_sync) return _sections > 0 && _now == 0; }
    }

    private static ulong Mask(int count) => count >= 64 ? ulong.MaxValue : (1UL << count) - 1;
}
