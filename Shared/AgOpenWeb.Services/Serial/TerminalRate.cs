// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// The rate at an implement's terminal, in kg/ha (<see cref="ImplementTerminal"/>, whose lock guards it). What the terminal says is
/// what is set; one the operator sets here is sent, and counts only once the terminal says the same. When it says another one each
/// way was tried, the operator is told and the terminal keeps what it has. Nothing is sent again later: not when the link is back,
/// not after a restart, and not when the driver changes it there.
/// </summary>
internal sealed class TerminalRate
{
    /// <summary>The highest that is sent: more is a slip of the finger.</summary>
    public const double Most = 5000;
    private const int AskEvery = 400, Settle = 2000;   // ms; an older rate may be said for a moment after an order
    private readonly Queue<IReadOnlyList<byte[]>> _ways = new();
    private readonly Queue<byte[]> _frames = new();
    private long _sent, _asked;
    private bool _heardSince;   // it has said one since the last order
    private double _before;     // what it said when the order was given
    private RateRefused? _refused;

    /// <summary>As the terminal says; null: it says none.</summary>
    public double? Says { get; private set; }
    /// <summary>Ordered here and not said there yet.</summary>
    public double? Ordered { get; private set; }

    public bool Set(ITerminalProtocol talk, double kgHa)
    {
        if (Says is null || !(kgHa >= 1 && kgHa <= Most)) return false;
        kgHa = Math.Round(kgHa);
        var ways = talk.RateOrders(kgHa);
        if (ways.Count == 0) return false;
        _ways.Clear();
        _frames.Clear();
        foreach (var w in ways) _ways.Enqueue(w);
        Ordered = kgHa;
        _before = Says.Value;
        NextWay();
        return true;
    }

    public void Heard(double? kgHa)
    {
        if (kgHa is null) return;
        Says = kgHa;
        _heardSince = _frames.Count == 0;
        if (_heardSince && Ordered is { } ordered && Math.Abs(kgHa.Value - ordered) < 0.51) Ordered = null;
    }

    /// <summary>What is to be sent for it now; null: nothing.</summary>
    public byte[]? Due(ITerminalProtocol talk, long now)
    {
        if (Ordered is null) return null;
        if (_frames.Count == 0 && now - _sent >= Settle)
        {
            // Another one than before and than the one ordered: somebody has set it at the terminal meanwhile, or it takes ours for something else.
            if (_ways.Count == 0 || _heardSince && Math.Abs(Says!.Value - _before) >= 0.51) { Refuse(); return null; }
            NextWay();
        }
        if (_frames.TryDequeue(out byte[]? order))
        {
            _sent = _asked = now;
            talk.RateOrderGoes();
            return order;
        }
        if (now - _asked < AskEvery) return null;
        _asked = now;
        return talk.AskRate();
    }

    private void NextWay()
    {
        foreach (byte[] f in _ways.Dequeue()) _frames.Enqueue(f);
        _heardSince = false;
    }

    private void Refuse()
    {
        _refused = new RateRefused(Ordered!.Value, _heardSince ? Says : null);
        Ordered = null;
    }

    /// <summary>The terminal is gone: one on its way is not sent any more.</summary>
    public void Lost()
    {
        _heardSince = false;
        if (Ordered is not null) Refuse();
        _ways.Clear();
        _frames.Clear();
        Says = null;
    }

    public void Forget()
    {
        Lost();
        _refused = null;
    }

    public RateRefused? TakeRefused()
    {
        var r = _refused;
        _refused = null;
        return r;
    }
}
