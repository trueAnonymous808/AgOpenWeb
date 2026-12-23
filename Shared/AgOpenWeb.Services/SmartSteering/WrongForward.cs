// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The front taken the wrong way round (single antenna): the first move after the start was backwards and not seen as
/// such. From then on every drive forwards looks like reversing. Nobody reverses a tractor that fast for that long
/// (of 301 measured reversings none held 8 km/h for 5 s), so a "reverse" held above the limit proves it. Pure logic.
/// </summary>
public sealed class WrongForward
{
    public const double LimitKmh = 12;
    public const double HeldS = 4;
    public const double FieldKmh = 9;      // at work: slower, but far longer than anyone reverses so
    public const double FieldHeldS = 15;

    private double _fastS, _fieldS, _lastT = double.NaN;

    public void Reset()
    {
        _fastS = _fieldS = 0;
        _lastT = double.NaN;
    }

    /// <summary>One fix. True once: the front is the other way.</summary>
    public bool Step(double t, bool reverse, double speedKmh)
    {
        // a gap in the fixes says nothing about what happened in it
        double dt = t - _lastT;
        _lastT = t;
        bool goesOn = dt >= 0 && dt <= 1;   // (false on the first fix too)
        _fastS = reverse && speedKmh >= LimitKmh && goesOn ? _fastS + dt : 0;
        _fieldS = reverse && speedKmh >= FieldKmh && goesOn ? _fieldS + dt : 0;
        if (_fastS < HeldS && _fieldS < FieldHeldS) return false;
        Reset();
        return true;
    }
}
