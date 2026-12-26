// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune;

/// <summary>
/// The automatic tuner working a field: a tractor (bicycle model, wheels that lag and turn at a limited speed) steered by a pure
/// pursuit that takes its look-ahead and sensor zero from the settings the tuner writes, up and down 400 m passes with U-turns.
/// </summary>
[TestFixture]
public class SteerAutoTunerTests
{
    private const double Dt = 0.1, Wheelbase = 2.8, PassM = 6, LengthM = 400, TurnS = 10;

    private sealed class Field
    {
        public readonly ConfigurationStore Store = new();
        public readonly SteerAutoTuner Tuner;
        public int Saves;
        public readonly List<string> Said = new();
        /// <summary>When a value changed while AutoSteer drove along a pass, outside the first seconds of it.</summary>
        public readonly List<string> Untimely = new();
        public readonly List<double> PassRmsCm = new();
        public double SensorErrorDeg, SpeedKmh = 9, NoiseM = 0.004, DeadS = 0.2, SwingsAboveFastGain = double.PositiveInfinity;
        public double RollErrorDeg, MostRollZeroStep;
        public bool Simulator;
        public double T;
        /// <summary>After each fix: whether the tractor is in a turn.</summary>
        public Action<bool>? After;
        private double _wheels, _sent, _e, _n, _h, _push;
        private readonly Queue<double> _pipe = new();
        private readonly Random _random = new(7);

        public Field()
        {
            Store.Vehicle.Wheelbase = Wheelbase;
            Store.Vehicle.MaxSteerAngle = 40;
            Store.ActiveVehicleProfileName = "Test";
            Store.AutoSteer.CountsPerDegree = 100;
            Store.AutoSteer.Ackermann = 100;
            Store.AutoSteer.WasOffset = 0;
            Store.AutoSteer.DeadzoneHeading = 0.1;
            Tuner = new SteerAutoTuner(Store, () => Saves++);
            Tuner.Changed += t => Said.Add(t.ToString());
        }

        private double Reading => _wheels + SensorErrorDeg + Store.AutoSteer.WasOffset / Store.AutoSteer.CountsPerDegree;

        public void Work(int passes)
        {
            for (int p = 0; p < passes; p++) Pass(p);
        }

        private void Pass(int p)
        {
            bool north = p % 2 == 0;
            double line = p * PassM, way = north ? 0 : Math.PI, side = north ? 1 : -1;
            _e = line + 0.05 * side;
            _n = north ? 0 : LengthM;
            _h = way;
            double t0 = T, sum = 0;
            int count = 0;
            while (north ? _n < LengthM : _n > 0)
            {
                double off = (_e - line) * side;
                var g = Store.Guidance;
                double v = SpeedKmh / 3.6;
                // pure pursuit with the program's look-ahead: the hold on the line, the speed in it
                double ahead = Math.Max(2, SpeedKmh * 0.05 * g.GoalPointLookAheadMult + g.GoalPointLookAheadHold);
                double goalE = line, goalN = _n + side * ahead;
                double alpha = Math.Atan2(goalE - _e, goalN - _n) - _h;
                double asked = Math.Clamp(Math.Atan(2 * Wheelbase * Math.Sin(alpha) / Math.Sqrt((goalE - _e) * (goalE - _e) + ahead * ahead)) * 180 / Math.PI, -40, 40);
                string before = SteerBaseline.From(Store).Save();
                Sample(p, off, true, false);
                if (SteerBaseline.From(Store).Save() != before && T - t0 > 3.5) Untimely.Add($"pass {p} at {T - t0:F0} s");
                Step(asked, v);
                if (T - t0 > 15) { sum += off * off; count++; }
            }
            PassRmsCm.Add(Math.Sqrt(sum / count) * 100);
            for (double t = 0; t < TurnS; t += Dt)
            {
                Sample(p, 0, true, true);
                Delayed(0);
                T += Dt;
            }
            _wheels = 0;
        }

        private void Sample(int pass, double off, bool engaged, bool turning)
        {
            double zeroBefore = Store.Ahrs.RollZero;
            Fed(pass, off, engaged, turning);
            MostRollZeroStep = Math.Max(MostRollZeroStep, Math.Abs(Store.Ahrs.RollZero - zeroBefore));
            After?.Invoke(turning);
        }

