// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Sections;
using AgOpenWeb.Services.Coverage;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Section;
using AgOpenWeb.Services.Tool;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Sections on a tractor that sags, stops, backs up and wanders, with a position that shakes: what the nozzles really left
/// on the ground, told the look-ahead time early and as slow to act as that, against what should be done.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class SectionRoughGroundTests
{
    private const double Dt = 0.01, Cell = 0.1;

    internal sealed record Result(double MissedPct, double TwicePct, double GapAtLineP90, double OverLineP90, int Switches, double MapWrongPct)
    {
        public override string ToString() => FormattableString.Invariant($"missed {MissedPct:F2} %, twice {TwicePct:F2} %, at the line short {GapAtLineP90:F2} m / over {OverLineP90:F2} m, {Switches} switchings, map wrong {MapWrongPct:F2} %");
    }

    internal static Result Work(int seed, bool rough, double delay, string parts = "sag stop back wander")
    {
        var rnd = new Random(seed);
        double U(double a, double b) => a + rnd.NextDouble() * (b - a);
        double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        const int sectionsN = 4; const double width = 8, length = 120, line0 = 20, line1 = 100; const int passes = 4;
        ConfigurationStore.SetInstance(new ConfigurationStore());
        var cfg = ConfigurationStore.Instance;
        cfg.Vehicle.AntennaPivot = cfg.Vehicle.AntennaOffset = cfg.Vehicle.AntennaHeight = 0;
        cfg.Tool.Width = width; cfg.NumSections = sectionsN;
        for (int i = 0; i < sectionsN; i++) cfg.Tool.SetSectionWidth(i, width / sectionsN * 100);
        cfg.Tool.IsHeadlandSectionControl = true;
        cfg.Tool.LookAheadOnSetting = delay; cfg.Tool.LookAheadOffSetting = delay;
        var coverage = new CoverageMapService(cfg);
        coverage.SetFieldBounds(-10, passes * width + 10, -10, length + 10);
        var sections = new SectionControlService(new ToolPositionService(cfg), coverage, cfg) { TickHz = 1 / Dt };
        var poly = new BoundaryPolygon();
        foreach (var (x, y) in new[] { (-5.0, -5.0), (passes * width + 5, -5.0), (passes * width + 5, length + 5), (-5.0, length + 5) }) poly.Points.Add(new BoundaryPoint(x, y, 0));
        poly.UpdateBounds();
        var head = new List<Vec3> { new(-4, line0, 0), new(passes * width + 4, line0, 0), new(passes * width + 4, line1, 0), new(-4, line1, 0) };
        sections.SetFieldContext(new SectionFieldContext(new Models.Boundary { OuterBoundary = poly }, head, true, true));
        sections.MasterState = SectionMasterState.Auto;
        sections.SetAllAuto();

        int nx = (int)(passes * width / Cell), ny = (int)(length / Cell);
        var done = new byte[nx, ny];
        int switches = 0;
        for (int p = 0; p < passes; p++)
        {
            bool up = p % 2 == 0;
            double y = up ? 0 : length, x0 = (p + 0.5) * width, v = 2.5, h0 = up ? 0 : Math.PI, wander = 0, sag = 0, aim = 2.5, hold = 0, jx = 0, jy = 0, jh = 0, jv = 0;
            double nextStop = rough ? U(3, 25) : 1e9, stopFor = 0, backFor = 0;
            var orders = new Queue<ulong>(Enumerable.Repeat(0UL, (int)Math.Round(delay / Dt)));
            ulong lastBits = 0;
            for (double t = 0; t < 400 && y >= 0 && y <= length; t += Dt)
            {
                if (rough)
                {
                    if (parts.Contains("sag")) sag += -sag * Dt / 4 + G() * 0.35 * Math.Sqrt(Dt) * 0.7;
                    aim = 2.5 * Math.Clamp(1 + sag, 0.4, 1.4);
                    if (t > nextStop) { nextStop = t + U(10, 40); if (rnd.Next(3) == 0) backFor = parts.Contains("back") ? U(1, 4) : 0; else stopFor = parts.Contains("stop") ? U(1, 6) : 0; }
                    if (stopFor > 0) { aim = 0; stopFor -= Dt; }
                    else if (backFor > 0) { aim = -0.8; backFor -= Dt; }
                    if (parts.Contains("wander")) wander += -wander * Dt / 5 + G() * 0.03 * Math.Sqrt(Dt);
                    if ((hold += Dt) >= 0.1) { hold = 0; jx = G() * 0.012; jy = G() * 0.012; jh = G() * 0.006; jv = G() * 0.03; }   // a new fix ten times a second
                }
                v += Math.Clamp(aim - v, -1.5 * Dt, 0.8 * Dt);
                y += (up ? v : -v) * Dt;
                double x = x0 + wander;
                sections.Update(new Vec3(x + jx, y + jy, h0), h0 + jh, h0 + jh, Math.Abs(v + jv));
                ulong bits = sections.GetSectionBits64();
                switches += System.Numerics.BitOperations.PopCount(bits ^ lastBits);
                lastBits = bits;
                orders.Enqueue(bits);
                ulong open = orders.Dequeue();
                if (Math.Abs(v) < 0.02 || y < 0 || y >= length) continue;
                int iy = (int)(y / Cell);
                for (int s = 0; s < sectionsN; s++)
                {
                    if ((open & (1UL << s)) == 0) continue;
                    // (sections count from the left as it drives)
                    double a = -width / 2 + s * width / sectionsN, b = a + width / sectionsN;
                    double lo = up ? x + a : x - b, hi = up ? x + b : x - a;
                    for (int ix = Math.Max(0, (int)Math.Ceiling(lo / Cell - 0.5)); ix < nx && (ix + 0.5) * Cell < hi; ix++) done[ix, iy] |= (byte)(1 << p);
                }
            }
        }
        long missed = 0, twice = 0, all = 0, wrong = 0;
        var shorts = new List<double>(); var overs = new List<double>();
        for (int ix = 0; ix < nx; ix++)
        {
            for (int iy = (int)(line0 / Cell); iy < (int)(line1 / Cell); iy++)
            {
                all++;
                if (done[ix, iy] == 0) missed++;
                if (System.Numerics.BitOperations.PopCount(done[ix, iy]) > 1) twice++;
                if ((done[ix, iy] != 0) != coverage.IsPointCovered((ix + 0.5) * Cell, (iy + 0.5) * Cell)) wrong++;
            }
            foreach (bool top in new[] { false, true })
            {
                int l = (int)((top ? line1 : line0) / Cell), into = top ? -1 : 1, k = 0;
                while (k < 200 && done[ix, l + into * k - (top ? 1 : 0)] == 0) k++;
                shorts.Add(k * Cell);
                for (k = 0; k < 180 && done[ix, l - into * k - (top ? 0 : 1)] != 0; k++) { }
                overs.Add(k * Cell);
            }
        }
        double P90(List<double> v) => v.OrderBy(x => x).ElementAt(v.Count * 9 / 10);
        return new Result(100.0 * missed / all, 100.0 * twice / all, P90(shorts), P90(overs), switches, 100.0 * wrong / all);
    }

    /// <summary>
    /// What is reachable: on good ground nothing is missed. On rough ground a slow valve misses what lies under the boom while
    /// it opens after every stop. (Reckoning with the acceleration was tried: it made it no better, at 2 s worse.)
    /// </summary>
    [TestCase(false, 0.5, 0.05, 0.1)]
    [TestCase(false, 2, 0.1, 0.1)]
    [TestCase(true, 0.5, 0.8, 0.9)]
    [TestCase(true, 1, 2, 1.2)]
    public void What_lies_on_the_ground_is_what_should_and_what_the_map_shows(bool rough, double delay, double mostMissed, double mostWrong)
    {
        var r = Enumerable.Range(1, 3).Select(k => Work(k, rough, delay)).ToList();
        foreach (var one in r) TestContext.Out.WriteLine(one);
        Assert.Multiple(() =>
        {
            Assert.That(r.Average(x => x.MissedPct), Is.LessThan(mostMissed), "missed, %");
            Assert.That(r.Average(x => x.TwicePct), Is.LessThan(0.5), "worked twice, %");
            Assert.That(r.Average(x => x.MapWrongPct), Is.LessThan(mostWrong), "the map is not what lies there, %");
        });
    }
}
