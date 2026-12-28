// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.YouTurn;

/// <summary>
/// The passes at the two ends of a U-turn, beyond its path: <paramref name="Before"/> back from where it begins,
/// <paramref name="After"/> on from where it ends, the nearest point first, a point every <see cref="ApartM"/>. Null: not known,
/// the pass is taken for straight there. (On a curve of 50 m it is 40 cm beside its tangent after 6 m.)
/// </summary>
public readonly record struct TurnEnds(IReadOnlyList<Vec3>? Before, IReadOnlyList<Vec3>? After)
{
    public const double ApartM = 0.5;
}
