// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Guidance;
using AgOpenWeb.Models.Tool;
using AgOpenWeb.Models.YouTurn;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>The way of the implement's two ends along the planned U-turn, and whether some of it leaves the field.</summary>
public sealed record TurnPreview(IReadOnlyList<Vec3> Left, IReadOnlyList<Vec3> Right, bool LeavesField)
{
    /// <summary>What an end may be over the boundary before the turn shows red, m.</summary>
    public const double Tolerance = 0.10;

    /// <summary>Null when it is switched off, there is no turn, or it is a K-turn (its reversing is not in the path).</summary>
    /// <param name="turnedOver">A reversible plough is turned over as the turn begins (the pass is driven against A to B).</param>
    public static TurnPreview? Of(IReadOnlyList<Vec3>? turn, ConfigurationStore config, Boundary? boundary, bool turnedOver = false)
    {
        if (!config.Guidance.UTurnPreview || config.Guidance.UTurnStyle == (int)YouTurnType.KStyle || turn is not { Count: >= 3 }) return null;
        double width = config.ActualToolWidth;
        if (!(width > 0)) return null;
        double along = Math.Atan2(turn[1].Easting - turn[0].Easting, turn[1].Northing - turn[0].Northing) + (turnedOver ? Math.PI : 0);
        var swept = ImplementSweptPath.Compute(turn, RigGeometry.Geometry(config.Vehicle, config.Tool, width, along));
        bool leaves = boundary?.OuterBoundary is { IsValid: true } outer
            && TurnClearance.Evaluate(swept, outer.Points.Select(p => new Vec2(p.Easting, p.Northing)).ToList(), TurnClearance.KeepSide.Inside, 0).MaxIntrusion > Tolerance;
        return new TurnPreview(swept.LeftEdge, swept.RightEdge, leaves);
    }
}
