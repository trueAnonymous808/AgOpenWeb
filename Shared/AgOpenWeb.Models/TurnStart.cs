// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Models;

/// <summary>
/// A line across one end of the field where the U-turns start: straight through the two points, to the
/// boundary either way. The smaller part of the field beyond it is where the tractor turns.
/// </summary>
public sealed record TurnStart(Vec2 A, Vec2 B);
