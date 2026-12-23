// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Tool;
using TrackModel = AgOpenWeb.Models.Track.Track;
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

[TestFixture]
public class TrailedImplementTests
{
    // where the working point runs when the rear axle goes round on a circle: pulled along step by step until it settles
    private static double WorkingRadius(double r, double hitch, double tank, double tool, double work)
    {
        double tankE = r, tankN = -hitch - tank, wheelsE = r, wheelsN = -hitch - tank - tool, workR = 0;
        for (double a = 0; a < 12 * Math.PI; a += 0.0005)
        {
            double hitchE = r * Math.Cos(a) + hitch * Math.Sin(a), hitchN = r * Math.Sin(a) - hitch * Math.Cos(a);
            if (tank > 0) Pull(hitchE, hitchN, ref tankE, ref tankN, tank);
            else (tankE, tankN) = (hitchE, hitchN);
            Pull(tankE, tankN, ref wheelsE, ref wheelsN, tool);
            double e = wheelsE + (wheelsE - tankE) / tool * work, n = wheelsN + (wheelsN - tankN) / tool * work;
            workR = Math.Sqrt(e * e + n * n);
        }
        return workR;
    }

    private static void Pull(double toE, double toN, ref double e, ref double n, double length)
    {
        double de = toE - e, dn = toN - n, d = Math.Sqrt(de * de + dn * dn);
        (e, n) = (toE - de / d * length, toN - dn / d * length);
    }

    [TestCase(30.0, 1.0, 0.0, 6.0, 0.0)]
    [TestCase(15.0, 1.2, 0.0, 4.0, 1.0)]
    [TestCase(40.0, 1.0, 3.0, 5.0, 1.0)]   // a cart between
    public void The_implement_runs_on_the_lines_radius(double line, double hitch, double tank, double tool, double work)
    {
        double shift = TrailedImplement.CurveShiftM(1 / line, TrailedImplement.RadiusTerm(hitch, tank, tool, work));
        Assert.That(shift, Is.GreaterThan(0), "outward: left in a right turn");
        Assert.That(WorkingRadius(line + shift, hitch, tank, tool, work), Is.EqualTo(line).Within(0.02));
        Assert.That(WorkingRadius(line, hitch, tank, tool, work), Is.LessThan(line - 0.1), "without it, it cuts inside");
    }

    [Test]
    public void The_shift_has_its_sides_and_its_limits()
    {
        double k = TrailedImplement.RadiusTerm(1, 0, 6, 0);
        Assert.That(TrailedImplement.CurveShiftM(-1 / 30.0, k), Is.EqualTo(-TrailedImplement.CurveShiftM(1 / 30.0, k)).Within(1e-12));
        Assert.That(TrailedImplement.CurveShiftM(0, k), Is.Zero);
        Assert.That(TrailedImplement.CurveShiftM(double.NaN, k), Is.Zero);
        Assert.That(TrailedImplement.CurveShiftM(2, k), Is.EqualTo(TrailedImplement.MaxShiftM));
        Assert.That(TrailedImplement.SlopeShiftM(4, 5), Is.EqualTo(0.20).Within(1e-12));
        Assert.That(TrailedImplement.SlopeShiftM(-3, 5), Is.EqualTo(-0.15).Within(1e-12));
        Assert.That(TrailedImplement.SlopeShiftM(4, 0), Is.Zero, "not measured");
        Assert.That(TrailedImplement.SlopeShiftM(88888, 5), Is.Zero, "no roll");
    }

    private static TrackModel Circle(double radius, bool closed)
    {
        var p = new List<Vec3>();
        for (int i = 0; i < 100; i++)
        {
            double a = i * 2 * Math.PI / 100;
            p.Add(new Vec3(radius - radius * Math.Cos(a), radius * Math.Sin(a), a));   // to the right
        }
        return new TrackModel { Name = "circle", Type = AgOpenWeb.Models.Track.TrackType.Curve, Points = p, IsClosed = closed };
    }

    [Test]
    public void The_curvature_is_the_lines_in_the_driving_direction()
    {
        var c = Circle(25, closed: true);
        Assert.That(TrailedImplement.MeanCurvature(c, 50, true, 8, 4), Is.EqualTo(1 / 25.0).Within(0.001));
        Assert.That(TrailedImplement.MeanCurvature(c, 50, false, 8, 4), Is.EqualTo(-1 / 25.0).Within(0.001));
        Assert.That(TrailedImplement.MeanCurvature(c, 1, true, 8, 4), Is.EqualTo(1 / 25.0).Within(0.001), "over the seam");
        Assert.That(TrailedImplement.MeanCurvature(Circle(25, closed: false), 0, true, 8, 0.1), Is.Zero, "nothing behind");
    }

    [Test]
    public void It_eases_in_and_out_and_a_mounted_tool_is_left_alone()
    {
        var vehicle = new VehicleConfig { HitchLength = 1 };
        var tool = new ToolConfig { TrailingHitchLength = 6, TrailingToolToPivotLength = 0 };
        tool.SetToolType("trailing");
        var s = new TrailedImplement();
        double before = 0;
        for (int i = 1; i <= 50; i++)
        {
            s.LookAtLine(Circle(20, true), 50, true, vehicle, tool, 2);
            double now = s.Shift(i * 0.1, true, tool, 0);
            Assert.That(Math.Abs(now - before), Is.LessThanOrEqualTo(0.05 + 1e-9));
            before = now;
            s.End(i * 0.1);
        }
        Assert.That(before, Is.EqualTo(TrailedImplement.CurveShiftM(1 / 20.0, 35)).Within(0.02));
        for (int i = 51; i <= 100; i++) s.End(i * 0.1);
        Assert.That(s.ShiftM, Is.Zero);
        tool.SetToolType("rear");
        s.LookAtLine(Circle(20, true), 50, true, vehicle, tool, 2);
        for (int i = 101; i <= 120; i++) Assert.That(s.Shift(i * 0.1, true, tool, 5), Is.Zero);
    }
}
