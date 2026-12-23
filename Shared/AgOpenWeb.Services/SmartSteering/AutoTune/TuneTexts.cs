// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using AgOpenWeb.Models;
using static AgOpenWeb.Models.OperatorText;

namespace AgOpenWeb.Services.SmartSteering.AutoTune;

/// <summary>What the automatic tuner changes: each has its own tuner, limits and undo.</summary>
public enum Tuned
{
    WasZero, RollZero, CountsPerDegree, Ackermann, Motor, Fusion, DeadZone, LookAhead, SpeedFactor, Acquire, Integral, UTurn, SideHill, Style, Horizon, MotorFast, MinPwm,
    RollCompensation, PitRate, Linearity,
}

/// <summary>The tuner's words, as sentences the panel translates.</summary>
internal static class TuneTexts
{
    public static string F(double v, int digits) => v.ToString("F" + digits, CultureInfo.InvariantCulture);

    public static OperatorText Name(Tuned what) => what switch
    {
        Tuned.WasZero => OperatorText.Say("Steer angle sensor zero"),
        Tuned.RollZero => OperatorText.Say("Roll zero"),
        Tuned.CountsPerDegree => OperatorText.Say("Counts per degree"),
        Tuned.Ackermann => OperatorText.Say("Ackermann"),
        Tuned.Motor => OperatorText.Say("Motor strength (Kp / Min PWM)"),
        Tuned.MotorFast => OperatorText.Say("Gain above 12 km/h"),
        Tuned.MinPwm => OperatorText.Say("Minimum PWM"),
        Tuned.Fusion => OperatorText.Say("Heading fusion"),
        Tuned.DeadZone => OperatorText.Say("Dead zone and delay"),
        Tuned.LookAhead => OperatorText.Say("Look-ahead"),
        Tuned.SpeedFactor => OperatorText.Say("Look-ahead speed factor"),
        Tuned.Acquire => OperatorText.Say("Acquire factor"),
        Tuned.Integral => OperatorText.Say("Integral"),
        Tuned.UTurn => OperatorText.Say("U-turn compensation"),
        Tuned.SideHill => OperatorText.Say("Side-hill compensation"),
        Tuned.RollCompensation => OperatorText.Say("Roll compensation"),
        Tuned.PitRate => OperatorText.Say("Pit mode"),
        Tuned.Linearity => OperatorText.Say("Sensor linearity"),
        Tuned.Style => OperatorText.Say("Steering style"),
        _ => OperatorText.Say("Planning ahead"),
    };

    public static OperatorText Change(Tuned what, string old, string now) =>
        Name(what).ThenSay("({old} → {new})", Words("old", old), Words("new", now));

    public static OperatorText Why(TuneVerdict v, bool speedFactor = false) => v switch
    {
        TuneVerdict.Oscillates => OperatorText.Say("Swings round the wanted angle: lower gain"),
        TuneVerdict.DeadBand => OperatorText.Say("Stops short of the wanted angle: higher minimum PWM"),
        TuneVerdict.Slow => OperatorText.Say("Follows late: higher gain"),
        TuneVerdict.Weaves => speedFactor ? OperatorText.Say("Weaves only when fast: bigger speed factor") : OperatorText.Say("Weaves across the line: longer look-ahead"),
        TuneVerdict.ReturnsSlowly => speedFactor ? OperatorText.Say("Stays off the line only when fast: smaller speed factor") : OperatorText.Say("Stays off the line: shorter look-ahead"),
        TuneVerdict.ZoneBelowNoise => OperatorText.Say("Smaller than the sensor noise: the motor chases noise"),
        TuneVerdict.ZoneAboveNoise => OperatorText.Say("Much bigger than the sensor noise: reacts late"),
        TuneVerdict.ZoneFlickers => OperatorText.Say("Switches on and off too often: longer delay"),
        TuneVerdict.MotorHunts => OperatorText.Say("The motor hunts back and forth: shorter delay"),
        TuneVerdict.RollZeroOff => OperatorText.Say("Passes both ways disagree: the zero is off"),
        TuneVerdict.AcquireOvershoots => OperatorText.Say("Shoots past the line: bigger acquire factor"),
        TuneVerdict.AcquireSlow => OperatorText.Say("Creeps onto the line: smaller acquire factor"),
        TuneVerdict.StaysToOneSide => OperatorText.Say("Stays to one side: more integral"),
        TuneVerdict.IntegralWaves => OperatorText.Say("Slow wave across the line: less integral"),
        TuneVerdict.TurnOvershoots => OperatorText.Say("Turns past the next line: less compensation"),
        TuneVerdict.TurnEndsWide => OperatorText.Say("Ends wide of the next line: more compensation"),
        TuneVerdict.FusionDrifts => OperatorText.Say("The IMU drifts off the GPS heading: faster fusion"),
        TuneVerdict.FusionNoisy => OperatorText.Say("GPS heading noise gets through: slower fusion"),
        TuneVerdict.SensorNotLinear => OperatorText.Say("The sensor does not read big angles as small ones"),
        _ => OperatorText.Say("New value found"),
    };
}
