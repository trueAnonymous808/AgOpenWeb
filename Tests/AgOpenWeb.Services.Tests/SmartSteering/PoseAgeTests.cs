// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Services.SmartSteering;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>A tractor whose turning is seen later than its wheels: how much later comes out of the driving.</summary>
[TestFixture]
public class PoseAgeTests
{
    // swings left and right as coming onto a line, bends and small corrections; the heading with the noise of an IMU
    private static PoseAge Drive(double lateS, int fixMs, double share = 0.8, double noiseDeg = 0.1, double swingDeg = 6, double kmh = 8, double seconds = 240)
    {
        const double dt = 0.005, wheelbase = 2.7;
        var rnd = new Random(5);
        double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
        var age = new PoseAge();
        var seen = new Queue<double>();
        double heading = 350, v = kmh / 3.6;
        for (int i = 0; i < (int)Math.Round(lateS / dt); i++) seen.Enqueue(heading);
        for (int k = 0; k < seconds / dt; k++)
        {
            double t = k * dt, wheels = swingDeg * Math.Sin(0.9 * t) * (Math.Sin(t / 9) > 0 ? 1 : 0.1);
            heading += v * Math.Tan(wheels * Math.PI / 180) / wheelbase * share * dt * 180 / Math.PI;
            seen.Enqueue(heading);
            double now = seen.Dequeue();
            if ((int)Math.Round(t * 1000) % fixMs == 0) age.Learn(t, wheels, (now + noiseDeg * G() + 720) % 360, v, wheelbase, true);
        }
        return age;
    }

    [Test]
    public void How_late_the_receiver_is_comes_out([Values(50, 100, 125, 200)] int fixMs, [Values(0.3, 0.35, 0.4)] double late) =>
        Assert.That(Drive(late, fixMs).LateS + PoseAge.UsualS, Is.EqualTo(late).Within(0.04));

    [Test]
    // (0.2 s is what a tractor on soft tyres takes to answer by itself: carried on, a soft motor swung 14 instead of 11 cm)
    public void One_as_usual_is_left_alone([Values(50, 100, 125, 200)] int fixMs, [Values(0, 0.05, 0.1, 0.2)] double late) =>
        Assert.That(Drive(late, fixMs).LateS, Is.LessThan(0.02));

    [Test]
    public void Straight_driving_says_nothing() => Assert.That(Drive(0.3, 100, swingDeg: 0.2).LateS, Is.Zero);

    [Test]
    public void A_heading_that_leaps_does_no_harm()
    {
        var age = Drive(0.1, 100);
        for (int k = 0; k < 600; k++) age.Learn(1000 + k * 0.1, 2, k * 77 % 360, 2.5, 2.7, true);
        Assert.That(age.LateS, Is.LessThan(0.02));
    }
}
