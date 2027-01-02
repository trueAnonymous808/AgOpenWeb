// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.Interfaces;

/// <summary>How it stands with an implement's terminal on a serial port (<see cref="Serial.ImplementTerminal"/>).</summary>
/// <param name="On">The operator has chosen a port for it and switched it on.</param>
/// <param name="Answers">It is there: the port is open and it answered within the last seconds.</param>
/// <param name="Quiet">It has missed more than one answer: what it does now is not known.</param>
/// <param name="Sections">How many sections it has; 0: it has not said so yet.</param>
/// <param name="Open">The sections it has open, section 1 in bit 0; none while it is stopped at its own master switch.</param>
/// <param name="Ordered">The sections it was last told to have open.</param>
/// <param name="Rate">The rate that is set there, in kg/ha, as it says; null: it says none.</param>
/// <param name="RateOrdered">The rate it was told and has not said yet.</param>
/// <param name="Sort">What sort of implement it drives.</param>
/// <param name="More">What else it says.</param>
/// <param name="Spread">About how much it has spread since the field was opened, in kg; null: it says no rate, or no field is open.</param>
/// <param name="Hopper">What is in its hopper or tank; null: not known.</param>
/// <param name="Stopped">It says that it is stopped at its own master switch: whatever it is ordered, nothing comes out of it.</param>
public readonly record struct TerminalStatus(bool On, bool Answers, bool Quiet, int Sections, ulong Open, ulong Ordered, double? Rate = null, double? RateOrdered = null,
    ImplementSort Sort = ImplementSort.Unknown, TerminalReadings More = default, double? Spread = null,
    HopperContents? Hopper = null, bool Stopped = false);

/// <summary>What is in an implement's hopper, in kg (a sprayer's tank: l).</summary>
/// <param name="Said">The terminal says it (most weigh it); else it is reckoned here from what was filled and what was spread since.</param>
/// <param name="Full">As much as there was after the last filling.</param>
public readonly record struct HopperContents(double Kg, bool Said, double Full)
{
    /// <summary>It is time to fill it.</summary>
    public bool Low => Kg <= Full / 10;
}

/// <summary>The sorts of implements that have a terminal of this kind (on the wire: the number).</summary>
public enum ImplementSort : byte { Unknown, Spreader, Seeder, Sprayer }

/// <summary>What a terminal says beside its sections and the rate that is set. Null: it does not say it.</summary>
/// <param name="Actual">The rate that comes out now, kg/ha.</param>
/// <param name="Width">The width it works at now, m.</param>
/// <param name="Speed">The speed it reckons with, m/s.</param>
/// <param name="Area">Its own counter of the area, m².</param>
/// <param name="Way">Its own counter of the way, m.</param>
/// <param name="Hopper">What is in its hopper, kg.</param>
public readonly record struct TerminalReadings(double? Actual = null, double? Width = null, double? Speed = null, double? Area = null, double? Way = null, double? Hopper = null);

/// <summary>A rate the operator set here that the terminal did not take, and the rate it says instead (null: it went silent). kg/ha.</summary>
public sealed record RateRefused(double Ordered, double? Says);

/// <summary>An implement's terminal that is told the sections and the speed and says what it does.</summary>
public interface IImplementTerminal
{
    TerminalStatus Status { get; }

    /// <summary>Its maker and name, or its language when it was found by itself; "" while none is switched on, and while it is looked for.</summary>
    string Name { get; }

    /// <summary>The sections the driver has shut at the terminal, and those opened there again, since the last call. A section
    /// shut there is not ordered open again until the program has switched it off itself.</summary>
    (ulong Shut, ulong Opened) TakeByHand();

    /// <summary>The ground worked on the field so far, in m²; null: no field is open. What the implement has spread follows from it.</summary>
    void Worked(double? squareMetres);

    /// <summary>The operator says what is in the hopper now, in kg; null: it is not known. <paramref name="full"/>: as much as there was after the
    /// last filling, when that is not now (the program was started again).</summary>
    void Fill(double? kg, double? full = null);

    /// <summary>A rate that was not taken, since the last call.</summary>
    RateRefused? TakeRefusedRate();
}
