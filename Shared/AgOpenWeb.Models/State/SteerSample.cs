// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.State;

/// <summary>
/// What rocking ground taught (RoughGround): the roll compensation's timing and height factor, and pit mode's rate, each with
/// whether it is worth a change, and the values they were measured with (a suggestion for others is out of date).
/// </summary>
public sealed record RoughGroundReport(bool RollWants, double RollShiftS, double RollGain, double WithShiftS, double WithGain);

/// <summary>
/// One fix as the automatic steering tuner sees it: what was steered, what the wheels did and how far the tractor was off the
/// line. Made by the GPS cycle, immutable, read on the host loop.
/// </summary>
public sealed record SteerSample
{
    /// <summary>Seconds on the app's clock.</summary>
    public double T { get; init; }
    public double Easting { get; init; }
    public double Northing { get; init; }
    public double HeadingRad { get; init; }
    /// <summary>The GPS heading alone, before the IMU (radians); NaN when the heading is not fused with an IMU.</summary>
    public double GpsHeadingRad { get; init; } = double.NaN;
    /// <summary>The roll with its zero taken off (degrees); NaN without an IMU.</summary>
    public double RollDeg { get; init; } = double.NaN;
    /// <summary>The IMU's pitch as it reports it, degrees; NaN without an IMU. Only recorded.</summary>
    public double PitchDeg { get; init; } = double.NaN;
    /// <summary>How hard the steering motor is driven as the module reports it (0 to 255); NaN without a module. Only recorded.</summary>
    public double MotorPwm { get; init; } = double.NaN;
    /// <summary>The distance off the line (m, + right), as the tractor really runs.</summary>
    public double OffLineM { get; init; }
    /// <summary>The angle the module was steering to until this fix (degrees; a dead zone holds it); NaN: none.</summary>
    public double SentDeg { get; init; } = double.NaN;
    public double WheelsDeg { get; init; }
    public double SpeedKmh { get; init; }
    /// <summary>The IMU's own heading (degrees); NaN without one.</summary>
    public double ImuHeadingDeg { get; init; } = double.NaN;
    /// <summary>The learnt offset of the straight ahead (degrees); NaN while nothing learnt it.</summary>
    public double OffsetDeg { get; init; } = double.NaN;
    /// <summary>The steering's play as measured (degrees); NaN: not yet.</summary>
    public double PlayDeg { get; init; } = double.NaN;
    /// <summary>MPC's share of the angle in the hybrid (0 to 1).</summary>
    public double MpcShare { get; init; }
    /// <summary>The steering's dead time in use (s).</summary>
    public double DeadTimeS { get; init; } = 0.2;
    /// <summary>Another number: another field's (or origin's) metres.</summary>
    public int Plane { get; init; }
    /// <summary>How many times finer the module's sensor offset is than its counts per degree (SensorModuleData).</summary>
    public int WasScale { get; init; } = 1;
    /// <summary>Another number: the line was moved since (nudged, snapped to the tractor) or is another one.</summary>
    public int LineMoves { get; init; }
    /// <summary>The pass driven, counted from the track.</summary>
    public int Pass { get; init; }
    public bool SameWay { get; init; }
    /// <summary>RTK fix (quality 4) on this fix, settled or not.</summary>
    public bool RtkFixed { get; init; }

    public bool Engaged { get; init; }
    /// <summary>AutoSteer follows an AB line or a curve (no contour, no recorded path, no U-turn).</summary>
    public bool OnTrack { get; init; }
    public bool InUTurn { get; init; }
    /// <summary>The model drives the U-turns, not Pure Pursuit or Stanley with its compensation.</summary>
    public bool TurnByModel { get; init; }
    public bool Contour { get; init; }
    public bool Reverse { get; init; }
    public bool FreeDrive { get; init; }
    /// <summary>The steer module answers and steers.</summary>
    public bool ModuleSteers { get; init; }
    /// <summary>The steer module sends its wheel angle.</summary>
    public bool ModuleHere { get; init; }
    public bool InDeadZone { get; init; }
    /// <summary>A settled RTK fix: only then something is learnt.</summary>
    public bool GoodData { get; init; }
    public bool Simulator { get; init; }
    /// <summary>What rocking ground taught so far; null: nothing yet.</summary>
    public RoughGroundReport? Rough { get; init; }
}
