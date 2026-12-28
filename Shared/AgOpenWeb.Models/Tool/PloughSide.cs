// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Models.Tool;

/// <summary>
/// Which way a reversible plough is turned: over when the tractor drives against A to B. It goes by the tractor's own heading, also in
/// a turn, where the operator turns it over: its sections are on the new side before the next pass begins. With no line A to B is the
/// way first driven, and follows the bends of the work.
/// </summary>
public sealed class PloughSide
{
    // (turned over 10 degrees past square to the line, so that standing square to it does not turn it to and fro)
    private const double Past = 0.17, Along = 0.8, FollowsPerM = 0.02;
    private double _ab = double.NaN;
    private bool _over;

    /// <param name="reversible">The implement is a reversible plough; false: never turned over.</param>
    /// <param name="line">The heading from A to B of the line at the tractor, radians, or null with none.</param>
    /// <param name="heading">Where the tractor points, radians.</param>
    /// <param name="drivenM">How far it has gone since the last step, m.</param>
    public bool Step(bool reversible, double? line, double heading, double drivenM)
    {
        if (!reversible || !double.IsFinite(heading))
        {
            if (!reversible) (_ab, _over) = (double.NaN, false);
            return _over;
        }
        if (line is { } ab) _ab = ab;
        else if (double.IsNaN(_ab)) _ab = heading;
        double with = Math.Cos(heading - _ab);
        if (_over ? with > Past : with < -Past) _over = !_over;
        if (line == null && Math.Abs(with) > Along)
            _ab += Math.IEEERemainder(heading + (_over ? Math.PI : 0) - _ab, 2 * Math.PI) * Math.Min(1, Math.Abs(drivenM) * FollowsPerM);
        return _over;
    }
}
