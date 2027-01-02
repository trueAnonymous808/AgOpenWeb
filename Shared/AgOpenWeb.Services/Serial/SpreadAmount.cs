// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Serial;

/// <summary>
/// About how much an implement has spread since the field was opened: the ground worked since the last look, times the rate of the
/// moment. No scale: as good as the rate the terminal says. Ground that comes all at once is not worked now: it is yesterday's, from
/// the disk.
/// </summary>
internal sealed class SpreadAmount
{
    private const double MostAtOnce = 500;   // m² between two looks (0.1 s)
    private double? _before;

    /// <summary>In kg; null: no field is open, or no rate was ever said.</summary>
    public double? Kg { get; private set; }

    /// <summary>What the operator said is in the hopper, less what was spread since, in kg. Null: nothing was said.</summary>
    public double? Left { get; private set; }
    /// <summary>As much as there was after that filling.</summary>
    public double Full { get; private set; }

    public void Fill(double? kg, double? full)
    {
        Left = kg;
        Full = Math.Max(kg ?? 0, full ?? 0);
    }

    public void Worked(double? squareMetres, double? kgHa)
    {
        if (squareMetres is null) Kg = null;
        else if (kgHa is { } rate)
        {
            double more = squareMetres.Value - (_before ?? squareMetres.Value);
            double spread = more is > 0 and <= MostAtOnce ? more / 10_000 * rate : 0;
            Kg = (Kg ?? 0) + spread;
            if (Left is { } left) Left = Math.Max(0, left - spread);
        }
        _before = squareMetres;
    }
}
