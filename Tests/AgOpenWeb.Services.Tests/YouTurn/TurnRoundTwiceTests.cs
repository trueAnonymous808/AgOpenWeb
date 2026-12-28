// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Models.YouTurn;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// A turn that goes once round before it goes across (no room for a wider bend at the fence): its second round lies a metre
/// or two beside the first. The steering took the nearest point of the whole path, went over to the second round at the start,
/// and past the turn's end, which only the first round led to, to the first again: the wheels to the stop on the new pass.
/// </summary>
[TestFixture]
[NonParallelizable] // the clock is a singleton
public class TurnRoundTwiceTests
{
    // Clockwise round (0,0), 540 degrees from west over north, the radius growing by 1.5 m: the end is due east, heading south.
    private static List<Vec3> Path()
    {
        var path = new List<Vec3>();
        for (int i = 0; i <= 270; i++)
        {
            double a = i * 2 * Math.PI / 180, r = 12 + 1.5 * i / 180.0;
            path.Add(new Vec3(-r * Math.Cos(a), r * Math.Sin(a), a % (2 * Math.PI)));
        }
        return path;
    }

    private static YouTurnGuidanceInput At(List<Vec3> path, Vec3 pivot, bool stanley) => new()
    {
        TurnPath = path, PivotPosition = pivot, SteerPosition = pivot, FixHeading = pivot.Heading, Wheelbase = 2.5, MaxSteerAngle = 35,
        GoalPointDistance = 4, UTurnCompensation = 1, StanleyHeadingErrorGain = 1, StanleyDistanceErrorGain = 1, AvgSpeed = 7, UseStanley = stanley,
    };

    [TestCase(false), TestCase(true)]
    public void The_place_on_the_path_is_looked_for_only_where_the_tractor_has_come_to(bool stanley)
    {
        var path = Path();
        // on the second round, nearer to it than to the first, but it is still on its first
        var pivot = new Vec3(-13.2, 0, 0);
        var input = At(path, pivot, stanley);
        Assert.That(new YouTurnGuidanceService().CalculateGuidance(input).PointA, Is.GreaterThan(170), "the nearest of the whole path");
        input.Progress = 0;
        var output = new YouTurnGuidanceService().CalculateGuidance(input);
        Assert.That(output.IsTurnComplete, Is.False);
        Assert.That(output.PointA, Is.LessThan(5));
        Assert.That(output.DistanceFromCurrentLine, Is.EqualTo(-1.2).Within(0.1), "beside the first round");
    }

    [Test]
    public void The_model_begins_a_turn_on_its_first_round()
    {
        var clock = new TestClock();
        Clock.Set(clock);
        try
        {
            double wheels = 5;
            var steer = Substitute.For<IAutoSteerService>();
            steer.LastSteerDataUtc.Returns(_ => DateTime.UtcNow);
            steer.LastSteerData.Returns(_ => new SteerModuleData(wheels, 0, 0, false, false, false, false, 0));
            var step = new SmartSteeringStep(new ConfigurationStore(), steer, NullLogger.Instance) { CoarseSearch = false };
            var path = Path();
            double first = double.NaN;
            for (int i = 0; i < 6; i++)
            {
                clock.AdvanceSeconds(0.1);
                step.Begin(simulator: false, goodData: true);
                // a metre and a half before the turn's first point, beside the second round
                if (i > 2) first = step.Turn(path, new Vec3(-13.1, -1.5, 0), 7, false, 35);
                step.Finish(0, 7, false, 0);
                step.End();
                wheels = i % 2;
            }
            Assert.That(step.TurnsByModel, Is.True);
            Assert.That(step.TurnPoint, Is.LessThan(10));
            Assert.That(double.IsFinite(first), Is.True);
        }
        finally { Clock.Reset(); }
    }

    /// <summary>Driven to its end, back to the pass by hand, and the same turn once more: from its beginning, not from where the last one ended.</summary>
    [Test]
    public void The_model_drives_the_same_turn_a_second_time_from_its_beginning()
    {
        var clock = new TestClock();
        Clock.Set(clock);
        try
        {
            double wheels = 5;
            var steer = Substitute.For<IAutoSteerService>();
            steer.LastSteerDataUtc.Returns(_ => DateTime.UtcNow);
            steer.LastSteerData.Returns(_ => new SteerModuleData(wheels, 0, 0, false, false, false, false, 0));
            var step = new SmartSteeringStep(new ConfigurationStore(), steer, NullLogger.Instance) { CoarseSearch = false };
            // up, half round to the right on 10 m, and 40 m back down
            var path = new List<Vec3>();
            for (double d = 0; d < 5; d += 0.5) path.Add(new Vec3(0, d, 0));
            for (double a = 0; a < Math.PI; a += 0.05) path.Add(new Vec3(10 - 10 * Math.Cos(a), 5 + 10 * Math.Sin(a), a));
            for (double d = 0; d < 40; d += 0.5) path.Add(new Vec3(20, 5 - d, Math.PI));
            double Drive()
            {
                double deg = double.NaN;
                for (int i = 0; i < path.Count - 6; i++)
                {
                    clock.AdvanceSeconds(0.25);
                    step.Begin(simulator: false, goodData: true);
                    deg = step.Turn(path, path[i], 7, false, 35);
                    step.Finish(0, 7, false, 0);
                    step.End();
                    wheels = i % 2;
                    if (i > 3) Assert.That(step.TurnPoint, Is.EqualTo(i).Within(3), $"point {i}");
                }
                return deg;
            }
            Drive();
            Assert.That(step.TurnPoint, Is.GreaterThan(path.Count - 12));
            Drive();
        }
        finally { Clock.Reset(); }
    }
}
