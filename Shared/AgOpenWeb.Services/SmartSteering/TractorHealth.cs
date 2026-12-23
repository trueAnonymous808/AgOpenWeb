// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>How a part stands.</summary>
    public static class HealthState
    {
        public const int Learning = 0, Ok = 1, Attention = 2, Problem = 3;
    }

    /// <summary>
    /// The end of the wheel angle sensor's range on each side. At its electrical end the reading stands still to the
    /// hundredth while the wheels go on turning (a mounting far off centre reaches it well before the steering stop):
    /// from there the steering is blind. Learnt from runs of a reading that does not move at all while driving, at the
    /// furthest value ever seen on that side, on at least three separate occasions.
    /// </summary>
    public sealed class WasRange
    {
        public const double SameDeg = 0.05, MinRunS = 1, MinDeg = 10, AgainDeg = 3, NearDeg = 0.3;
        public const int MinRuns = 3;

        private readonly double[] end = { double.NaN, double.NaN };   // 0 left, 1 right (absolute value)
        private readonly int[] runs = new int[2];
        private readonly bool[] been = { true, true };                // the wheels came away from the end since the last run
        private double runDeg = double.NaN, runFrom, lastT = double.NaN;

        public void Reset()
        {
            for (int i = 0; i < 2; i++) { end[i] = double.NaN; runs[i] = 0; been[i] = true; }
            runDeg = lastT = double.NaN;
        }

        public void Feed(double t, double readingDeg, bool driving)
        {
            if (double.IsNaN(readingDeg)) return;
            int side = readingDeg < 0 ? 0 : 1;
            double a = Math.Abs(readingDeg);
            // it can read further than what was taken for the end: it was not the end
            if (!double.IsNaN(end[side]) && a > end[side] + NearDeg) { end[side] = double.NaN; runs[side] = 0; been[side] = true; }
            for (int i = 0; i < 2; i++)
                if (!double.IsNaN(end[i]) && (i != side || a < end[i] - AgainDeg)) been[i] = true;

            bool joined = !double.IsNaN(lastT) && t - lastT >= 0 && t - lastT < 0.35;
            lastT = t;
            if (!driving || a < MinDeg) { runDeg = double.NaN; return; }
            if (!joined || double.IsNaN(runDeg) || Math.Abs(readingDeg - runDeg) > SameDeg)
            {
                runDeg = readingDeg;
                runFrom = t;
                return;
            }
            if (t - runFrom < MinRunS) return;
            if (double.IsNaN(end[side]) || a > end[side] + SameDeg * 2)
            {
                // further than the last one (or the first): counted from here
                end[side] = a;
                runs[side] = 1;
                been[side] = false;
            }
            else if (been[side] && Math.Abs(a - end[side]) <= SameDeg * 2)
            {
                runs[side]++;
                been[side] = false;
            }
        }

        /// <summary>The furthest the sensor reads on this side (degrees, absolute); NaN: not reached, or not sure yet.</summary>
        public double EndDeg(bool right) => runs[right ? 1 : 0] >= MinRuns ? end[right ? 1 : 0] : double.NaN;
    }

    /// <summary>
    /// Where the sensor stands with the wheels straight ahead, a value for each working day (in the module's counts, so
    /// that a new WAS zero does not matter). On a sound mounting it stays; a loose sensor or arm wanders.
    /// </summary>
    public static class ZeroHistory
    {
        public const int KeepDays = 10;

        public static List<KeyValuePair<string, int>> Parse(string line)
        {
            var list = new List<KeyValuePair<string, int>>();
            foreach (string part in (line ?? "").Split(';'))
            {
                string[] p = part.Split('=');
                if (p.Length == 2 && p[0].Length == 10 && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
                    list.Add(new KeyValuePair<string, int>(p[0], v));
            }
            return list;
        }

        /// <summary>The line with this day's value put in (the last KeepDays days are kept).</summary>
        public static string With(string line, DateTime day, int counts)
        {
            string key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var list = Parse(line).Where(p => p.Key != key).ToList();
            list.Add(new KeyValuePair<string, int>(key, counts));
            return string.Join(";", list.OrderBy(p => p.Key, StringComparer.Ordinal).Skip(Math.Max(0, list.Count - KeepDays))
                .Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));
        }

        /// <summary>How far the zero went over the kept days (degrees); NaN with fewer than two days.</summary>
        public static double WanderDeg(string line, double countsPerDegree)
        {
            var list = Parse(line);
            if (list.Count < 2 || countsPerDegree <= 0) return double.NaN;
            return (list.Max(p => p.Value) - list.Min(p => p.Value)) / countsPerDegree;
        }
    }

    /// <summary>What the tractor check looks at.</summary>
    public enum HealthCheck { SensorRange, SensorZero, ZeroWander, SensorSignal, SensorAgrees, MotorFollows, MotorSpeed, Play }

    /// <summary>One line of the tractor check: how it stands (the setup status' states), the figure and what to do.</summary>
    public sealed class HealthItem
    {
        public HealthCheck Check;
        public int State;
        public double A = double.NaN, B = double.NaN;   // the figures behind it (meaning by check)
        public double DelayS = double.NaN;              // MotorSpeed: the dead time with it
        public string Advice = "";                      // English; empty when nothing is to be done
    }

    /// <summary>
    /// Watches the steering's parts while the tractor works, and says which one looks wrong: the wheel angle sensor (its
    /// range, zero, signal, and whether it agrees with how the tractor turns by the IMU), the motor (does it move the
    /// wheels, how fast each way) and the play. It only looks: nothing is changed in the steering. Pure logic, fed at
    /// every fix.
    /// </summary>
    public sealed class TractorHealth
    {
        // the signal: faster than any steering turns, in one step
        public const double JumpDegS = 90, JumpMinDeg = 6;
        public const double WindowS = 1200;                    // jumps and refusals are counted over the last 20 minutes
        public const int JumpsAttention = 3, JumpsProblem = 10;
        // the motor: asked further than this for this long, and the wheels do not move
        public const double StuckGapDeg = 3, StuckS = 2.5, StuckMoveDeg = 0.3;
        public const int StuckAttention = 2, StuckProblem = 4;
        // the sensor against the IMU's turn
        public const double DisagreeDeg = 7, DisagreeS = 5, AgreeMaxDeg = 15;
        public const int DisagreeAttention = 2, DisagreeProblem = 4;
        public const double ZeroAttentionDeg = 1, ZeroProblemDeg = 4, WanderDeg = 1.5;
        public const double SlowDegS = 8, SlowAnswerS = 0.8, MuchPlayDeg = 1.5;
        public const double OneSided = 2.5;                    // one way so many times quicker than the other
        public const double RangeLessThanDeg = 30;             // an end inside this is worth telling
        public const double MinWatchedS = 300;                 // driving before anything is called good
        public const double SettleS = 5;                       // after new sensor values, or the module coming back

        public readonly WasRange Range = new WasRange();
        private readonly List<double> jumps = new List<double>(), refusals = new List<double>(), disagreements = new List<double>();
        private readonly List<double[]> last = new List<double[]>();   // t, reading, IMU heading (rad), speed: the last second
        private double prevT = double.NaN, prevReading, quietUntil = double.NegativeInfinity;
        private double stuckFrom = double.NaN, stuckAt, stuckSide, disagreeFrom = double.NaN;
        private bool stuckCounted, disagreeCounted, imuSeen;
        private double now;

        public double WatchedS { get; private set; }
        public double SteeredS { get; private set; }

        /// <summary>The sensor's zero, scale or side factor changed: the reading steps, and its ends are elsewhere.</summary>
        public void SensorValuesChanged(double t)
        {
            Range.Reset();
            Pause(t);
        }

        /// <summary>The readings for the next seconds say nothing (new values, the module back after a break).</summary>
        public void Pause(double t)
        {
            quietUntil = t + SettleS;
            prevT = double.NaN;
            stuckFrom = disagreeFrom = double.NaN;
            last.Clear();
        }

        public void Reset()
        {
            Range.Reset();
            jumps.Clear();
            refusals.Clear();
            disagreements.Clear();
            WatchedS = SteeredS = 0;
            imuSeen = false;
            Pause(double.NegativeInfinity);
        }

        /// <summary>One fix. askedDeg: the angle sent to the module; imuHeadingDeg NaN without an IMU.</summary>
        public void Feed(double t, double readingDeg, double askedDeg, bool autosteer, double speedMs, bool reverse,
            double imuHeadingDeg, double offsetDeg, double wheelbaseM)
        {
            now = t;
            if (double.IsNaN(readingDeg)) return;
            if (!double.IsNaN(prevT) && (t < prevT || t - prevT > 1)) Pause(t - SettleS);   // a gap: start afresh
            if (t < quietUntil) return;
            bool driving = speedMs > 0.5;
            double dt = double.IsNaN(prevT) ? 0 : t - prevT;
            if (dt > 0)
            {
                double step = Math.Abs(readingDeg - prevReading);
                if (step > JumpMinDeg && step / dt > JumpDegS) jumps.Add(t);
                if (driving)
                {
                    WatchedS += dt;
                    if (autosteer) SteeredS += dt;
                }
            }
            prevT = t;
            prevReading = readingDeg;
            Range.Feed(t, readingDeg, driving);
            Motor(t, readingDeg, askedDeg, autosteer && driving);
            Agree(t, readingDeg, imuHeadingDeg, speedMs, reverse, offsetDeg, wheelbaseM);
            foreach (List<double> l in new[] { jumps, refusals, disagreements }) l.RemoveAll(x => t - x > WindowS);
        }

        // asked well to one side the whole time, and the wheels stand still (not at the sensor's own end, where a still
        // reading says nothing about the wheels)
        private void Motor(double t, double reading, double asked, bool steering)
        {
            double gap = asked - reading;
            bool atEnd = AtEnd(reading);
            if (!steering || double.IsNaN(asked) || atEnd || Math.Abs(gap) < StuckGapDeg)
            {
                stuckFrom = double.NaN;
                return;
            }
            if (double.IsNaN(stuckFrom) || Math.Sign(gap) != stuckSide || Math.Abs(reading - stuckAt) > StuckMoveDeg)
            {
                stuckFrom = t;
                stuckAt = reading;
                stuckSide = Math.Sign(gap);
                stuckCounted = false;
            }
            else if (!stuckCounted && t - stuckFrom >= StuckS)
            {
                refusals.Add(t);
                stuckCounted = true;
            }
        }

        // big angles: an end not learnt yet stands still too, and so does the steering at its stop
        private bool AtEnd(double reading)
        {
            double a = Math.Abs(reading), e = Range.EndDeg(reading > 0);
            return a > 18 || (!double.IsNaN(e) && a > e - 1);
        }

        private void Agree(double t, double reading, double imuDeg, double speed, bool reverse, double offset, double wheelbase)
        {
            if (double.IsNaN(imuDeg) || double.IsNaN(offset) || reverse || speed < 1.2 || wheelbase < 0.5)
            {
                last.Clear();
                disagreeFrom = double.NaN;
                return;
            }
            last.Add(new[] { t, reading, imuDeg * Math.PI / 180, speed });
            while (last.Count > 2 && t - last[1][0] >= 1) last.RemoveAt(0);
            double span = t - last[0][0];
            if (span < 0.8 || span > 1.4) return;
            imuSeen = true;
            double turned = PathAhead.Wrap(last[last.Count - 1][2] - last[0][2]);
            double real = Math.Atan(turned / span * wheelbase / last.Average(x => x[3])) * 180 / Math.PI;
            double read = last.Average(x => x[1]) + offset;
            // in tight turns the tyres slip and the geometry is not that exact: only nearly straight counts, by either
            if (Math.Min(Math.Abs(real), Math.Abs(read)) > AgreeMaxDeg || AtEnd(reading) || Math.Abs(real - read) < DisagreeDeg)
            {
                disagreeFrom = double.NaN;
                return;
            }
            if (double.IsNaN(disagreeFrom))
            {
                disagreeFrom = t;
                disagreeCounted = false;
            }
            else if (!disagreeCounted && t - disagreeFrom >= DisagreeS)
            {
                disagreements.Add(t);
                disagreeCounted = true;
            }
        }

        public int Jumps => jumps.Count;
        public int Refusals => refusals.Count;
        public int Disagreements => disagreements.Count;

        private static int ByCount(int n, int attention, int problem, bool watched) =>
            n >= problem ? HealthState.Problem : n >= attention ? HealthState.Attention : watched ? HealthState.Ok : HealthState.Learning;

        /// <summary>
        /// All checks as they stand. offsetDeg: the learnt offset of the straight ahead (NaN: not learnt); wanderDeg: how
        /// far it went over the last days (NaN: not known); play: as measured (degrees; NaN: not yet); gear: the kept figures of
        /// the steering gear; signalLeftDeg, signalRightDeg: where the sensor's signal ends by its values (NaN: not known).
        /// </summary>
        public List<HealthItem> Items(double offsetDeg, double wanderDeg, double play, GearMemory gear,
            double signalLeftDeg = double.NaN, double signalRightDeg = double.NaN)
        {
            var list = new List<HealthItem>();
            HealthItem Add(HealthCheck c, int state, double a, double b, string advice)
            {
                var it = new HealthItem { Check = c, State = state, A = a, B = b, Advice = state >= HealthState.Attention ? advice : "" };
                list.Add(it);
                return it;
            }
            bool watched = WatchedS >= MinWatchedS;

            // the end as seen; until then where the signal must end (told at once, not after half a day's turns)
            double End(double seen, double signal) => double.IsNaN(seen) && signal < RangeLessThanDeg ? signal : seen;
            double left = End(Range.EndDeg(false), signalLeftDeg), right = End(Range.EndDeg(true), signalRightDeg);
            bool soon = left < RangeLessThanDeg || right < RangeLessThanDeg;   // (NaN compares false)
            Add(HealthCheck.SensorRange, soon ? HealthState.Attention : watched ? HealthState.Ok : HealthState.Learning, left, right,
                "Turn the sensor on its shaft: straight ahead should be the middle of its range");

            double off = Math.Abs(offsetDeg);
            Add(HealthCheck.SensorZero, double.IsNaN(off) ? HealthState.Learning : off > ZeroProblemDeg ? HealthState.Problem
                : off > ZeroAttentionDeg ? HealthState.Attention : HealthState.Ok, offsetDeg, double.NaN, "Set the sensor's zero again (Smart WAS)");
            Add(HealthCheck.ZeroWander, double.IsNaN(wanderDeg) ? HealthState.Learning : wanderDeg > WanderDeg ? HealthState.Attention : HealthState.Ok,
                wanderDeg, double.NaN, "The zero moves from day to day: the sensor or its arm may be loose");
            Add(HealthCheck.SensorSignal, ByCount(jumps.Count, JumpsAttention, JumpsProblem, watched), jumps.Count, double.NaN,
                "The signal jumps: check the plug, the cable and the sensor");
            Add(HealthCheck.SensorAgrees, ByCount(disagreements.Count, DisagreeAttention, DisagreeProblem, watched && imuSeen), disagreements.Count, double.NaN,
                "The tractor turns otherwise than the sensor says: check the sensor's arm");
            Add(HealthCheck.MotorFollows, ByCount(refusals.Count, StuckAttention, StuckProblem, SteeredS >= MinWatchedS), refusals.Count, double.NaN,
                "The motor does not turn the wheels: check its coupling, its power and the steering oil");

            double r = gear?.RightDegS ?? double.NaN, l = gear?.LeftDegS ?? double.NaN, delay = gear?.DelayS ?? double.NaN;
            bool oneSided = r > 0 && l > 0 && Math.Max(r, l) / Math.Min(r, l) > OneSided;
            bool slow = r < SlowDegS || l < SlowDegS || delay > SlowAnswerS;   // (NaN compares false)
            HealthItem speed = Add(HealthCheck.MotorSpeed, oneSided || slow ? HealthState.Attention : double.IsNaN(delay) || (double.IsNaN(r) && double.IsNaN(l)) ? HealthState.Learning : HealthState.Ok, l, r,
                oneSided ? "One way is much slower: check the hydraulics and the motor" : "Slow answer: check the hydraulics or the motor");
            speed.DelayS = delay;
            Add(HealthCheck.Play, double.IsNaN(play) ? HealthState.Learning : play > MuchPlayDeg ? HealthState.Attention : HealthState.Ok, play, double.NaN,
                "Much play: check the steering joints and the WAS mounting");
            return list;
        }
    }

    /// <summary>
    /// When to tell the driver: a finding that stands for a minute, each one once a day - the gauge stays in the window,
    /// the message does not nag.
    /// </summary>
    public sealed class HealthMessages
    {
        public const double HoldS = 60;
        private readonly Dictionary<HealthCheck, double> since = new Dictionary<HealthCheck, double>();
        private readonly Dictionary<HealthCheck, string> told = new Dictionary<HealthCheck, string>();

        /// <summary>The finding to tell now (the worst one first), or null.</summary>
        public HealthItem Next(double t, DateTime day, IEnumerable<HealthItem> items)
        {
            string today = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            HealthItem pick = null;
            foreach (HealthItem it in items)
            {
                if (it.State < HealthState.Attention) { since.Remove(it.Check); continue; }
                if (!since.TryGetValue(it.Check, out double from) || from > t) since[it.Check] = from = t;
                if (t - from < HoldS || (told.TryGetValue(it.Check, out string d) && d == today)) continue;
                if (pick == null || it.State > pick.State) pick = it;
            }
            if (pick != null) told[pick.Check] = today;
            return pick;
        }
    }
}
