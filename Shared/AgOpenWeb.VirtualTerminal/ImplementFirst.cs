// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using SharpIsoTerm;

namespace AgOpenWeb.VirtualTerminal;

/// <summary>
/// Whose pages a terminal shows until the operator chooses: an implement's before a task controller's. The library shows
/// whichever was ready first, and a task controller with pages of its own (the one AgOpenWeb runs has them) is on the bus
/// before any implement: the operator opened the terminal and saw no implement.
/// </summary>
public sealed class ImplementFirst
{
    private readonly object _gate = new();
    private readonly ulong?[] _chosen;

    /// <param name="show">Shows the implement of this NAME on this terminal; comes on the stack's thread.</param>
    public ImplementFirst(VirtualTerminalStack stack, Action<int, ulong> show)
    {
        _chosen = new ulong?[stack.Terminals.Count];
        foreach (var vt in stack.Terminals)
        {
            int index = vt.Index;
            vt.WorkingSetsChanged += (shown, list) =>
            {
                ulong? chosen;
                lock (_gate) chosen = _chosen[index];
                if (Instead(shown, list, chosen) is { } name) show(index, name);
            };
        }
    }

    /// <summary>The operator chose this one: a task controller stays then.</summary>
    public void Chosen(int terminal, ulong name)
    {
        lock (_gate) if (terminal >= 0 && terminal < _chosen.Length) _chosen[terminal] = name;
    }

    /// <summary>By its NAME: the function (bits 40-47) is ISO 11783-5's task controller.</summary>
    public static bool IsTaskController(ulong name) => (name >> 40 & 0xFF) == 130;

    // The implement to show instead of the task controller shown; null: leave it.
    private static ulong? Instead(ulong? shown, IReadOnlyList<WorkingSetInfo> list, ulong? chosen)
    {
        if (shown is not { } now || now == chosen || !IsTaskController(now)) return null;
        ulong? first = null;
        foreach (var ws in list)
        {
            if (IsTaskController(ws.Name) || ws.State != PoolState.Ready || ws.Selectable == false) continue;
            if (ws.Name == chosen) return ws.Name;
            first ??= ws.Name;
        }
        return first;
    }
}
