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

        // along a slope, round a corner and on: worst and rms distance off the line on the 40 m after it (m)
        private static (double Rms, double Worst) CornerOnASlope(double slopeMs, double downBearing, double pullMs, double cornerRad, double radius, double v, bool turned, double rollError = double.NaN)
        {
            const double dead = 0.2, gain = 3, rate = 25, rad = Math.PI / 180;
            const int before = 150;
            int bend = (int)Math.Round(Math.Abs(cornerRad) * radius), after = 60;
            var line = new List<Vec2>();
            double e = 0, nn = 0, he0 = 0;
            for (int i = 0; i < before + bend + after + 40; i++)
            {
                line.Add(new Vec2(e, nn));
                double turn = i >= before && i < before + bend ? cornerRad / bend : 0;
                he0 += turn / 2;
                e += Math.Sin(he0);
                nn += Math.Cos(he0);
                he0 += turn / 2;
            }
            var lqr = new LqrSteering { WeightSteer = LqrSteering.StyleWeight(5, true, 0.4) };
            var memory = new CurveMemory();
            var sway = new SwayFilter();
            var sent = new List<double[]>();
            double Asked(double t) { for (int i = sent.Count - 1; i >= 0; i--) if (sent[i][0] <= t) return sent[i][1]; return 0; }
            double x = 0, y = 5, h = 0, wheel = 0, worst = 0, sum = 0, known = dead + 0.55 / gain;
            int at = 5, count = 0;
            for (double t = 0; at < before + bend + 45; t += 0.1)
            {
                while (at + 1 < line.Count - 1 && Ahead(line, at, x, y) >= 1) at++;
                var path = From(line, at + Math.Max(0, Math.Min(0.999, Ahead(line, at, x, y))));
                double he = Math.Atan2(line[at + 1].Easting - line[at].Easting, line[at + 1].Northing - line[at].Northing);
                double off = (x - line[at].Easting) * Math.Cos(he) - (y - line[at].Northing) * Math.Sin(he);
                if (at >= before + bend + 5) { worst = Math.Max(worst, Math.Abs(off)); sum += off * off; count++; }
                memory.Step(t, v, path);
                double way = PathAhead.StartHeading(path), head = PathAhead.Wrap(h - way);
                bool learn = Math.Abs(AdaptiveLookAhead.TightestCurvature(path, v + 3)) < SmartSteeringStep.SlideLearnCurvature;
                // (0.15 m/s of slide: a slope of 6 degrees; the roll zero a little off, the tractor rocking)
                if (!double.IsNaN(rollError)) sway.Lean(t, 40 * slopeMs * Math.Sin(downBearing - h) + rollError + 1.5 * Math.Sin(8 * t));
                double shown = sway.Apply(t, off, head, v, learn, turned ? way : double.NaN);
                int n = lqr.DelaySteps(known);
                var chain = new double[n];
                for (int i = 0; i < n; i++) chain[i] = Asked(t - (i + 1) * 0.1 + 1e-6) * rad;
                double u = lqr.Steer(shown, sway.Course(head, v), chain, v, L,
                    i => Math.Atan(L * memory.At(path, v * ((n - i) * 0.1 + CurveMemory.LagS(gain)))), 35 * rad) / rad;
                sent.Add(new[] { t, u });
                for (int i = 0; i < 10; i++)
                {
                    wheel += Math.Max(-rate, Math.Min(rate, gain * (Asked(t + i * 0.01 - dead) - wheel))) * 0.01;
                    h += v * Math.Tan(wheel * rad) / L * 0.01;
                    // (tyres slide across, not along)
                    double side = slopeMs * Math.Sin(downBearing - h) + pullMs;
                    x += (v * Math.Sin(h) + side * Math.Cos(h)) * 0.01;
                    y += (v * Math.Cos(h) - side * Math.Sin(h)) * 0.01;
                }
            }
            return (Math.Sqrt(sum / count), worst);
        }

        // the slide learnt before a corner was kept as it was: up to half a metre beside the line after it. The roll tells
        // what the slope makes of it there; what the implement pulls stays
        [TestCase(0.15, 90, 0, 90, 0.4)]
        [TestCase(0.15, 90, 0, 180, 0.3)]
        [TestCase(0.15, 45, 0, 90, 0.4)]
        [TestCase(0.15, 45, 0, 180, 0.3)]
        [TestCase(0.15, 135, 0, 90, 1.1)]
        [TestCase(0, 90, 0.1, 90, 1.1)]
        [TestCase(0, 90, 0.1, 180, 1.1)]
        [TestCase(0.15, 90, 0.05, 180, 0.6)]
        public void RoundACornerOnASlope_TheSlideTurnsWithTheLine(double slopeMs, double downDeg, double pullMs, double cornerDeg, double most)
        {
            foreach (double v in new[] { 1.4, 2.4 })
            {
                double before = CornerOnASlope(slopeMs, downDeg * Math.PI / 180, pullMs, cornerDeg * Math.PI / 180, 12, v, false).Rms;
                double now = CornerOnASlope(slopeMs, downDeg * Math.PI / 180, pullMs, cornerDeg * Math.PI / 180, 12, v, true, 0.6).Rms;
                Assert.That(now, Is.LessThan(before * most + 0.002), $"{v} m/s: {before * 100:0.0} -> {now * 100:0.0} cm");
            }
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

        // the hybrid's U-turns are Pure Pursuit's: a sensor that reads so much with the wheels straight ran them beside the turn,
        // though the hybrid had long learnt it on the line
        [TestCase(-3.3)]
        [TestCase(1)]
        [TestCase(2)]
        public void WhatTheModelsLearntOfTheSensor_HelpsTheUTurnToo(double straightReads)
        {
            foreach (double kmh in new[] { 4.0, 7 })
            {
                double right = PurePursuit(kmh / 3.6, false, radius: 6, adapt: true);
                double without = PurePursuit(kmh / 3.6, false, radius: 6, adapt: true, straightReads: straightReads);
                double with = PurePursuit(kmh / 3.6, false, radius: 6, adapt: true, straightReads: straightReads, learntOffset: -straightReads);
                TestContext.Out.WriteLine($"UTURN straight reads {straightReads}, {kmh} km/h: sensor right {right * 100:0.0}, without {without * 100:0.0}, with {with * 100:0.0} cm");
                Assert.That(with, Is.EqualTo(right).Within(0.01));
            }
        }

        [Test]
        public void TheLearntOffsetIsOnlyForWhoDoesNotTakeItItself()
        {
            Assert.That(SteerOffset.OnAngle(5, false, true, 3.3), Is.EqualTo(1.7).Within(1e-9));
            Assert.That(SteerOffset.OnAngle(5, true, true, 3.3), Is.EqualTo(5), "the model has it in its angle already");
            Assert.That(SteerOffset.OnAngle(5, false, false, 3.3), Is.EqualTo(5), "Pure Pursuit or Stanley chosen: nothing learns it, their integral does its work");
        }

        // measured on the field (Dec 2026): to the right 24 degrees at the wheels turned the tractor as 16 should, to the left
        // all of it. One U-turn compensation for both sides cannot make up for that.
        [TestCase(8.1, 7)]
        [TestCase(8.1, 5)]
        [TestCase(10, 8)]
        public void WhatTheTyresLoseToOneSide_IsMadeUpForInTheUTurn(double radius, double kmh)
        {
            const double lost = 0.7, straightReads = -2;
            var share = Learnt(lost);
            double right = PurePursuit(kmh / 3.6, false, radius: radius, adapt: true);
            double without = PurePursuit(kmh / 3.6, false, radius: radius, adapt: true, straightReads: straightReads, learntOffset: -straightReads, worthRight: lost);
            double with = PurePursuit(kmh / 3.6, false, radius: radius, adapt: true, straightReads: straightReads, learntOffset: -straightReads, worthRight: lost, share: share);
            TestContext.Out.WriteLine($"UTURN lost {lost} radius {radius}, {kmh} km/h: nothing lost {right * 100:0.0}, without {without * 100:0.0}, with {with * 100:0.0} cm");
            Assert.That(with, Is.LessThan(without * 0.5));
            Assert.That(share.ForPurePursuit(-19, 0, 1, kmh), Is.EqualTo(-19).Within(0.3), "nothing is lost to the left");
        }

        [Test]
        public void WhatTheTyresLose_IsNotMadeUpForTwice()
        {
            var share = Learnt(0.7);
            double once = share.ForPurePursuit(19, 0, 1, 7);
            Assert.That(once, Is.GreaterThan(23));
            Assert.That(share.ForPurePursuit(19 * 1.2, 0, 1.2, 7), Is.EqualTo(once).Within(1e-6), "a compensation tuned for the same loss");
            Assert.That(share.ForPurePursuit(19 * 1.5, 0, 1.5, 7), Is.EqualTo(19 * 1.5).Within(1e-6), "a bigger one still counts");
            Assert.That(share.ForPurePursuit(19 * 0.8, 0, 0.8, 7), Is.EqualTo(once * 0.8).Within(1e-6), "a smaller one too");
            Assert.That(share.ForPurePursuit(3, 3, 1, 7), Is.EqualTo(3).Within(1e-6), "what holds against a slope is not turning");
            Assert.That(new TurnShare().ForPurePursuit(19, 0, 1, 7), Is.EqualTo(19).Within(1e-3), "nothing learnt yet");
        }

        // driven in circles both ways, at every angle and speed, a tractor that loses to the right only
        private static TurnShare Learnt(double worthRight)
        {
            var share = new TurnShare();
            double t = 0;
            foreach (double v in new[] { 4 / 3.6, 10 / 3.6 })
                foreach (double wheels in new double[] { 4, 8, 13, 22, 32, -4, -8, -13, -22, -32 })
                {
                    double h = 0;
                    t += 10;
                    for (int i = 0; i < 600; i++, t += 0.1)
                    {
                        share.Learn(t, wheels, h * 180 / Math.PI, v, L, true);
                        h += v * Math.Tan(wheels * (wheels > 0 ? worthRight : 1) * Math.PI / 180) / L * 0.1;
                    }
                }
            return share;
        }

        private static double PurePursuit(double v, bool preview, double dead = 0.2, double gain = 2, double rate = 25, double radius = 15, bool adapt = false, double straightReads = 0, double learntOffset = 0,
            double worthRight = 1, TurnShare? share = null)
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
                if (share != null) u = share.ForPurePursuit(u, 0, 1, v * 3.6);
                u = Math.Max(-30, Math.Min(30, SteerOffset.OnAngle(u, false, true, learntOffset)));
                sent.Add(new[] { t, u });
                for (int i = 0; i < 10; i++)
                {
                    wheel += Math.Max(-rate, Math.Min(rate, gain * (Asked(t + i * 0.01 - dead) - wheel))) * 0.01;
                    double stand = wheel - straightReads;
                    h += v * Math.Tan((stand > 0 ? stand * worthRight : stand) * rad) / L * 0.01;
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
