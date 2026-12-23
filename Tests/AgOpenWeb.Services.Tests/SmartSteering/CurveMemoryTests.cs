// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;
using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class CurveMemoryTests
    {
        private const double L = 2.8;

        // straight north, then a bend to the right from bendAtM on, a point a metre
        private static List<Vec2> Bend(double bendAtM, double radiusM, int count = 120)
        {
            var line = new List<Vec2>();
            double e = 0, n = 0, h = 0;
            for (int i = 0; i < count; i++)
            {
                line.Add(new Vec2(e, n));
                double turn = i >= bendAtM ? 1 / radiusM : 0;
                h += turn / 2;
                e += Math.Sin(h);
                n += Math.Cos(h);
                h += turn / 2;
            }
            return line;
        }

        // the path as the program builds it: the closest point first, then the curve's points in front of it
        private static List<Vec2> From(List<Vec2> line, double alongM)
        {
            int i = (int)Math.Floor(alongM);
            double f = alongM - i;
            var path = new List<Vec2> { new Vec2(line[i].Easting + (line[i + 1].Easting - line[i].Easting) * f, line[i].Northing + (line[i + 1].Northing - line[i].Northing) * f) };
            for (int k = i + 1; k < line.Count; k++) path.Add(line[k]);
            PathAhead.DropPointAtStart(path);
            return path;
        }

        [Test]
        public void TheBendBesideTheTractorIsTheOneItSawAhead()
        {
            const double radius = 20, v = 1.5;
            var line = Bend(30, radius);
            var memory = new CurveMemory();
            double early = double.NaN, inside = double.NaN;
            for (int k = 0; k < 400; k++)
            {
                double along = 10 + k * v * 0.1;
                if (along > 45) break;
                var path = From(line, along);
                memory.Step(k * 0.1, v, path);
                if (Math.Abs(along - 28) < 0.08) early = memory.At(path, 0);   // the bend begins in two metres
                if (Math.Abs(along - 40) < 0.08) inside = memory.At(path, 0);
            }
            Assert.That(early, Is.EqualTo(0).Within(0.15 / radius));
            Assert.That(inside, Is.EqualTo(1 / radius).Within(0.1 / radius));
        }

        [TestCase(5.0, 0.1)]   // the path begins five metres to the side: another line
        [TestCase(0.0, 3.0)]   // three seconds without steering
        public void AnotherLineOrAPauseForgetsTheCurve(double sideM, double pauseS)
        {
            var bend = From(Bend(0, 20), 5);
            var straight = new List<Vec2> { new Vec2(bend[0].Easting + sideM, bend[0].Northing), new Vec2(bend[0].Easting + sideM + Math.Sin(0.25) * 60, bend[0].Northing + Math.Cos(0.25) * 60) };
            var memory = new CurveMemory();
            memory.Step(10, 1.5, bend);
            Assert.That(memory.At(bend, 0), Is.GreaterThan(0.04));
            memory.Step(10 + pauseS, 1.5, straight);
            Assert.That(memory.At(straight, 0), Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void TheHeadingBesideACurveDoesNotJumpAtItsPoints()
        {
            const double radius = 60;
            var line = Bend(0, radius);
            double last = double.NaN;
            for (double along = 10; along < 30; along += 0.05)
            {
                double heading = PathAhead.StartHeading(From(line, along));
                Assert.That(heading, Is.EqualTo(along / radius).Within(0.002), "at " + along);   // 0.1 degree
                if (!double.IsNaN(last)) Assert.That(Math.Abs(heading - last), Is.LessThan(0.003), "at " + along);
                last = heading;
            }
        }

        [Test]
        public void ACornerIsNoBend()
        {
            var path = new List<Vec2> { new Vec2(0, 0), new Vec2(0, 1), new Vec2(1, 1) };
            Assert.That(PathAhead.StartHeading(path), Is.EqualTo(0).Within(1e-9));
        }

        [TestCase(1.0)]    // the closest point on the curve's own point
        [TestCase(1.02)]   // just past it: the first stretch would point backwards
        public void APointAtTheTractorIsLeftOut(double startN)
        {
            var path = new List<Vec2> { new Vec2(0, startN), new Vec2(0, 1), new Vec2(0, 2), new Vec2(0, 3) };
            PathAhead.DropPointAtStart(path);
            Assert.That(path.Count, Is.EqualTo(3));
            Assert.That(PathAhead.StartHeading(path), Is.EqualTo(0).Within(1e-9));
        }

        [Test]
        public void TheLastTwoPointsStay()
        {
            var path = new List<Vec2> { new Vec2(0, 1), new Vec2(0, 1) };
            PathAhead.DropPointAtStart(path);
            Assert.That(path.Count, Is.EqualTo(2));
        }

        // LQR alone along bends of 15 m radius at walking speed: it turned in two metres early and went 18 cm off
        [TestCase(1.4)]
        [TestCase(3.3)]
        public void TheLqrDoesNotTurnInEarly(double v)
        {
            const double dead = 0.2, gain = 3, rate = 25, rad = Math.PI / 180;
            var line = Bend(30, 15, 75);
            var lqr = new LqrSteering();
            var memory = new CurveMemory();
            var sent = new List<double[]>();
            double Asked(double t) { for (int i = sent.Count - 1; i >= 0; i--) if (sent[i][0] <= t) return sent[i][1]; return 0; }
            double x = 0, y = 5, h = 0, wheel = 0, worst = 0, known = dead + 0.55 / gain;
            int at = 5;
            for (double t = 0; at < 60; t += 0.1)
            {
                while (at + 1 < line.Count - 1 && Ahead(line, at, x, y) >= 1) at++;
                var path = From(line, at + Math.Max(0, Math.Min(0.999, Ahead(line, at, x, y))));
                double he = Math.Atan2(line[at + 1].Easting - line[at].Easting, line[at + 1].Northing - line[at].Northing);
                double off = (x - line[at].Easting) * Math.Cos(he) - (y - line[at].Northing) * Math.Sin(he);
                worst = Math.Max(worst, Math.Abs(off));
                memory.Step(t, v, path);
                int n = lqr.DelaySteps(known);
                var chain = new double[n];
                for (int i = 0; i < n; i++) chain[i] = Asked(t - (i + 1) * 0.1 + 1e-6) * rad;
                double u = lqr.Steer(off, PathAhead.Wrap(h - PathAhead.StartHeading(path)), chain, v, L,
                    i => Math.Atan(L * memory.At(path, v * ((n - i) * 0.1 + CurveMemory.LagS(gain)))), 35 * rad) / rad;
                sent.Add(new[] { t, u });
                for (int i = 0; i < 10; i++)
                {
                    wheel += Math.Max(-rate, Math.Min(rate, gain * (Asked(t + i * 0.01 - dead) - wheel))) * 0.01;
                    h += v * Math.Tan(wheel * rad) / L * 0.01;
                    x += v * Math.Sin(h) * 0.01;
                    y += v * Math.Cos(h) * 0.01;
                }
            }
            Assert.That(worst, Is.LessThan(0.10));
        }

        // pure pursuit into a bend of 15 m radius: the preview must bring it closer, not further off
        [TestCase(2.2)]
        [TestCase(3.3)]
        [TestCase(5.0)]
        public void TheCurvePreviewHelpsPurePursuit(double v)
        {
            double without = PurePursuit(v, false), with = PurePursuit(v, true);
            Assert.That(with, Is.LessThan(without * 0.8), $"{without * 100:0.0} -> {with * 100:0.0} cm");
        }

        // as the program steers (the adaptive look-ahead), from a quick motor to a slow one that eases onto the angle
        [Test]
        public void TheCurvePreviewIsNowhereAHarm()
        {
            double sumWithout = 0, sumWith = 0;
            foreach (var g in new[] { (0.15, 4.0, 30.0), (0.2, 2.0, 14.0), (0.3, 2.5, 20.0), (0.3, 1.5, 10.0) })
                foreach (double radius in new[] { 8.0, 12, 15, 20, 35, 60 })
                    foreach (double kmh in new[] { 5.0, 8, 12, 18 })
                    {
                        double without = PurePursuit(kmh / 3.6, false, g.Item1, g.Item2, g.Item3, radius, true), with = PurePursuit(kmh / 3.6, true, g.Item1, g.Item2, g.Item3, radius, true);
                        Assert.That(with, Is.LessThan(without * 1.1 + 0.002), g + ", radius " + radius + " m, " + kmh + " km/h");
                        sumWithout += Math.Log(without);
                        sumWith += Math.Log(with);
                    }
            Assert.That(Math.Exp((sumWith - sumWithout) / 96), Is.LessThan(0.7), "the usual distance off the line, with against without");
        }

        private static double PurePursuit(double v, bool preview, double dead = 0.2, double gain = 2, double rate = 25, double radius = 15, bool adapt = false)
        {
            const double rad = Math.PI / 180;
            var look = new AdaptiveLookAhead();
            var line = Bend(30, radius, 75);
            var memory = new CurveMemory();
            var sent = new List<double[]>();
            double Asked(double t) { for (int i = sent.Count - 1; i >= 0; i--) if (sent[i][0] <= t) return sent[i][1]; return 0; }
            double x = 0, y = 5, h = 0, wheel = 0, sum = 0;
            int at = 5, count = 0;
            for (double t = 0; at < 60; t += 0.1)
            {
                while (at + 1 < line.Count - 1 && Ahead(line, at, x, y) >= 1) at++;
                var path = From(line, at + Math.Max(0, Math.Min(0.999, Ahead(line, at, x, y))));
                double he = Math.Atan2(line[at + 1].Easting - line[at].Easting, line[at + 1].Northing - line[at].Northing);
                double off = (x - line[at].Easting) * Math.Cos(he) - (y - line[at].Northing) * Math.Sin(he);
                sum += off * off;
                count++;
                memory.Step(t, v, path);
                double goalM = 2 + v, answerS = dead + 0.55 / gain;
                if (adapt)
                {
                    double plain = v * 3.6 * 0.05 * 1.5 * 3 + 3;
                    goalM = look.Adapt(t, plain, v, answerS, AdaptiveLookAhead.TightestCurvature(path, plain + v * answerS), off, t > 1);
                }
                Vec2 goal = PathAhead.PointAt(path, goalM);
                double dx = goal.Easting - x, dy = goal.Northing - y;
                double u = Math.Atan(2 * L * (dx * Math.Cos(h) - dy * Math.Sin(h)) / (dx * dx + dy * dy)) / rad;
                if (preview) u += PathAhead.CurvePreviewDeg(path, memory, goalM, v, answerS, CurveMemory.LagS(gain), L, rate);
                sent.Add(new[] { t, u });
                for (int i = 0; i < 10; i++)
                {
                    wheel += Math.Max(-rate, Math.Min(rate, gain * (Asked(t + i * 0.01 - dead) - wheel))) * 0.01;
                    h += v * Math.Tan(wheel * rad) / L * 0.01;
                    x += v * Math.Sin(h) * 0.01;
                    y += v * Math.Cos(h) * 0.01;
                }
            }
            return Math.Sqrt(sum / count);
        }

        private static double Ahead(List<Vec2> line, int i, double x, double y)
        {
            double de = line[i + 1].Easting - line[i].Easting, dn = line[i + 1].Northing - line[i].Northing;
            return ((x - line[i].Easting) * de + (y - line[i].Northing) * dn) / (de * de + dn * dn);
        }

        [TestCase(double.NaN, 0.15)]
        [TestCase(0, 0.15)]
        [TestCase(3, 0.15)]
        [TestCase(0.5, 0.35)]
        public void TheWheelsLag(double answerPerS, double expected)
        {
            Assert.That(CurveMemory.LagS(answerPerS), Is.EqualTo(expected).Within(1e-9));
        }
    }
}
