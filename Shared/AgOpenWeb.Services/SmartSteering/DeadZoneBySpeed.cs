// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The dead zone smaller the faster (part of calm steering): how far a held angle error carries the tractor sideways grows
/// with the square of the speed, so the dead zone as set holds up to 10 km/h and shrinks with the square above it.
/// </summary>
public static class DeadZoneBySpeed
{
    public const double ReferenceKmh = 10;

    /// <summary>The share of the dead zone that holds at this speed.</summary>
    public static double Factor(double speedKmh)
    {
        double v = Math.Abs(speedKmh);
        if (v <= ReferenceKmh) return 1;
        double r = ReferenceKmh / v;
        return r * r;
    }
}
