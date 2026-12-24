// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models;

/// <summary>What is on one serial port of the computer: the receiver ("gps"), a module ("steer", "machine", "imu"), the output
/// for the corrections ("rtcm") or the radio that brings them ("radio").</summary>
public sealed class SerialLinkSetting
{
    public string Use { get; set; } = "";
    public string Port { get; set; } = "";
    /// <summary>0: found by listening.</summary>
    public int Baud { get; set; }
    public bool On { get; set; }
}
