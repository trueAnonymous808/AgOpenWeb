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
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.YouTurn;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.YouTurn;

/// <summary>
/// A U-turn is arcs and straights, one after the other. The plan for the turns had two angles for three and a half seconds
/// ahead, and no two angles are an arc, a straight and an arc: the wheels were let go 5 m before the arc's end, the tractor
/// cut across the straight, 35 cm beside it, and swung over the pass it came onto. Now the plan starts from the angle the path
/// itself asks for, and the path is one the wheels can follow (<see cref="TurnEasing"/>).
/// </summary>
[TestFixture]
[NonParallelizable] // the clock is a singleton
public class TurnFollowedTests
{
    private const double R = 7, LeadOutM = 5.5, Deg = Math.PI / 180;

    public enum Shape { ArcStraightArc, ArcShortStraightArc, HalfRound, SwingsOutFirst }

    // Along north, turning left. Each part: the length (m) and the way it bends (-1 left, 0 straight, 1 right).
    private static (double Length, int Bend)[] Parts(Shape shape)
    {
        double out_ = Math.Acos((4.5 + 2 * R) / (4 * R));   // to a pass 4.5 m away: out to the right first
        return shape switch
        {
            Shape.ArcStraightArc => new[] { (R * Math.PI / 2, -1), (6.0, 0), (R * Math.PI / 2, -1) },
            Shape.ArcShortStraightArc => new[] { (R * Math.PI / 2, -1), (2.0, 0), (R * Math.PI / 2, -1) },
            Shape.HalfRound => new[] { (R * Math.PI, -1) },
            _ => new[] { (R * out_, 1), (R * (Math.PI + 2 * out_), -1), (R * out_, 1) },
        };
    }

    private static (List<Vec3> Path, double TurnM) Path(Shape shape)
    {
        var path = new List<Vec3> { new(0, 0, 0) };
        double e = 0, n = 0, h = 0, turn = 0;
        void Go(double length, int bend)
        {
            int steps = Math.Max(1, (int)Math.Ceiling(length / 0.5));
            double ds = length / steps;
            for (int i = 0; i < steps; i++)
            {
                double turned = bend * ds / R, chord = bend == 0 ? ds : 2 * R * Math.Sin(ds / R / 2);
                e += chord * Math.Sin(h + turned / 2);
                n += chord * Math.Cos(h + turned / 2);
                h += turned;
                path.Add(new Vec3(e, n, h));
            }
        }
        foreach (var (length, bend) in Parts(shape)) { Go(length, bend); turn += length; }
        Go(25, 0);
        return (path, turn);   // (the planner's turn ends LeadOutM after its last arc: the rest is the pass)
    }

    /// <summary>The steering's motor: how late it is (s), how fast (degrees a second), how it eases onto its angle (1/s).</summary>
    public sealed record Motor(string Name, double DelayS, double RateDegS, double AnswerPerS, bool Known = true)
    {
        public override string ToString() => Name;
    }

    private static readonly Motor Simulator = new("simulator", 0, 0, 0);
    private static readonly Motor[] Motors =
    {
        Simulator, new("quick", 0.15, 35, 6), new("usual", 0.25, 22, 3), new("slow", 0.35, 12, 2.2), new("not measured", 0.25, 22, 3, false),
    };

    private sealed record Driven(double InTurnCm, double AfterCm, double WheelsDeg, double LastCm);

