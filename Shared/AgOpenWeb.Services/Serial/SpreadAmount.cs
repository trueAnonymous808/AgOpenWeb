// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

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

    public void Worked(double? squareMetres, double? kgHa)
    {
        if (squareMetres is null) Kg = null;
        else if (kgHa is { } rate)
        {
            double more = squareMetres.Value - (_before ?? squareMetres.Value);
            Kg = (Kg ?? 0) + (more is > 0 and <= MostAtOnce ? more / 10_000 * rate : 0);
        }
        _before = squareMetres;
    }
}
