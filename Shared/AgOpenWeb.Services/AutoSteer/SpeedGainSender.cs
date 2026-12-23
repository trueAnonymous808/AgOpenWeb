// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.Services.AutoSteer;

/// <summary>
/// When the steer settings go to the module again because the speed asks for another motor gain. Whatever sends them
/// (<see cref="PgnBuilder.BuildSteerSettingsPgn"/>) takes the gain for <see cref="AutoSteerConfig.GainSpeedKmh"/>.
/// </summary>
public sealed class SpeedGainSender
{
    public const double LeastBetweenS = 2, ModuleGoneS = 3;
    private double _sentT = double.NegativeInfinity;
    private bool _moduleHere;

    /// <param name="t">s, the time now.</param>
    /// <param name="sinceModuleS">s since the module's last answer: one that comes back still has the gain it was left with.</param>
    /// <returns>True: send the steer settings now.</returns>
    public bool Due(AutoSteerConfig c, double speedKmh, double t, double sinceModuleS)
    {
        bool here = sinceModuleS < ModuleGoneS, cameBack = here && !_moduleHere;
        _moduleHere = here;
        if (c.ProportionalGainFast <= 0)
        {
            c.GainSpeedKmh = 0;   // (switching it off sends the plain one, as any change of the settings)
            return false;
        }
        if (!double.IsFinite(speedKmh)) return false;
        int slow = c.ProportionalGain, fast = c.ProportionalGainFast;
        if (cameBack)
        {
            c.GainSpeedKmh = speedKmh;
            _sentT = t;
            return true;
        }
        if (t - _sentT < LeastBetweenS || !SpeedGain.WorthSending(SpeedGain.Kp(slow, fast, speedKmh), c.GainToSend, slow, fast)) return false;
        c.GainSpeedKmh = speedKmh;
        _sentT = t;
        return true;
    }
}