    private static Driven Drive(Shape shape, Motor motor, double kmh, SteerMethod method, Action<string>? say = null)
    {
        var clock = new TestClock();
        Clock.Set(clock);
        try
        {
            bool simulator = motor.RateDegS == 0;
            double wheels = 0, wheelbase = simulator ? SmartSteeringStep.SimWheelbaseM : 2.8, v = kmh / 3.6;
            var steer = Substitute.For<IAutoSteerService>();
            steer.LastSteerDataUtc.Returns(_ => simulator ? DateTime.MinValue : DateTime.UtcNow);
            steer.LastSteerData.Returns(_ => new SteerModuleData(wheels, 0, 0, false, false, false, false, 0));
            var store = new ConfigurationStore();
            store.Vehicle.Wheelbase = wheelbase;
            store.SmartSteering.Method = method;
            if (motor.Known && !simulator)
                store.SmartSteering.Learnt = new SteerLearnt(GearDelayS: motor.DelayS + 0.5 / motor.AnswerPerS, GearRightDegS: motor.RateDegS, GearLeftDegS: motor.RateDegS,
                    GearAnswerPerS: motor.AnswerPerS, MotorDelayS: motor.DelayS, MotorAnswerPerS: motor.AnswerPerS);
            var step = new SmartSteeringStep(store, steer, NullLogger.Instance) { CoarseSearch = false };
            var (path, turnM) = Path(shape);
            double e = 0, n = -3 * v, h = 0, along = 0, worst = 0, after = 0, moved = 0, last = 0;
            int at = 0;
            var asked = new Queue<double>(Enumerable.Repeat(0.0, (int)Math.Round(motor.DelayS / 0.01)));
            // as the program has it: up the pass, the turn planned but not begun; the turn's own steering; the pass it leads onto
            var turn = path.TakeWhile((_, i) => i == 0 || Length(path, i) <= turnM + LeadOutM).ToList();
            var up = Models.Track.Track.FromABLine("up", new Vec3(0, -100, 0), new Vec3(0, 100, 0));
            var back = Models.Track.Track.FromABLine("back", path[^1], path[^10]);
            bool begun = false, done = false;
            // (a sensor counts as one once its angle has been seen to move)
            for (int i = 0; i < 30 && !simulator; i++) { wheels = i % 10 * 0.4; clock.AdvanceSeconds(0.1); step.Begin(false, true); step.End(); }
            wheels = 0;
            for (int fix = 0; fix < 1200; fix++)
            {
                clock.AdvanceSeconds(0.1);
                step.Begin(simulator, goodData: true);
                begun |= n >= 0;
                done |= begun && at >= turn.Count - 2;
                step.TurnAhead = begun ? null : turn;
                double deg = begun && !done ? step.Turn(turn, new Vec3(e, n, h), kmh, false, 35) : OnPass(step, done ? back : up, !done, e, n, h, kmh);
                deg = step.Finish(double.IsNaN(deg) ? 0 : deg, kmh, false, 0, begun && !done ? PursuitOf.UTurn : PursuitOf.Line);
                step.End();
                double before = wheels;
                for (int k = 0; k < 10; k++)
                {
                    asked.Enqueue(deg);
                    double to = asked.Dequeue();
                    if (simulator)
                    {
                        // (CSim eases its wheels over at every tick of a thirtieth of a second)
                        if (k % 3 == 0 && k < 9)
                        {
                            double diff = to - wheels, by = Math.Abs(diff) > 11 ? 6 : Math.Abs(diff) > 5 ? 2 : Math.Abs(diff) > 1 ? 0.5 : Math.Abs(diff);
                            wheels += Math.Sign(diff) * by;
                        }
                    }
                    else wheels += Math.Clamp(motor.AnswerPerS * (to - wheels), -motor.RateDegS, motor.RateDegS) * 0.01;
                    double turned = v * Math.Tan(wheels * Deg) / wheelbase * 0.01;
                    e += v * 0.01 * Math.Sin(h + turned / 2);
                    n += v * 0.01 * Math.Cos(h + turned / 2);
                    h += turned;
                }
                moved += Math.Abs(wheels - before);
                if (n < 0 && at == 0) { say?.Invoke(FormattableString.Invariant($"{n:F1} m: {e * 100:F0} cm, asked {deg:F1}, wheels {wheels:F1}")); continue; }
                // the place on the turn, a little way on from the last one
                double best = double.MaxValue, side = 0;
                for (int i = at; i < Math.Min(path.Count - 1, at + 8); i++)
                {
                    double de = path[i + 1].Easting - path[i].Easting, dn = path[i + 1].Northing - path[i].Northing, len2 = de * de + dn * dn;
                    double f = Math.Clamp(((e - path[i].Easting) * de + (n - path[i].Northing) * dn) / len2, 0, 1);
                    double oe = e - path[i].Easting - f * de, on = n - path[i].Northing - f * dn, off = Math.Sqrt(oe * oe + on * on);
                    if (off < best) { best = off; at = i; along = (i + f) * Math.Sqrt(len2); side = Math.Sign(oe * dn - on * de) * off * 100; }
                }
                last = side;
                say?.Invoke(FormattableString.Invariant($"{along:F1} m: {side:F0} cm, asked {deg:F1}, wheels {wheels:F1}"));
                if (along < turnM) worst = Math.Max(worst, Math.Abs(side));
                else after = Math.Max(after, Math.Abs(side));
                if (at >= path.Count - 4) break;
            }
            return new Driven(worst, after, moved, Math.Abs(last));
        }
        finally { Clock.Reset(); }
    }

