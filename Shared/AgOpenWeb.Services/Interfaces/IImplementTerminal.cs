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
public readonly record struct TerminalStatus(bool On, bool Answers, bool Quiet, int Sections, ulong Open, ulong Ordered);

/// <summary>An implement's terminal that is told the sections and the speed and says what it does.</summary>
public interface IImplementTerminal
{
    TerminalStatus Status { get; }

    /// <summary>Its maker and name; "" while none is switched on.</summary>
    string Name { get; }

    /// <summary>The sections the driver has shut at the terminal, and those opened there again, since the last call. A section
    /// shut there is not ordered open again until the program has switched it off itself.</summary>
    (ulong Shut, ulong Opened) TakeByHand();
}
