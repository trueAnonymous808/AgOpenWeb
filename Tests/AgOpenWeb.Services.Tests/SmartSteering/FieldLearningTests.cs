// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class FieldLearningTests
    {
        [Test]
        public void ARepeatingErrorFadesOverAFewPasses()
        {
            // a slope pushes the tractor 10 cm right over one stretch, every pass the same way
            var f = new FieldLearning();
            double heading = 0, lastError = 0;
            for (int pass = 0; pass < 8; pass++)
            {
                double sum = 0;
                int n = 0;
                for (double north = 0; north < 30; north += 0.25)   // 10 Hz at 9 km/h
                {
                    double shift = f.ShiftAt(1, north, heading);
                    double off = 0.10 - shift;                       // what the guidance, moved by the shift, leaves
                    f.Learn(1, north, heading, off);
                    sum += Math.Abs(off);
                    n++;
                }
                lastError = sum / n;
            }
            Assert.That(lastError, Is.LessThan(0.01), "still off after 8 passes");
            // the other way along the same place has learnt nothing
            Assert.That(f.ShiftAt(1, 10, Math.PI), Is.EqualTo(0));
        }

        [Test]
        public void WhatWasLearntIsKeptWithTheField()
        {
            var f = new FieldLearning();
            for (int i = 0; i < 50; i++) f.Learn(100, 200, 0.3, 0.05);
            string path = Path.Combine(Path.GetTempPath(), "learn-" + Guid.NewGuid() + ".csv");
            try
            {
                f.Save(path);
                var g = new FieldLearning();
                g.Load(path);
                Assert.That(g.Count, Is.EqualTo(1));
                Assert.That(g.ShiftAt(100.5, 200.5, 0.3), Is.EqualTo(f.ShiftAt(100, 200, 0.3)).Within(1e-4));
            }
            finally { File.Delete(path); }
        }

        // a push of 10 cm over 30 m, learnt over some passes as the program drives them (the shift from a little ahead, eased):
        // it still fades, and the shift never jumps at the edge of a place
        [TestCase(5.0)]
        [TestCase(10.0)]
        public void TheLearntShiftIsMovedOverEvenly(double kmh)
        {
            var f = new FieldLearning();
            var easing = new FieldLearning.Easing();
            double v = kmh / 3.6, t = 0, first = 0, last = 0, jump = 0;
            for (int pass = 0; pass < 12; pass++)
            {
                easing.Anew();
                double sum = 0, before = 0;
                int n = 0;
                for (double y = 0; y < 150; y += v * 0.1, t += 0.1)
                {
                    double shift = easing.Next(t, f.ShiftAt(1, y + v * 0.8, 0));
                    jump = Math.Max(jump, Math.Abs(shift - before));
                    before = shift;
                    double off = (y > 60 && y < 90 ? 0.10 : 0) - shift;
                    f.Learn(1, y, 0, off);
                    if (y > 65 && y < 85) { sum += Math.Abs(off); n++; }
                }
                last = sum / n;
                if (pass == 0) first = last;
            }
            Assert.That(jump, Is.LessThanOrEqualTo(FieldLearning.Easing.Ms * 0.1 + 1e-9));
            Assert.That(first, Is.GreaterThan(0.05));
            Assert.That(last, Is.LessThan(0.02));
        }
    }
}