    // (Before, at 9 km/h: 23 cm off in the turn with the simulator's wheels, 17 with the usual motor, 38 with a slow one. The turn is
    // left early on purpose, inside its last arc, so that the wheels come straight in time: followed to its end, 5 cm off at the
    // most with the usual motor here, the implements of 70 made up machines came to their work worse than before, not better.)
    [TestCase(0, 5, 5, 5)]
    [TestCase(0, 9, 7, 6)]
    [TestCase(0, 12, 10, 8)]
    [TestCase(1, 5, 3, 2)]
    [TestCase(1, 9, 5, 2)]
    [TestCase(1, 12, 7, 3)]
    [TestCase(2, 5, 5, 3)]
    [TestCase(2, 9, 12, 7)]
    [TestCase(2, 12, 19, 9)]
    [TestCase(3, 5, 15, 9)]
    [TestCase(3, 9, 31, 18)]
    [TestCase(4, 5, 13, 7)]
    [TestCase(4, 9, 31, 18)]
    public void The_turn_is_followed_and_ends_on_the_pass(int motor, double kmh, double inTurnCm, double afterCm)
    {
        foreach (var shape in new[] { Shape.ArcStraightArc, Shape.ArcShortStraightArc, Shape.HalfRound })
        {
            var driven = Drive(shape, Motors[motor], kmh, SteerMethod.Auto);
            Assert.That(driven.InTurnCm, Is.LessThan(inTurnCm), $"{shape}: beside the turn");
            Assert.That(driven.AfterCm, Is.LessThan(afterCm), $"{shape}: beside the pass after it");
        }
    }

    [TestCase(0, 12, 7)]
    [TestCase(1, 9, 3)]
    [TestCase(2, 29, 5)]
    public void So_is_one_that_swings_out_to_the_other_side_first(int motor, double inTurnCm, double afterCm)
    {
        var driven = Drive(Shape.SwingsOutFirst, Motors[motor], 9, SteerMethod.Auto);
        Assert.That(driven.InTurnCm, Is.LessThan(inTurnCm));
        Assert.That(driven.AfterCm, Is.LessThan(afterCm));
    }

    [Test]
    public void The_wheels_hold_still_in_an_arc()
    {
        // the path is a row of points: the angle went to and fro by 3 degrees as the tractor was at the front or the back of a stretch
        var asked = new List<double>();
        Drive(Shape.HalfRound, Simulator, 5, SteerMethod.Auto, s =>
        {
            double along = double.Parse(s[..s.IndexOf(" m:", StringComparison.Ordinal)], System.Globalization.CultureInfo.InvariantCulture);
            if (along is > 5 and < 18) asked.Add(double.Parse(s[(s.IndexOf("asked ", StringComparison.Ordinal) + 6)..s.LastIndexOf(',')], System.Globalization.CultureInfo.InvariantCulture));
        });
        Assert.That(asked, Has.Count.GreaterThan(60));
        Assert.That(asked.Max() - asked.Min(), Is.LessThan(1));
    }

