// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>What the operator filled into the implement is still known when the program is started again, less what was spread.</summary>
public sealed class KeptHopper : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(10);   // what a power cut takes of it, as of the map
    private readonly IImplementTerminal _terminal;
    private readonly IPersistentStateService _state;
    private Timer? _timer;

    public KeptHopper(IImplementTerminal terminal, IPersistentStateService state)
    {
        _terminal = terminal;
        _state = state;
        if (state.State.HopperKg is { } kg) terminal.Fill(kg, state.State.HopperFullKg);
    }

    public void Start() => _timer ??= new Timer(_ => Keep(), null, Every, Every);

    public void Dispose() => _timer?.Dispose();

    /// <summary>Written only when it has changed. The file is written elsewhere: a slow disk holds nobody up. What a terminal weighs itself is not kept.</summary>
    public Task Keep()
    {
        var hopper = _terminal.Status.Hopper is { Said: false } typed ? typed : default(HopperContents?);
        var state = _state.State;
        if (hopper?.Kg == state.HopperKg) return Task.CompletedTask;
        state.HopperKg = hopper?.Kg;
        state.HopperFullKg = hopper?.Full ?? 0;
        return Task.Run(_state.Save);
    }
}