        private void Fed(int pass, double off, bool engaged, bool turning)
        {
            Tuner.Feed(new SteerSample
            {
                T = T, RollDeg = 2 * Math.Cos(_h) + RollErrorDeg - Store.Ahrs.RollZero, Easting = _e, Northing = _n, HeadingRad = _h, OffLineM = off + (_random.NextDouble() - 0.5) * 2 * NoiseM, SentDeg = _sent,
                WheelsDeg = Reading + (Store.AutoSteer.ProportionalGainFast > SwingsAboveFastGain ? 0.8 * Math.Sin(2 * Math.PI * 1.5 * T) : 0), SpeedKmh = SpeedKmh, Engaged = engaged, OnTrack = engaged && !turning, InUTurn = turning, ModuleSteers = true,
                ModuleHere = true, GoodData = true, RtkFixed = true, Pass = pass, SameWay = pass % 2 == 0, Simulator = Simulator,
            });
        }

        private double Delayed(double asked)
        {
            _pipe.Enqueue(asked);
            while (_pipe.Count > Math.Round(DeadS / Dt) + 1) _pipe.Dequeue();
            return _pipe.Peek();
        }

        private void Step(double asked, double v)
        {
            _sent = asked;
            double gap = Delayed(asked) - Reading;
            // the motor turns the faster the further it is off and the higher the gain, 25 degrees a second at most
            double rate = Math.Clamp(gap * Store.AutoSteer.ProportionalGain * 0.1, -25, 25);
            _wheels += Math.Abs(rate * Dt) > Math.Abs(gap) ? gap : rate * Dt;
            // the ground pushes the tractor about
            _push += (_random.NextDouble() - 0.5) * 0.007 - _push * 0.05;
            _h += (v * Math.Tan(_wheels * Math.PI / 180) / Wheelbase + _push) * Dt;
            _e += v * Math.Sin(_h) * Dt;
            _n += v * Math.Cos(_h) * Dt;
            T += Dt;
        }
    }

    // the box that is not level, on a tractor that turns by itself at the headland and never lets AutoSteer go
    [TestCase(0.4)]
    [TestCase(-0.7)]
    public void The_roll_zero_goes_over_bit_by_bit_while_AutoSteer_stays_on(double error)
    {
        var f = new Field { RollErrorDeg = error };
        f.Store.SmartSteering.AutoTune = true;
        f.Work(24);
        Assert.Multiple(() =>
        {
            Assert.That(f.Store.Ahrs.RollZero, Is.EqualTo(error).Within(0.05), string.Join("\n", f.Said));
            Assert.That(f.MostRollZeroStep, Is.LessThanOrEqualTo(0.0101), "the line must not jump under the tractor");
        });
    }

    // half way over, the operator puts the starting values back, or sets the zero himself in the turn: his stays
    [TestCase(false)]
    [TestCase(true)]
    public void The_operators_roll_zero_ends_the_tuners_way(bool byHand)
    {
        var f = new Field { RollErrorDeg = byHand ? -2.5 : -1.5 };
        f.Store.SmartSteering.AutoTune = true;
        double at = double.NaN, later = double.NaN;
        f.After = turning =>
        {
            double zero = f.Store.Ahrs.RollZero;
            if (double.IsNaN(at) && zero < -0.1 && zero > -2.3 && (turning || !byHand))
            {
                at = f.T;
                if (byHand) f.Store.Ahrs.RollZero = 0.5;
                else Assert.That(f.Tuner.Restore(), Is.True);
            }
            if (double.IsNaN(later) && f.T > at + 30) later = zero;
        };
        f.Work(24);
        Assert.That(at, Is.GreaterThan(0), "it was on its way");
        Assert.That(later, Is.EqualTo(byHand ? 0.5 : 0).Within(1e-9));
    }

    // Pure Pursuit's compensation, judged by turns the model drove: 0.9 after four of them, and Pure Pursuit drove the next
    [TestCase(true, 1.0)]
    [TestCase(false, 0.9)]
    public void The_U_turn_compensation_is_judged_by_the_turns_it_steered(bool byModel, double comp)
    {
        var store = new ConfigurationStore { ActiveVehicleProfileName = "Test" };
        store.SmartSteering.AutoTune = true;
        store.SmartSteering.Method = SteerMethod.PurePursuit;
        var tuner = new SteerAutoTuner(store, () => { });
        double t = 0, n = 0;
        for (int pass = 0; pass < 8; pass++)
            for (int i = 0; i < 800; i++, t += 0.1, n += 0.25)
            {
                bool turning = i < 100;
                // over the line by 15 cm after every turn, then on it
                double off = i < 110 ? 0.3 : i < 160 ? -0.15 : 0;
                tuner.Feed(new SteerSample
                {
                    T = t, Easting = 0, Northing = n, OffLineM = off, SpeedKmh = 9, Engaged = true, OnTrack = !turning, InUTurn = turning, TurnByModel = byModel,
                    ModuleSteers = true, ModuleHere = true, GoodData = true, RtkFixed = true, Pass = pass, SameWay = true, SentDeg = 0, WheelsDeg = 0,
                });
            }
        Assert.That(store.Guidance.UTurnCompensation, byModel ? Is.EqualTo(comp) : Is.LessThanOrEqualTo(comp));
    }