    [Test]
    public void Eased_it_leaves_and_reaches_the_pass_on_its_line_and_keeps_its_arc()
    {
        var (path, turnM) = Path(Shape.HalfRound);
        var turn = path.TakeWhile((_, i) => i == 0 || Length(path, i) <= turnM + LeadOutM).ToList();
        var easing = new TurnEasing();
        var eased = easing.Eased(turn, 2.8, 2.5, 25);
        Assert.That(easing.WayM, Is.InRange(1.5, 3.0), "2.5 m/s for the 21 degrees at 25 degrees a second");
        Assert.That(eased[0].Easting, Is.EqualTo(0).Within(2e-3));
        Assert.That(eased[0].Northing, Is.InRange(-1.8, -1), "it begins before the arc does");
        Assert.That(eased[^1].Easting, Is.EqualTo(-2 * R).Within(1e-3));
        // inside the arc by the way squared / 24 radii, the way growing to 2.5 times as much towards the end
        double Inside(double way) => way * way / 24 / R;
        foreach (var p in eased.Where(p => p.Northing > 2))
            Assert.That(R - Math.Sqrt((p.Easting + R) * (p.Easting + R) + p.Northing * p.Northing), Is.InRange(Inside(easing.WayM) - 0.02, Inside(2.5 * easing.WayM) + 0.02));
        Assert.That(eased.Where(p => p.Easting < -R).Min(p => p.Northing), Is.LessThan(-LeadOutM + 0.1), "it goes on along the pass");
        int count = eased.Count;
        Assert.That(easing.Eased(turn, 2.8, 1.2, 25), Has.Count.EqualTo(count), "a place on it stays the same place at another speed");
        Assert.That(easing.WayM, Is.LessThan(1.5));
        turn.Insert(12, new Vec3(turn[11].Easting + 3, turn[11].Northing - 3, 0));
        Assert.That(easing.Eased(turn, 2.8, 2.5, 25), Is.SameAs(turn), "with a corner in it: as it is");
    }

    /// <summary>
    /// Between two curved passes. Taken for straight beyond its ends, the turn began 35 cm beside the pass and 7 degrees across
    /// it, and the wheels went to one stop and to the other before it.
    /// </summary>
    [Test]
    public void Between_curved_passes_it_leaves_and_reaches_them_on_their_own_lines()
    {
        const double curve = 50, slow = 9;   // (degrees a second)
        // passes round (-50, 0), the turn half a circle from the outer one to the one 14 m further in
        Vec3 On(double radius, double way) => new(radius * Math.Cos(way / radius) - curve, radius * Math.Sin(way / radius), 0);
        var turn = Path(Shape.HalfRound).Path.TakeWhile((_, i) => i == 0 || i <= (int)Math.Ceiling(R * Math.PI / 0.5)).ToList();
        for (double on = 0.5; on <= LeadOutM; on += 0.5) turn.Add(On(curve - 2 * R, -on));
        var ends = new TurnEnds(Enumerable.Range(1, 50).Select(i => On(curve, -i * TurnEnds.ApartM)).ToList(),
            Enumerable.Range(1, 50).Select(i => On(curve - 2 * R, -LeadOutM - i * TurnEnds.ApartM)).ToList());
        double Off(Vec3 p, double radius) => Math.Abs(Math.Sqrt((p.Easting + curve) * (p.Easting + curve) + p.Northing * p.Northing) - radius);

        var eased = new TurnEasing().Eased(turn, 2.8, 3.3, slow, ends);
        Assert.That(Off(eased[0], curve), Is.LessThan(0.04), "it begins on the pass it leaves");
        Assert.That(Off(eased[^1], curve - 2 * R), Is.LessThan(0.12), "it ends on the pass it comes onto");
        Assert.That(Math.Abs(eased[0].Heading - Math.Asin(-eased[0].Northing / curve)) / Deg, Is.LessThan(1.5), "the way the pass goes there");
        var straight = new TurnEasing().Eased(turn, 2.8, 3.3, slow);
        Assert.That(Off(straight[0], curve), Is.GreaterThan(0.1), "(taken for straight: beside it)");
    }

