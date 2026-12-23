// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Tool;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// A trailed implement kept on the line without a GPS on it: the tractor is steered so that the implement, not the tractor,
/// runs on the line.
///
/// Curves: a trailed implement cuts inside. On an arc the rear axle turns about a point on its line, so the hitch (h behind the
/// axle) runs on sqrt(R² + h²); a trailer whose axle is L behind its hitch runs on sqrt(R_hitch² - L²), and a point d along its
/// middle from its axle on sqrt(R_axle² + d²); with a cart between, the same once more. For the working point to run on the
/// line's radius the tractor has to drive R = sqrt(R_line² + K), K = L_tank² + L_tool² - h² - d². Worked out from the line's
/// curvature where the implement is: nothing to learn.
///
/// Slopes: the implement slides downhill by an amount only a measurement tells; the operator measures it once on a known slope
/// (cm per degree of roll, kept with the tool) and the tractor runs that much uphill.
/// </summary>
public sealed class TrailedImplement
{
    public const double MaxShiftM = 2.0;     // never more beside the line than this (a sharp corner of the line)
    public const double ShiftRateMs = 0.5;   // how fast the shift may change (m/s): no jerk at the start of a curve

    private double _lastT = double.NaN, _curveM;
    private bool _asked;

    /// <summary>How far the position the guidance sees is moved now (m, + right): the tractor runs that much left of the line.</summary>
    public double ShiftM { get; private set; }

    /// <summary>One fix on the line, before the guidance. <paramref name="on"/>: switched on, driving forwards.</summary>
    public double Shift(double t, bool on, ToolConfig tool, double rollDeg)
    {
        _asked = true;
        bool holding = on && !RigGeometry.IsRigid(RigGeometry.Mount(tool));
        return Ease(t, holding ? _curveM + SlopeShiftM(rollDeg, tool.SlopeSlideCmPerDeg) : 0);
    }

    /// <summary>After the guidance: what the line does where the implement is, for the next fix.</summary>
    /// <param name="at">The index of the line's point nearest the tractor.</param>
    public void LookAtLine(Models.Track.Track line, int at, bool sameWay, VehicleConfig vehicle, ToolConfig tool, double speedMs)
    {
        double hitch = Math.Abs(vehicle.HitchLength);
        double tank = RigGeometry.Mount(tool) == ToolMount.TBT ? Math.Abs(tool.TankTrailingHitchLength) : 0;
        double trailing = Math.Abs(tool.TrailingHitchLength), work = Math.Abs(tool.TrailingToolToPivotLength);
        _curveM = line.IsABLine ? 0 : CurveShiftM(
            MeanCurvature(line, at, sameWay, hitch + tank + trailing + work, 2 + speedMs * 0.5), RadiusTerm(hitch, tank, trailing, work));
    }

    /// <summary>The end of the fix: no line was followed, the shift eases out.</summary>
    public void End(double t)
    {
        if (!_asked)
        {
            _curveM = 0;
            Ease(t, 0);
        }
        _asked = false;
    }

    private double Ease(double t, double target)
    {
        double dt = double.IsNaN(_lastT) ? 0 : Math.Clamp(t - _lastT, 0, 0.5);
        _lastT = t;
        double step = ShiftRateMs * dt;
        return ShiftM += Math.Clamp(target - ShiftM, -step, step);
    }

    /// <summary>K of the formula above (m²).</summary>
    public static double RadiusTerm(double hitchM, double tankM, double toolM, double workFromAxleM) =>
        tankM * tankM + toolM * toolM - hitchM * hitchM - workFromAxleM * workFromAxleM;

    /// <summary>How far the tractor runs beside the line for its curvature (1/m, + turning right); + to the left of it.</summary>
    public static double CurveShiftM(double curvature, double radiusTerm)
    {
        double k = Math.Abs(curvature);
        if (!(k >= 1e-4)) return 0;   // straighter than a 10 km radius
        double line = 1 / k;
        double outward = Math.Clamp(Math.Sqrt(Math.Max(0, line * line + radiusTerm)) - line, -MaxShiftM, MaxShiftM);
        return curvature > 0 ? outward : -outward;
    }

    /// <summary>Uphill for the slide measured: roll + is the right side down, so the tractor runs to the left (+).</summary>
    public static double SlopeShiftM(double rollDeg, double cmPerDeg) =>
        !(Math.Abs(rollDeg) <= 25) || !(cmPerDeg > 0) ? 0 : Math.Clamp(rollDeg * cmPerDeg / 100, -MaxShiftM, MaxShiftM);

    /// <summary>The line's mean curvature (1/m, + turning right in the driving direction) from <paramref name="behindM"/> behind a
    /// point of it to <paramref name="aheadM"/> ahead. A closed line goes on over its seam.</summary>
    public static double MeanCurvature(Models.Track.Track line, int at, bool sameWay, double behindM, double aheadM)
    {
        var p = line.Points;
        int n = p.Count, way = sameWay ? 1 : -1;
        if (n < 3 || at < 0 || at >= n) return 0;
        int Next(int i, int step)
        {
            int j = i + step;
            return j >= 0 && j < n ? j : line.IsClosed ? (j + n) % n : -1;
        }
        int from = at;
        double gone = 0;
        for (int k = 0; k < n && gone < behindM; k++)
        {
            int j = Next(from, -way);
            if (j < 0) break;
            gone += Length(p[j], p[from]);
            from = j;
        }
        // the heading turned over the stretch by its length, from the first piece's middle to the last one's
        double left = gone + aheadM, turned = 0, length = 0, first = 0, last = 0, heading = 0;
        bool begun = false;
        for (int i = from, k = 0; k < n && left > 0; k++)
        {
            int j = Next(i, way);
            if (j < 0) break;
            double len = Length(p[i], p[j]);
            left -= len;
            if (len > 0.01)   // (on top of each other: no direction in it)
            {
                double h = Math.Atan2(p[j].Easting - p[i].Easting, p[j].Northing - p[i].Northing);
                if (begun) turned += Math.IEEERemainder(h - heading, 2 * Math.PI);
                else first = len;
                begun = true;
                heading = h;
                last = len;
                length += len;
            }
            i = j;
        }
        double span = length - 0.5 * (first + last);
        return span > 0.5 ? turned / span : 0;
    }

    private static double Length(Vec3 a, Vec3 b) =>
        Math.Sqrt((b.Easting - a.Easting) * (b.Easting - a.Easting) + (b.Northing - a.Northing) * (b.Northing - a.Northing));
}
