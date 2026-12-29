// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.AutoSteer;

/// <summary>
/// The roll zero when "Invert roll" is switched. The roll is turned round first and the zero taken off after it
/// (<c>NmeaParserServiceFast.ApplyAhrsRollCalibration</c>): with the zero left as it was, a sensor mounted 1.5° askew read
/// 3° on level ground, 16 cm beside the line with the antenna 3 m high, until somebody measured the zero anew.
/// </summary>
public static class RollZeroSign
{
    /// <summary>To be called when <see cref="AhrsConfig.IsRollInvert"/> changes: level ground goes on reading 0°.</summary>
    public static void Turn(ConfigurationStore store)
    {
        var ahrs = store.Ahrs;
        ahrs.RollZero = Turned(ahrs.RollZero);
        ahrs.RollZeroTurned = ahrs.RollZeroLearnt = null;   // (found with the sign that was wrong)
        // the automatic tuning's starting values: what it may put back, and what its limits are counted from
        if (SteerBaseline.Load(store.SmartSteering.TuneBaseline) is not { } start) return;
        start.RollZero = Turned(start.RollZero);
        store.SmartSteering.TuneBaseline = start.Save();
    }

    private static double Turned(double zero) => zero == 0 ? 0 : -zero;   // (no -0 on the screen)
}
