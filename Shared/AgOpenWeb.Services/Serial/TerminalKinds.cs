// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Serial;

/// <summary>What a terminal has said: whether it is started (its own master switch), how many sections it has and which are open
/// (section 1 in bit 0), the rate that is set there in kg/ha (a sprayer's in l/ha), the rest (what is null in there it has not said), and which sections are switched on at its own box whether they are
/// open or not. Null: it said nothing
/// of that. Any answer shows that it is there.</summary>
public readonly record struct TerminalAnswer(bool? Started = null, (int Count, ulong Open)? Sections = null, double? Rate = null, TerminalReadings? More = null, ulong? Switches = null);

/// <summary>
/// The language of one sort of implement terminal: the frames, and nothing of when they are sent or what follows from the answers
/// (<see cref="ImplementTerminal"/>). One talk each, from one thread at a time.
/// </summary>
public interface ITerminalProtocol
{
    /// <summary>The port is opened anew, or the terminal was gone: nothing of before counts.</summary>
    void Begin();
    /// <summary>Is it there? It must do nothing but answer. Null: what it says to the rest shows it.</summary>
    byte[]? Alive();
    /// <summary>What it has to hear once before it takes orders; null: nothing.</summary>
    byte[]? Greeting();
    /// <summary>The order which sections are to be open, section 1 in bit 0.</summary>
    byte[] Order(ulong open, int count);
    /// <summary>The next word that belongs to the last order, where one is not enough; null: all is said.</summary>
    byte[]? Rest() => null;
    /// <summary>Which sections are open? It must do nothing but answer. Null: it cannot be asked, and says it by itself.</summary>
    byte[]? AskSections();
    /// <summary>The speed in m/s; one that is not known must not go as a true one. Null: this terminal takes none.</summary>
    byte[]? Speed(double metresPerSecond, bool known);
    /// <summary>The whole answers in what comes in, however it is cut up.</summary>
    IReadOnlyList<TerminalAnswer> Take(byte[] bytes, int count);
    /// <summary>It says something only when asked, and is told or asked one thing at a time.</summary>
    bool OneAtATime => false;
    /// <summary>It is to be told its sections again so long after the last time (ms), though nothing has changed.</summary>
    int OrderEvery => int.MaxValue;
    /// <summary>How often it is told the speed (ms).</summary>
    int SpeedEvery => 200;
    /// <summary>It needs so long between two of our words (ms).</summary>
    int Gap => 0;
    /// <summary>The orders that set the rate, in kg/ha: the first that it takes counts, each of one or more frames. Empty: this
    /// terminal takes none, or nobody knows how.</summary>
    IReadOnlyList<IReadOnlyList<byte[]>> RateOrders(double kgHa) => [];
    /// <summary>Which rate is set there? It must do nothing but answer.</summary>
    byte[]? AskRate() => Alive();
    /// <summary>One of them goes out now: what comes in next answers nothing that was asked before.</summary>
    void RateOrderGoes() { }
    /// <summary>The next question for what else it can say; null: there is nothing else, or it says it by itself. It must do nothing but answer.</summary>
    byte[]? AskMore() => null;
}

/// <summary>A terminal as the operator knows it.</summary>
/// <param name="Id">In the settings: never changed.</param>
/// <param name="Name">Its maker and name, as they stand on it, and what is to be ticked there when it has a choice.</param>
/// <param name="Seen">Its sections were seen switched over this protocol (Docs/IMPLEMENT_TERMINAL.md says how far). False: nobody has tried it yet.</param>
/// <param name="Baud">The speed of its port, always 8N1.</param>
/// <param name="Sort">What sort of implement it drives.</param>
public sealed record TerminalKind(string Id, string Name, bool Seen, int Baud, Func<ITerminalProtocol> Talk, ImplementSort Sort = ImplementSort.Spreader);

/// <summary>The implement terminals the program can talk to (Docs/IMPLEMENT_TERMINAL.md says where each was seen).</summary>
public static class TerminalKinds
{
    public static readonly IReadOnlyList<TerminalKind> All =
    [
        new("agromehanika-ag-tronik", "Agromehanika AG-Tronik", false, AgTronik.Baud, () => new AgTronikProtocol(), ImplementSort.Sprayer),
        OfBogballe("bogballe-adon", "ADON"),
        OfBogballe("bogballe-icon", "ICON"),
        OfBogballe("bogballe-totz", "TOTZ") with { Seen = true },
        OfBogballe("bogballe-uniq", "UNIQ"),
        OfBogballe("bogballe-zurf", "ZURF"),
        new("hardi-hc5500", "Hardi HC 5500", true, Hardi.Baud, () => new HardiProtocol(), ImplementSort.Sprayer),
        new("hardi-hc6500", "Hardi HC 6500", false, Hardi.Baud, () => new HardiProtocol(), ImplementSort.Sprayer),
        ByAsd("kuhn-quantron-a-asd", "Kuhn QUANTRON-A (GPS Control)"),
        Of("kuhn-quantron-a", "Kuhn QUANTRON-A (TUVR)", false),
        ByAsd("kuhn-quantron-e2-asd", "Kuhn QUANTRON-E2 (GPS Control)"),
        Of("kuhn-quantron-e2", "Kuhn QUANTRON-E2 (TUVR)", false),
        ByAsd("rauch-quantron-a-asd", "Rauch QUANTRON-A (GPS Control)"),
        Of("rauch-quantron-a", "Rauch QUANTRON-A (TUVR)", true),
        ByAsd("rauch-quantron-e2-asd", "Rauch QUANTRON-E2 (GPS Control)") with { Seen = true },
        Of("rauch-quantron-e2", "Rauch QUANTRON-E2 (TUVR)", true),
        Of("vaderstad-controlstation", "V\u00e4derstad ControlStation", false) with { Sort = ImplementSort.Seeder },
    ];

    /// <summary>In the settings, in the place of a terminal: which one it is, is found out.</summary>
    public const string Auto = "auto";

    /// <summary>What it is found out among: each language once, asked in turn whether anybody is there. Most do not say what implement they drive.</summary>
    public static readonly IReadOnlyList<TerminalKind> Found =
    [
        new("tuvr", "TUVR", true, Tuvr.Baud, () => new TuvrProtocol(), ImplementSort.Unknown),
        new("asd", "GPS Control", true, Asd.Baud, () => new AsdProtocol(), ImplementSort.Unknown),
        new("hardi", "Hardi", true, Hardi.Baud, () => new HardiProtocol(), ImplementSort.Sprayer),
        new("ag-tronik", "AG-Tronik", false, AgTronik.Baud, () => new AgTronikProtocol(), ImplementSort.Sprayer),
        new("bogballe", "Bogballe CALIBRATOR", true, Bogballe.Baud, () => new BogballeProtocol()),
    ];

    /// <summary>The ones a setting stands for; none: it is not known here.</summary>
    public static IReadOnlyList<TerminalKind> For(string id) => id == Auto ? Found : Find(id) is { } one ? [one] : [];

    private static TerminalKind Of(string id, string name, bool seen) => new(id, name, seen, Tuvr.Baud, () => new TuvrProtocol());
    private static TerminalKind OfBogballe(string id, string name) => new(id, "Bogballe CALIBRATOR " + name, false, Bogballe.Baud, () => new BogballeProtocol());
    private static TerminalKind ByAsd(string id, string name) => new(id, name, false, Asd.Baud, () => new AsdProtocol());

    public static TerminalKind? Find(string id) => All.FirstOrDefault(k => k.Id == id);
}
