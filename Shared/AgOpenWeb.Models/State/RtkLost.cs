// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.State;

/// <summary>The RTK fix is lost now: what the operator is told while it lasts.</summary>
/// <param name="FixQuality">What the receiver gives instead (GGA); 4: it says RTK, but on corrections too old.</param>
/// <param name="Seconds">For so long, whole seconds.</param>
/// <param name="LinkDown">The corrections stopped arriving; else the receiver lost the fix with them.</param>
/// <param name="Bridged">The RTK bridge carries the position on.</param>
/// <param name="ErrorCm">How far off the bridge may be by now.</param>
public sealed record RtkLost(int FixQuality, int Seconds, bool LinkDown, bool Bridged, int ErrorCm);
