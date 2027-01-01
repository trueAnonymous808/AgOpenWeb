// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models;

/// <summary>What is on one serial port of the computer: the receiver ("gps"), a module ("steer", "machine", "imu"), the output
/// for the corrections ("rtcm"), the radio that brings them ("radio") or an implement's terminal ("terminal").</summary>
public sealed class SerialLinkSetting
{
    public string Use { get; set; } = "";
    /// <summary>For "terminal" also "auto": it is looked for.</summary>
    public string Port { get; set; } = "";
    /// <summary>0: found by listening.</summary>
    public int Baud { get; set; }
    public bool On { get; set; }
    /// <summary>For "terminal": which one (the id of a <c>TerminalKind</c>).</summary>
    public string Terminal { get; set; } = "";
    /// <summary>Where it was found the last time, and as which one: looked for there first.</summary>
    public string LastPort { get; set; } = "";
    public string LastTerminal { get; set; } = "";
}
