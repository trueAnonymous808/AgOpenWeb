// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Gps;

namespace AgOpenWeb.Services.SmartSteering.AutoTune;

/// <summary>
/// The steering values the automatic tuner works on. As they were when it was switched on they are its baseline: the centre of
/// the limits, and what "restore" goes back to; kept with the vehicle profile as one line of text.
/// </summary>
public sealed class SteerBaseline
{
    public int Kp, MinPwm, Ackermann, WasOffset, DeadZoneHeading, DeadZoneDelay;   // the dead zone in hundredths of a degree, s
    public double Cpd, Hold, SpeedFactor, SideHill, RollZero, AcquireFactor, Integral, UTurnComp;
    /// <summary>GPS's weight on the IMU's offset at each heading, as the fusion uses it.</summary>
    public double FusionWeight;

    private double[] All() => new[] { Kp, MinPwm, Cpd, Ackermann, WasOffset, DeadZoneHeading, DeadZoneDelay, Hold, SpeedFactor, SideHill,
        RollZero, AcquireFactor, Integral, UTurnComp, FusionWeight };

    public string Save() => string.Join(";", All().Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    /// <summary>From its stored line; null when there is none or it cannot be read.</summary>
    public static SteerBaseline? Load(string? line)
    {
        string[] p = (line ?? "").Split(';');
        if (p.Length != 15) return null;
        var v = new double[p.Length];
        for (int i = 0; i < p.Length; i++)
            if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]) || Math.Abs(v[i]) > 1e6) return null;
        return new SteerBaseline
        {
            Kp = (int)v[0], MinPwm = (int)v[1], Cpd = v[2], Ackermann = (int)v[3], WasOffset = (int)v[4], DeadZoneHeading = (int)v[5],
            DeadZoneDelay = (int)v[6], Hold = v[7], SpeedFactor = v[8], SideHill = v[9], RollZero = v[10], AcquireFactor = v[11],
            Integral = v[12], UTurnComp = v[13], FusionWeight = v[14],
        };
    }

    /// <summary>The values in use.</summary>
    public static SteerBaseline From(ConfigurationStore s) => new()
    {
        Kp = s.AutoSteer.ProportionalGain,
        MinPwm = s.AutoSteer.MinPwm,
        Cpd = s.AutoSteer.CountsPerDegree,
        Ackermann = s.AutoSteer.Ackermann,
        WasOffset = s.AutoSteer.WasOffset,
        DeadZoneHeading = (int)Math.Round(s.AutoSteer.DeadzoneHeading * 100),
        DeadZoneDelay = s.AutoSteer.DeadzoneDelay,
        Hold = s.Guidance.GoalPointLookAheadHold,
        SpeedFactor = s.Guidance.GoalPointLookAheadMult,
        SideHill = s.AutoSteer.SideHillCompensation,
        RollZero = s.Ahrs.RollZero,
        AcquireFactor = s.Guidance.GoalPointAcquireFactor,
        Integral = s.Guidance.PurePursuitIntegralGain,
        UTurnComp = s.Guidance.UTurnCompensation,
        FusionWeight = Math.Clamp(s.Connections.HeadingFusionWeight, 0, 1) * GpsHeadingFusionService.FusionShareToWeight,
    };

    /// <summary>Puts these values in use. Only what differs is written: a value the operator typed with more digits than the
    /// tuner works with stays as typed while another one changes, and AutoSteer goes off only for a roll zero that moves.</summary>
    public void WriteTo(ConfigurationStore s)
    {
        var now = From(s);
        var a = s.AutoSteer;
        var g = s.Guidance;
        if (Kp != now.Kp) a.ProportionalGain = Math.Clamp(Kp, 1, 200);
        if (MinPwm != now.MinPwm) a.MinPwm = Math.Clamp(MinPwm, 1, 200);
        if (Cpd != now.Cpd) a.CountsPerDegree = Math.Clamp(Cpd, 1, 255);
        if (Ackermann != now.Ackermann) a.Ackermann = Math.Clamp(Ackermann, 1, 200);
        if (WasOffset != now.WasOffset) a.WasOffset = Math.Clamp(WasOffset, -WasCalibration.MaxOffset, WasCalibration.MaxOffset);
        if (DeadZoneHeading != now.DeadZoneHeading) a.DeadzoneHeading = Math.Clamp(DeadZoneHeading, 0, 500) / 100.0;
        if (DeadZoneDelay != now.DeadZoneDelay) a.DeadzoneDelay = Math.Clamp(DeadZoneDelay, 0, 50);
        if (SideHill != now.SideHill) a.SideHillCompensation = Math.Clamp(Math.Round(SideHill, 2), 0, 1);
        if (Hold != now.Hold) g.GoalPointLookAheadHold = Math.Clamp(Math.Round(Hold, 1), 1, 10);
        if (SpeedFactor != now.SpeedFactor) g.GoalPointLookAheadMult = Math.Clamp(Math.Round(SpeedFactor, 1), 0.5, 3);
        if (AcquireFactor != now.AcquireFactor) g.GoalPointAcquireFactor = Math.Clamp(Math.Round(AcquireFactor, 2), 0.2, 3);
        if (Integral != now.Integral) g.PurePursuitIntegralGain = Math.Clamp(Math.Round(Integral, 2), 0, 1);
        if (UTurnComp != now.UTurnComp) g.UTurnCompensation = Math.Clamp(Math.Round(UTurnComp, 2), 0.2, 2);
        if (RollZero != now.RollZero) s.Ahrs.RollZero = Math.Clamp(RollZero, -20, 20);
        if (FusionWeight != now.FusionWeight)
            s.Connections.HeadingFusionWeight = Math.Clamp(Math.Round(FusionWeight / GpsHeadingFusionService.FusionShareToWeight, 3), 0.01, 1);
    }
}

