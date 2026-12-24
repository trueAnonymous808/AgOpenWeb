// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using NUnit.Framework;
using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class SwayFilterTests
    {
        private const double Dt = 0.1;

        private static SwayFilter Slid(double slideMs, out double t, out double x)
        {
            var f = new SwayFilter();
            t = x = 0;
            for (int i = 0; i < 600; i++, t += Dt) { f.Apply(t, x, -0.02, 2, true); x += (2 * Math.Sin(-0.02) + slideMs) * Dt; if (Math.Abs(x) > 1) x = 0; }
            return f;
        }

        [Test]
        public void ASteadySlideIsLearnt_AndIsInTheCourse()
        {
            var f = Slid(0.04, out _, out _);   // held on the line by a heading of 0.02 rad against it
            Assert.That(f.SlideMs, Is.EqualTo(0.04).Within(0.005));
            Assert.That(f.Course(-0.02, 2), Is.EqualTo(0).Within(0.003));
        }

        [Test]
        public void AnotherLineAndABreakAreTakenAtOnce_AndOnlyALongBreakForgetsTheSlide()
        {
            var f = Slid(0.04, out double t, out double x);
            Assert.That(f.Apply(t, x + 3, 0, 2, true), Is.EqualTo(x + 3), "another line at once, not eased over to");
            Assert.That(f.SlideMs, Is.EqualTo(0.04).Within(0.005), "the line beside it lies on the same slope");

            f = Slid(0.04, out t, out x);
            Assert.That(f.Apply(t + 2, x + 0.1, 0, 2, true), Is.EqualTo(x + 0.1));
            Assert.That(f.SlideMs, Is.EqualTo(0.04).Within(0.005));
            Assert.That(f.Apply(t + 10, x + 0.1, 0, 2, true), Is.EqualTo(x + 0.1));
            Assert.That(f.SlideMs, Is.EqualTo(0));

            f = Slid(0.04, out t, out x);
            Assert.That(f.Apply(t, double.NaN, 0, 2, true), Is.NaN);
            Assert.That(f.Apply(t + Dt, 0.05, 0, 2, true), Is.EqualTo(0.05), "the bad one leaves nothing behind");
        }

        // learnt northwards leaning so far, a U-turn of 20 seconds, back southwards leaning so far
        [TestCase(6, -6, -0.04)]      // a slope: it pulls to the other side of the line now
        [TestCase(6, -3, -0.02)]      // less steep there
        [TestCase(0.5, -0.5, 0.04)]   // level ground: the implement pulls to the same side as before
        [TestCase(double.NaN, double.NaN, 0)]   // no roll: learnt anew
        public void AfterAUTurn_TheSlideIsWhatTheRollSays(double before, double after, double slide)
        {
            var f = new SwayFilter();
            double t = 0, x = 0;
            for (int i = 0; i < 600; i++, t += Dt)
            {
                f.Lean(t, before);
                f.Apply(t, x, -0.02, 2, true, 0);
                x += (2 * Math.Sin(-0.02) + 0.04) * Dt;
            }
            for (int i = 0; i < 200; i++, t += Dt) f.Lean(t, after);
            Assert.That(f.Apply(t, 0.3, 0, 2, true, Math.PI), Is.EqualTo(0.3));
            Assert.That(f.SlideMs, Is.EqualTo(slide).Within(0.005));
            f.Lean(t + 200, after);
            f.Apply(t + 200, 0, 0, 2, true, Math.PI);
            Assert.That(f.SlideMs, Is.EqualTo(0), "minutes later it may be another field");
        }

        // steps of the fix, lost fixes, bad numbers, stops, other lines, in any order: always a sound answer near the measured one
        [Test]
        public void WhateverComesIn_TheAnswerIsSound()
        {
            for (int seed = 1; seed <= 300; seed++)
            {
                var d = new Random(seed);
                var f = new SwayFilter();
                double t = 0, x = 0, h = 0, v = 2, step = 0;
                for (int i = 0; i < 4000; i++)
                {
                    int e = d.Next(400);
                    t += e == 0 ? 5 : e == 1 ? 0 : e == 2 ? -1 : 0.05 + 0.1 * d.NextDouble();
                    if (e == 3) step = (d.NextDouble() - 0.5) * 0.6;
                    if (e == 4) x += (d.NextDouble() - 0.5) * 10;
                    if (e == 5) h = (d.NextDouble() - 0.5) * 6;
                    if (e == 6) h = 0;
                    if (e == 7) v = d.NextDouble() * 6;
                    double off = e == 8 ? double.NaN : x + step + (d.NextDouble() - 0.5) * 0.05;
                    double head = e == 9 ? double.NaN : h, speed = e == 10 ? double.NaN : v;
                    if (d.Next(3) > 0) f.Lean(t, d.Next(50) == 0 ? double.NaN : (d.NextDouble() - 0.5) * 30);
                    double got = f.Apply(t, off, head, speed, d.Next(2) == 0, d.Next(50) == 0 ? double.NaN : seed % 2 == 0 ? 1 : d.NextDouble() * 6);
                    if (double.IsNaN(off)) Assert.That(got, Is.NaN);
                    else Assert.That(Math.Abs(got - off), Is.LessThanOrEqualTo(SwayFilter.JumpM), "seed " + seed + " fix " + i);
                    Assert.That(Math.Abs(f.SlideMs), Is.LessThanOrEqualTo(SwayFilter.MaxSlideMs), "seed " + seed + " fix " + i);
                    Assert.That(Math.Abs(f.Course(h, v) - h), Is.LessThan(0.71), "seed " + seed + " fix " + i);
                }
            }
        }

        // the corrections come back and the position steps 15 cm aside: no slide is made of it, and the answer is there within a second
        [Test]
        public void AStepOfTheFixIsNoSlide()
        {
            var f = new SwayFilter();
            double most = 0, got = 0;
            for (int i = 0; i < 300; i++)
            {
                got = f.Apply(i * Dt, i < 100 ? 0 : 0.15, 0, 2, true);
                most = Math.Max(most, Math.Abs(f.SlideMs));
                if (i == 110) Assert.That(got, Is.EqualTo(0.15).Within(0.02));
            }
            Assert.That(most, Is.LessThan(0.02));
            Assert.That(got, Is.EqualTo(0.15).Within(0.005));
        }

        [Test]
        public void NothingIsLearntWhereItMayNot()
        {
            var f = new SwayFilter();
            for (int i = 0; i < 100; i++) f.Apply(i * Dt, 0.1 * i * Dt, 0, 2, false);
            Assert.That(f.SlideMs, Is.EqualTo(0));
        }

        // a curve of points a metre apart, driven exactly: the filter must not make a distance or a slide of the bend
        [TestCase(12), TestCase(30), TestCase(100)]
        public void ABendIsNoSwayAndNoSlide(double radius)
        {
            var f = new SwayFilter();
            var points = new List<Vec2>();
            for (double a = 0; a < 6; a += 1 / radius) points.Add(new Vec2(radius - radius * Math.Cos(a), radius * Math.Sin(a)));
            double most = 0;
            for (int k = 0; k * Dt * 2.3 / radius < 5; k++)
            {
                double a = k * Dt * 2.3 / radius, e = radius - radius * Math.Cos(a), n = radius * Math.Sin(a);
                int at = (int)Math.Floor(a * radius);
                Vec2 p = points[at], q = points[at + 1];
                double de = q.Easting - p.Easting, dn = q.Northing - p.Northing, len = Math.Sqrt(de * de + dn * dn);
                double along = ((e - p.Easting) * de + (n - p.Northing) * dn) / len;
                var path = new List<Vec2> { new Vec2(p.Easting + de / len * along, p.Northing + dn / len * along) };
                for (int i = at + 1; i < at + 5 && i < points.Count; i++) path.Add(points[i]);
                PathAhead.DropPointAtStart(path);
                double off = ((e - p.Easting) * dn - (n - p.Northing) * de) / len;
                double got = f.Apply(k * Dt, off, PathAhead.Wrap(a - PathAhead.StartHeading(path)), 2.3, true);
                most = Math.Max(most, Math.Abs(got - off));
            }
            Assert.That(most, Is.LessThan(0.015));
            Assert.That(Math.Abs(f.SlideMs), Is.LessThan(0.02));
        }
    }
}