    [Test]
    public void Finds_the_sensor_zero_and_changes_only_at_pass_changes()
    {
        var f = new Field { SensorErrorDeg = 2 };
        f.Tuner.SetOn(true);
        f.Work(12);
        TestContext.Out.WriteLine(string.Join("\n", f.Said) + "\n" + string.Join(" ", f.PassRmsCm.Select(x => x.ToString("F1"))));
        Assert.That(f.Store.AutoSteer.WasOffset, Is.EqualTo(-200).Within(25));
        Assert.That(f.Untimely, Is.Empty);
        Assert.That(f.PassRmsCm[^1], Is.LessThan(f.PassRmsCm[0]));
        Assert.That(f.Saves, Is.GreaterThan(1));
    }

    [Test]
    public void A_good_set_up_steers_no_worse_after_a_day()
    {
        var f = new Field();
        f.Tuner.SetOn(true);
        f.Work(40);
        TestContext.Out.WriteLine(string.Join("\n", f.Said) + "\n" + string.Join(" ", f.PassRmsCm.Select(x => x.ToString("F1"))));
        Assert.That(f.Untimely, Is.Empty);
        Assert.That(f.PassRmsCm.Skip(20).Max(), Is.LessThan(2));
        Assert.That(Math.Abs(f.Store.AutoSteer.WasOffset), Is.LessThan(30));
    }

    [Test]
    public void A_weaving_tractor_is_calmed()
    {
        var f = new Field { SpeedKmh = 11, DeadS = 0.4 };
        f.Store.Guidance.GoalPointLookAheadHold = 1.2;
        f.Store.Guidance.GoalPointLookAheadMult = 0.6;
        f.Tuner.SetOn(true);
        f.Work(40);
        TestContext.Out.WriteLine(string.Join("\n", f.Said) + "\n" + string.Join(" ", f.PassRmsCm.Select(x => x.ToString("F1"))));
        Assert.That(f.Untimely, Is.Empty);
        Assert.That(f.PassRmsCm.TakeLast(5).Average(), Is.LessThan(Math.Max(2, f.PassRmsCm.Take(3).Average())));
    }

    [Test]
    public void The_gain_above_12_kmh_is_lowered_alone_when_the_wheels_swing_fast()
    {
        var f = new Field { SpeedKmh = 14, SwingsAboveFastGain = 40 };
        f.Store.AutoSteer.ProportionalGain = f.Store.AutoSteer.ProportionalGainFast = 50;
        f.Store.AutoSteer.MinPwm = 5;
        f.Tuner.SetOn(true);
        f.Work(16);
        TestContext.Out.WriteLine(string.Join("\n", f.Said));
        Assert.That(f.Store.AutoSteer.ProportionalGainFast, Is.InRange(25, 40));
        Assert.That(f.Store.AutoSteer.ProportionalGain, Is.EqualTo(50), "it was never tried: no slow driving");
        Assert.That(f.Untimely, Is.Empty);
        f.Tuner.Restore();
        Assert.That(f.Store.AutoSteer.ProportionalGainFast, Is.EqualTo(50));
    }

    [Test]
    public void Switched_off_or_in_the_simulator_nothing_changes()
    {
        foreach (bool simulator in new[] { false, true })
        {
            var f = new Field { SensorErrorDeg = 2, Simulator = simulator };
            if (simulator) f.Tuner.SetOn(true);
            string before = SteerBaseline.From(f.Store).Save();
            f.Work(8);
            Assert.That(SteerBaseline.From(f.Store).Save(), Is.EqualTo(before));
        }
    }

    [Test]
    public void Restore_puts_the_starting_values_back()
    {
        var f = new Field { SensorErrorDeg = 2 };
        string before = SteerBaseline.From(f.Store).Save();
        f.Tuner.SetOn(true);
        f.Work(8);
        Assert.That(SteerBaseline.From(f.Store).Save(), Is.Not.EqualTo(before));
        Assert.That(f.Tuner.Restore(), Is.True);
        Assert.That(SteerBaseline.From(f.Store).Save(), Is.EqualTo(before));
    }