    /// <summary>
    /// The way it is eased over ends on a point of the pass, but for the rounding: the stretch left over had no length, the
    /// turn's first place was no number, the GPS cycle failed, and the turn before was driven once more (job J17, 2026-12-28).
    /// </summary>
    [Test]
    public void Whatever_the_way_of_the_pass_it_has_a_place_everywhere([Values(0.3, 1.7, 2.5, 3.3)] double speedMs, [Values(4, 9, 25)] double wheelsDegS)
    {
        var easing = new TurnEasing();
        var wrong = new List<string>();
        for (int deg = 0; deg < 360; deg++)
        {
            double h = deg * Deg, sin = Math.Sin(h), cos = Math.Cos(h);
            Vec3 Turned(double e, double n) => new(217 + e * cos + n * sin, -139 - e * sin + n * cos, 0);
            var planned = Path(Shape.HalfRound).Path;
            var turn = planned.Select(p => Turned(p.Easting, p.Northing)).ToList();
            var ends = new TurnEnds(Enumerable.Range(1, 50).Select(i => Turned(planned[0].Easting, planned[0].Northing - i * TurnEnds.ApartM)).ToList(),
                Enumerable.Range(1, 50).Select(i => Turned(planned[^1].Easting, planned[^1].Northing - i * TurnEnds.ApartM)).ToList());
            try
            {
                var eased = easing.Eased(turn, 2.8, speedMs, wheelsDegS, ends);
                if (eased.Any(p => !double.IsFinite(p.Easting + p.Northing + p.Heading))) wrong.Add(deg + " no number");
                else if (Math.Sqrt(Math.Pow(eased[0].Easting - turn[0].Easting, 2) + Math.Pow(eased[0].Northing - turn[0].Northing, 2)) > 6) wrong.Add(deg + " another turn");
            }
            catch (Exception ex) { wrong.Add(deg + " " + ex.GetType().Name); }
        }
        Assert.That(wrong, Is.Empty, wrong.Count + " of 360");
    }

    private static double Length(List<Vec3> path, int to)
    {
        double sum = 0;
        for (int i = 1; i <= to; i++) sum += Math.Sqrt(Math.Pow(path[i].Easting - path[i - 1].Easting, 2) + Math.Pow(path[i].Northing - path[i - 1].Northing, 2));
        return sum;
    }

    // one fix along a pass (its two points: from, to; sameWay: driven from the first to the second)
    private static double OnPass(SmartSteeringStep step, Models.Track.Track pass, bool sameWay, double e, double n, double h, double kmh)
    {
        Vec3 a = pass.Points[0], b = pass.Points[1];
        double way = Math.Atan2(b.Easting - a.Easting, b.Northing - a.Northing) + (sameWay ? 0 : Math.PI);
        double off = (e - a.Easting) * Math.Cos(way) - (n - a.Northing) * Math.Sin(way);
        var input = new TrackGuidanceInput { Track = pass, PivotPosition = new Vec3(e, n, h), AvgSpeed = kmh, MaxSteerAngle = 35, ImuRoll = 88888, IsHeadingSameWay = sameWay, IsAutoSteerOn = true };
        var output = new TrackGuidanceOutput
        {
            CrossTrackError = off, DistanceFromLinePivot = off, HeadingErrorDegrees = PathAhead.Wrap(h - way) / Deg,
            ClosestPointPivot = new Vec2(e - off * Math.Cos(way), n + off * Math.Sin(way)),
        };
        output.State.IsHeadingSameWay = sameWay;
        return step.Track(input, output);
    }

    /// <summary>How the turns are followed, in numbers: with the variable TURN_TABLE set.</summary>
    [Test]
    public void Table()
    {
        if (Environment.GetEnvironmentVariable("TURN_TABLE") is not { Length: > 0 } what) { Assert.Ignore("TURN_TABLE is not set"); return; }
        foreach (var motor in Motors)
            foreach (double kmh in new[] { 5.0, 9, 12 })
                TestContext.Out.WriteLine($"T {motor,-13} {kmh,3} km/h  " + string.Join("   ", Enum.GetValues<Shape>().Select(s =>
                {
                    var d = Drive(s, motor, kmh, SteerMethod.Auto);
                    return FormattableString.Invariant($"{s} {d.InTurnCm:F0}/{d.AfterCm:F0} cm {d.WheelsDeg:F0}°");
                })));
        if (what == "2") Drive(Shape.ArcStraightArc, Motors[int.Parse(Environment.GetEnvironmentVariable("MOTOR") ?? "0")], double.Parse(Environment.GetEnvironmentVariable("KMH") ?? "9"), SteerMethod.Auto, s => TestContext.Out.WriteLine("T " + s));
    }
}
