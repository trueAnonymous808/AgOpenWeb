// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.Serial;

/// <summary>What a terminal has said: whether it is started (its own master switch), how many sections it has and which are open
/// (section 1 in bit 0). Null: it said nothing of that. Any answer shows that it is there.</summary>
public readonly record struct TerminalAnswer(bool? Started = null, (int Count, ulong Open)? Sections = null);

/// <summary>
/// The language of one sort of implement terminal: the frames, and nothing of when they are sent or what follows from the answers
/// (<see cref="ImplementTerminal"/>). One talk each, from one thread at a time.
/// </summary>
public interface ITerminalProtocol
{
    /// <summary>The port is opened anew, or the terminal was gone: nothing of before counts.</summary>
    void Begin();
    /// <summary>Is it there? It must do nothing but answer.</summary>
    byte[] Alive();
    /// <summary>What it has to hear once before it takes orders; null: nothing.</summary>
    byte[]? Greeting();
    /// <summary>The order which sections are to be open, section 1 in bit 0.</summary>
    byte[] Order(ulong open, int count);
    /// <summary>Which sections are open? It must do nothing but answer.</summary>
    byte[] AskSections();
    /// <summary>The speed in m/s; one that is not known must not go as a true one. Null: this terminal takes none.</summary>
    byte[]? Speed(double metresPerSecond, bool known);
    /// <summary>The whole answers in what comes in, however it is cut up.</summary>
    IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count);
}

/// <summary>A terminal as the operator knows it.</summary>
/// <param name="Id">In the settings: never changed.</param>
/// <param name="Name">Its maker and name, as they stand on it.</param>
/// <param name="Seen">Others have switched sections with it over this protocol. False: nobody has tried it yet.</param>
/// <param name="Baud">The speed of its port, always 8N1.</param>
public sealed record TerminalKind(string Id, string Name, bool Seen, int Baud, Func<ITerminalProtocol> Talk);

/// <summary>The implement terminals the program can talk to (Docs/IMPLEMENT_TERMINAL.md says where each was seen).</summary>
public static class TerminalKinds
{
    public static readonly IReadOnlyList<TerminalKind> All =
    [
        Of("kuhn-quantron-a", "Kuhn QUANTRON-A", false),
        Of("kuhn-quantron-e2", "Kuhn QUANTRON-E2", false),
        Of("rauch-quantron-a", "Rauch QUANTRON-A", true),
        Of("rauch-quantron-e2", "Rauch QUANTRON-E2", false),
        Of("vaderstad-controlstation", "V\u00e4derstad ControlStation", false),
    ];

    private static TerminalKind Of(string id, string name, bool seen) => new(id, name, seen, Tuvr.Baud, () => new TuvrProtocol());

    public static TerminalKind? Find(string id) => All.FirstOrDefault(k => k.Id == id);
}