    [Test]
    public void A_change_by_hand_stays()
    {
        var f = new Field { SensorErrorDeg = 2 };
        f.Tuner.SetOn(true);
        f.Work(1);
        f.Store.Guidance.GoalPointLookAheadHold = 4.4;
        f.Work(1);
        Assert.That(f.Store.Guidance.GoalPointLookAheadHold, Is.EqualTo(4.4));
        Assert.That(f.Store.SmartSteering.TuneReport.Log.Any(l => l.Contains("Changed by hand")), Is.True);
    }

    [TestCase(20, true)]
    [TestCase(1, false)]
    public void A_sensor_fitted_anew_takes_its_new_zero_as_the_starting_one(double movedDeg, bool anew)
    {
        // "starting values" must not bring back the zero of the sensor's old place
        var f = new Field();
        f.Tuner.SetOn(true);
        f.Work(1);
        int start = f.Tuner.Baseline!.WasOffset, moved = (int)(movedDeg * f.Store.AutoSteer.CountsPerDegree);
        f.Store.AutoSteer.WasOffset += moved;
        f.Work(1);
        Assert.That(f.Tuner.Baseline!.WasOffset - start, anew ? Is.EqualTo(moved).Within(moved * 0.1) : Is.Zero);
    }

    [Test]
    public void The_wizard_pauses_it()
    {
        var f = new Field { SensorErrorDeg = 2 };
        f.Tuner.SetOn(true);
        f.Tuner.WizardOpen = true;
        f.Work(6);
        Assert.That(f.Store.AutoSteer.WasOffset, Is.Zero);
    }

    [Test]
    public void Another_vehicle_keeps_its_own_values()
    {
        var f = new Field { SensorErrorDeg = 2 };
        f.Tuner.SetOn(true);
        f.Work(3);
        // the other tractor's profile comes with its own values and its own switch
        f.Store.ActiveVehicleProfileName = "Other";
        f.Store.AutoSteer.WasOffset = 55;
        f.Store.SmartSteering.AutoTune = false;
        f.Work(6);
        Assert.That(f.Store.AutoSteer.WasOffset, Is.EqualTo(55));
    }

    [Test]
    public void The_style_is_tried_pass_by_pass_and_left_where_it_steers_best()
    {
        var f = new Field();
        f.Store.SmartSteering.Method = SteerMethod.Lqr;   // (this tractor steers the same whatever the style: no better, so left)
        int calm = f.Store.SmartSteering.Calm;
        f.Tuner.SetOn(true);
        var seen = new HashSet<int>();
        for (int i = 0; i < 30; i++)
        {
            f.Work(1);
            seen.Add(f.Store.SmartSteering.Calm);
        }
        f.Tuner.Close();
        TestContext.Out.WriteLine(string.Join("\n", f.Store.SmartSteering.TuneReport.Log.Select(l => OperatorText.English(l[(l.IndexOf('\t') + 1)..]))));
        Assert.That(seen.Count, Is.GreaterThan(1), "never tried");
        Assert.That(f.Store.SmartSteering.Calm, Is.EqualTo(calm).Within(2));
    }

    [Test]
    public void The_baseline_text_comes_back_and_nonsense_does_not()
    {
        var b = SteerBaseline.From(new ConfigurationStore());
        Assert.That(SteerBaseline.Load(b.Save())!.Save(), Is.EqualTo(b.Save()));
        Assert.That(SteerBaseline.Load("1;2"), Is.Null);
        Assert.That(SteerBaseline.Load(b.Save().Replace(';', 'x')), Is.Null);
        Assert.That(SteerBaseline.Load(null), Is.Null);
    }

    [Test]
    public void Writing_values_touches_only_what_differs()
    {
        var s = new ConfigurationStore();
        s.AutoSteer.DeadzoneHeading = 0.123;
        s.Guidance.GoalPointLookAheadHold = 3.33;
        var v = SteerBaseline.From(s);
        v.Kp += 3;
        int rollWrites = 0;
        s.Ahrs.PropertyChanged += (_, _) => rollWrites++;
        v.WriteTo(s);
        Assert.That(s.AutoSteer.DeadzoneHeading, Is.EqualTo(0.123));
        Assert.That(s.Guidance.GoalPointLookAheadHold, Is.EqualTo(3.33));
        Assert.That(rollWrites, Is.Zero);   // a roll zero written switches AutoSteer off
    }
}
