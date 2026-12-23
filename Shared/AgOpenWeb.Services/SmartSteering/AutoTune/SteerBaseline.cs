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
    /// <summary>The motor gain from 12 km/h (0: one gain for all speeds).</summary>
    public int KpFast;
    /// <summary>The roll compensation's timing (s) and height factor, pit mode's rate, the sensor's linearity (1: linear).</summary>
    public double RollShift, RollGain = 1, PitRate = SmartSteeringConfig.DefaultPitRateDegS, LinMiddle = 1, LinBig = 1;

    /// <summary>
    /// What belongs to the tractor whatever is hitched to it, taken from the values now: the steer angle sensor (zero, scale,
    /// sides, linearity) and the IMU (zero, timing, height, fusion). Values kept for an implement are older: a sensor
    /// calibrated or turned since would be read wrong with them.
    /// </summary>
    public void TakeTractorsOwn(SteerBaseline now)
    {
        WasOffset = now.WasOffset;
        Cpd = now.Cpd;
        Ackermann = now.Ackermann;
        LinMiddle = now.LinMiddle;
        LinBig = now.LinBig;
        RollZero = now.RollZero;
        RollShift = now.RollShift;
        RollGain = now.RollGain;
        FusionWeight = now.FusionWeight;
    }

    private double[] All() => new[] { Kp, MinPwm, Cpd, Ackermann, WasOffset, DeadZoneHeading, DeadZoneDelay, Hold, SpeedFactor, SideHill,
        RollZero, AcquireFactor, Integral, UTurnComp, FusionWeight, KpFast,
        RollShift, RollGain, PitRate, LinMiddle, LinBig };

    public string Save() => string.Join(";", All().Select(v => v.ToString("R", CultureInfo.InvariantCulture)));

    /// <summary>From its stored line; null when there is none or it cannot be read.</summary>
    public static SteerBaseline? Load(string? line)
    {
        string[] p = (line ?? "").Split(';');
        // (15: from before the fast gain, 16: before the rough ground and linearity values; what is missing was as from new)
        if (p.Length is not (15 or 16 or 21)) return null;
        var v = new double[p.Length];
        for (int i = 0; i < p.Length; i++)
            if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !double.IsFinite(v[i]) || Math.Abs(v[i]) > 1e6) return null;
        double At(int i, double without) => i < v.Length ? v[i] : without;
        return new SteerBaseline
        {
            Kp = (int)v[0], MinPwm = (int)v[1], Cpd = v[2], Ackermann = (int)v[3], WasOffset = (int)v[4], DeadZoneHeading = (int)v[5],
            DeadZoneDelay = (int)v[6], Hold = v[7], SpeedFactor = v[8], SideHill = v[9], RollZero = v[10], AcquireFactor = v[11],
            Integral = v[12], UTurnComp = v[13], FusionWeight = v[14], KpFast = v.Length > 15 ? (int)v[15] : 0,
            RollShift = At(16, 0), RollGain = At(17, 1), PitRate = At(18, SmartSteeringConfig.DefaultPitRateDegS), LinMiddle = At(19, 1), LinBig = At(20, 1),
        };
    }

    /// <summary>The values in use.</summary>
    public static SteerBaseline From(ConfigurationStore s) => new()
    {
        Kp = s.AutoSteer.ProportionalGain,
        KpFast = s.AutoSteer.ProportionalGainFast,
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
        RollShift = s.SmartSteering.RollShiftS,
        RollGain = s.SmartSteering.RollGain,
        PitRate = s.SmartSteering.PitRateDegS,
        LinMiddle = s.SmartSteering.WasLinMiddle,
        LinBig = s.SmartSteering.WasLinBig,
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
        if (KpFast != now.KpFast) a.ProportionalGainFast = Math.Clamp(KpFast, 0, 200);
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
        var m = s.SmartSteering;   // (they keep to their ranges themselves)
        if (RollShift != now.RollShift) m.RollShiftS = RollShift;
        if (RollGain != now.RollGain) m.RollGain = RollGain;
        if (PitRate != now.PitRate) m.PitRateDegS = PitRate;
        if (LinMiddle != now.LinMiddle) m.WasLinMiddle = LinMiddle;
        if (LinBig != now.LinBig) m.WasLinBig = LinBig;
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
    public static bool KpFastOk(SteerBaseline b, int kpFast) => KpOk(b, kpFast);
    public static bool MinPwmOk(SteerBaseline b, int pwm) => Math.Abs(pwm - b.MinPwm) <= 40;
    /// <summary>The largest minimum PWM whose 1.2 times (the firmware's low PWM) is within the high PWM.</summary>
    public static int MinPwmCap(int highPwm) => Math.Max(0, highPwm) * 10 / 12;
    /// <summary>The zero step worth a change where the steering learns its own straight ahead (MPC, LQR, the hybrid): that makes
    /// up for what is left, and a smaller step was taken back and forth every few minutes, following the noise.</summary>
    public const double MinWasStepOwnOffsetDeg = 0.5;
    /// <summary>A step of the sensor's scale (counts per degree, Ackermann) worth a change: under 3 % is the measurement's noise.</summary>
    public static bool ScaleStepWorth(int now, int suggested, double least = 0.03) => suggested != now && Math.Abs(suggested - now) >= now * least;
    /// <summary>The same for the Ackermann where the lost turning is learnt side by side: it takes up what is left, and on soft
    /// ground the sides differ by so much by chance.</summary>
    public const double MinAckermannStepShareLearnt = 0.06;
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
    public static bool RollShiftOk(SteerBaseline b, double shift) => Math.Abs(shift - b.RollShift) <= 0.3 + E;
    public static bool RollGainOk(SteerBaseline b, double gain) => gain >= b.RollGain * 0.7 - E && gain <= b.RollGain * 1.3 + E;
    public static bool PitRateOk(SteerBaseline b, double rate) => Factor(b.PitRate, rate);
    /// <summary>Each linearity factor at most 0.1 from its starting value (the whole range is 0.85 to 1.18).</summary>
    public static bool LinearityOk(SteerBaseline b, double middle, double big) => Math.Abs(middle - b.LinMiddle) <= 0.1 + E && Math.Abs(big - b.LinBig) <= 0.1 + E;
    public static bool FusionOk(SteerBaseline b, double weight) => Factor(b.FusionWeight, weight);
}
