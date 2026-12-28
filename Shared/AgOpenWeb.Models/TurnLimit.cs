// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models;

/// <summary>
/// The edge of the land at one end of the field as the operator marked it for the U-turns: straight through the two
/// points, to the boundary either way, the smaller part of the field beyond it. The turns keep to it as to the field's
/// boundary.
/// </summary>
/// <param name="Distance">How far inside the line the turns at it stay (m), negative: how far over it they may go. Null: as
/// far as from the field's boundary (<see cref="Configuration.GuidanceConfig.UTurnDistanceFromBoundary"/>).</param>
public sealed record TurnLimit(Vec2 A, Vec2 B, double? Distance = null)
{
    /// <summary>A line's own distance within what may be set (<see cref="Configuration.SettingRules"/>, as the general one); null for no number.</summary>
    public static double? Kept(double distance) =>
        double.IsFinite(distance) ? Math.Clamp(distance, -Configuration.GuidanceConfig.MostUTurnOverBoundary, MostInside) : null;
    public const double MostInside = 100;
}