/// <summary>
/// How far the automatic tuner may take each value from the baseline: whatever the tuners say, the steering never drifts
/// further than this without the operator.
/// </summary>
public static class SteerAutoGuard
{
    public const double CooldownS = 60;          // at most one automatic change a minute, over all tuners
    public const double MinWasStepDeg = 0.2;     // smaller zero corrections are noise, not worth a change
    public const double LowFactor = 0.33, HighFactor = 3.0;   // of the starting value, for the factor-type values
    /// <summary>One zero correction this big, or the zero moved this far since the last warning: usually a loose sensor.</summary>
    public const double WasMountWarnDeg = 2;
    private const double E = 1e-9;

    private static bool Factor(double start, double v) => v >= start * LowFactor - E && v <= start * HighFactor + E;

    public static bool KpOk(SteerBaseline b, int kp) => kp >= Math.Max(1, b.Kp * LowFactor) && kp <= b.Kp * HighFactor + 1;
    public static bool MinPwmOk(SteerBaseline b, int pwm) => Math.Abs(pwm - b.MinPwm) <= 40;
    /// <summary>The largest minimum PWM whose 1.2 times (the firmware's low PWM) is within the high PWM.</summary>
    public static int MinPwmCap(int highPwm) => Math.Max(0, highPwm) * 10 / 12;
    public static bool CpdOk(SteerBaseline b, double cpd) => Math.Abs(cpd - b.Cpd) <= b.Cpd * 0.5 + 1;
    public static bool AckermannOk(SteerBaseline b, int ackermann) => Math.Abs(ackermann - b.Ackermann) <= 50;
    public static bool WasMountWarning(double stepDeg, int nowCounts, int lastWarnCounts, double cpd)
        => Math.Abs(stepDeg) > WasMountWarnDeg || Math.Abs(nowCounts - lastWarnCounts) / Math.Max(1, cpd) > WasMountWarnDeg;
    public static bool WasOffsetOk(SteerBaseline b, int offset, double cpd)
        => Math.Abs(offset - b.WasOffset) <= 10 * Math.Max(1, cpd) && Math.Abs(offset) <= WasCalibration.MaxOffset;   // 10°, in range
    public static bool DeadZoneOk(SteerBaseline b, int headingCentiDeg) => headingCentiDeg <= Math.Max(100, 3 * b.DeadZoneHeading);
    public static bool DelayOk(SteerBaseline b, int delay) => Math.Abs(delay - b.DeadZoneDelay) <= 4;
    public static bool HoldOk(SteerBaseline b, double hold) => Factor(b.Hold, hold);
    public static bool SpeedFactorOk(SteerBaseline b, double factor) => Factor(b.SpeedFactor, factor);
    public static bool SideHillOk(SteerBaseline b, double comp) => Math.Abs(comp - b.SideHill) <= 0.5 + E;
    public static bool RollZeroOk(SteerBaseline b, double zero) => Math.Abs(zero - b.RollZero) <= 3 + E;
    public static bool AcquireOk(SteerBaseline b, double factor) => Factor(b.AcquireFactor, factor);
    public static bool IntegralOk(SteerBaseline b, double gain) => gain >= 0 && gain <= b.Integral + 0.5 + E;
    public static bool UTurnOk(SteerBaseline b, double comp) => Math.Abs(comp - b.UTurnComp) <= 0.5 + E;
    public static bool FusionOk(SteerBaseline b, double weight) => Factor(b.FusionWeight, weight);
}
