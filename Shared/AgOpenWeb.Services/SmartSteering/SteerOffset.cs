// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The hybrid method's own steering offset (a slope, a sensor zero a little off): learnt slowly
    /// from the offset the wheels needed, held within a limit.
    /// </summary>
    public static class SteerOffset
    {
        /// <summary>
        /// The angle to ask for (degrees) with the offset the models have learnt taken off. They have it in their own angle;
        /// Pure Pursuit, which drives the U-turn, the contour and reversing for them, does not: 3 degrees the sensor is out put
        /// it 20 cm beside the turn.
        /// </summary>
        public static double OnAngle(double deg, bool byModel, bool modelsSteer, double biasDeg) =>
            byModel || !modelsSteer ? deg : deg - biasDeg;

        /// <summary>Largest own offset in either direction (degrees).</summary>
        public const double MaxDeg = 10;

        /// <summary>Wheels within this of straight ahead (as the own offset corrects them) count as driving straight.</summary>
        public const double StraightDeg = 4;

        /// <summary>One learning step towards the measured offset; the step is dt/tau of the way, at most all of it.</summary>
        public static double Learn(double biasDeg, double offsetDeg, double dt, double tau)
        {
            return biasDeg + (offsetDeg - biasDeg) * Math.Min(1, dt / tau);
        }

        public static double Clamp(double deg)
        {
            if (double.IsNaN(deg)) return 0;
            return Math.Max(-MaxDeg, Math.Min(MaxDeg, deg));
        }

        /// <summary>Further than this nobody takes the wheels for straight: the sensor itself stands elsewhere than it did.</summary>
        public const double SensorMovedDeg = 5;

        /// <summary>
        /// The offset after the zero was set anew by more than <see cref="SensorMovedDeg"/>. An offset that then would stand far
        /// off says nothing any more (the sensor was turned or fitted anew, or nothing was learnt yet): the new zero counts and
        /// the rest is learnt from there. Moved with the zero it would stand at its limit, 10 degrees wrong.
        /// </summary>
        public static double AfterSensorMoved(double biasDeg, int oldCounts, int newCounts, int cpd, int ackPercent = 100, int scale = 1)
        {
            if (cpd <= 0) return biasDeg;
            double after = -WasZeroMath.ReadingAfter(-biasDeg, oldCounts, newCounts, cpd, ackPercent, scale);
            return Math.Abs(after) > SensorMovedDeg ? 0 : after;
        }

        /// <summary>Roll within this counts as level ground (degrees).</summary>
        public const double LevelRollDeg = 2;

        /// <summary>
        /// Whether a sample may teach the offset. Narrow branch: the wheels straight ahead as the offset corrects
        /// them (the real angle is reading + offset). Wide branch: a reading still within the range the offset may
        /// grow into (a zero 7 degrees off reads -7 to drive straight, the narrow branch alone could never start
        /// learning it) - but only on nearly level ground (on a slope the wheels sit crabbed uphill, and that flips
        /// on the pass back) and with the wheels steady (not a steering transient). rollDeg: 88888 or NaN, no sensor.
        /// </summary>
        public static bool CanLearn(double wheelsDeg, double biasDeg, double rollDeg, bool wheelsSteady, out bool wide)
        {
            wide = false;
            if (double.IsNaN(wheelsDeg)) return false;
            if (Math.Abs(wheelsDeg + biasDeg) < StraightDeg) return true;
            bool level = double.IsNaN(rollDeg) || rollDeg == 88888 || Math.Abs(rollDeg) < LevelRollDeg;
            wide = Math.Abs(wheelsDeg) < MaxDeg + 2 && level && wheelsSteady;
            return wide;
        }

        /// <summary>The learning time constant (s): quick (1 s) after a sensor change, but never on the wide branch.</summary>
        public static double Tau(bool quickWindow, bool wide) => quickWindow && !wide ? 1.0 : 5.0;

        /// <summary>
        /// The offset after the sensor zero (wasOffset, counts) changed: the module's reading moves by
        /// (new - old) / counts per degree at the same wheel position (both firmware branches add wasOffset / cpd; times
        /// Ackermann on the left side), so the offset moves the other way and the wheels' real straight ahead stays where it was.
        /// </summary>
        public static double AfterZeroChange(double biasDeg, int oldCounts, int newCounts, int cpd, int ackPercent = 100, int scale = 1)
        {
            if (cpd <= 0 || newCounts == oldCounts) return biasDeg;
            return Clamp(-WasZeroMath.ReadingAfter(-biasDeg, oldCounts, newCounts, cpd, ackPercent, scale));
        }

        /// <summary>
        /// The offset after the sensor's scale (counts per degree, Ackermann) changed: straight ahead the module reads
        /// -offset, and that reading is scaled with the rest.
        /// </summary>
        public static double AfterScaleChange(double biasDeg, double oldCpd, double newCpd, int oldAckPercent, int newAckPercent, int scale) =>
            Clamp(-WasZeroMath.ReadingAfterScale(-biasDeg, oldCpd, newCpd, oldAckPercent, newAckPercent, scale));
    }
}

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// A short history of the wheel angle: steady when the reading is within 0.5 degrees of the one 1 s earlier.
    /// </summary>
    public sealed class WheelSteady
    {
        public const double BackS = 1, MaxMoveDeg = 0.5;

        private readonly System.Collections.Generic.List<(double T, double Deg)> history = new();

        public void Reset() => history.Clear();

        public void Add(double t, double wheelsDeg)
        {
            if (double.IsNaN(wheelsDeg)) return;
            if (history.Count > 0 && t < history[history.Count - 1].T) history.Clear();   // the clock went back
            history.Add((t, wheelsDeg));
            while (history.Count > 2 && t - history[1].T >= BackS) history.RemoveAt(0);
            while (history.Count > 0 && t - history[0].T > 3 * BackS) history.RemoveAt(0);   // a gap: nothing old
        }

        public bool IsSteady(double t, double wheelsDeg)
        {
            // the latest reading at least 1 s back (not more than 1.5 s: across a gap it says nothing)
            for (int i = history.Count - 1; i >= 0; i--)
            {
                double age = t - history[i].T;
                if (age < BackS - 1e-6) continue;
                return age <= 1.5 * BackS && Math.Abs(wheelsDeg - history[i].Deg) <= MaxMoveDeg;
            }
            return false;
        }
    }

    /// <summary>
    /// Whether the tractor goes nearly straight, for learning the own offset. Judged by the turning over the last second:
    /// a heading comes in steps of 0.1 degrees or with noise, and judged by each reading alone a gentle bend had its
    /// quicker readings left out and the slower ones learnt - a bend of 60 to 200 m radius then taught an offset up to
    /// 2 degrees wrong, taken along onto the straight. A jump of the heading is still left out, to both sides alike.
    /// </summary>
    public sealed class TurnGate
    {
        public const double BackS = 1, MinS = 0.45, MaxTurn = 0.03, MaxJump = 0.06;   // s, s, rad/s, rad/s

        private readonly System.Collections.Generic.List<double[]> history = new System.Collections.Generic.List<double[]>();   // time, heading (unwrapped)

        public void Reset() => history.Clear();

        /// <summary>One heading (radians). True: nearly straight; turn is then the turning since the last one (rad/s).</summary>
        public bool Straight(double t, double headingRad, out double turn)
        {
            turn = 0;
            if (double.IsNaN(headingRad)) { history.Clear(); return false; }
            if (history.Count > 0)
            {
                double[] last = history[history.Count - 1];
                double dt = t - last[0];
                if (dt >= 0 && dt <= 0.04) return false;   // the same fix again (the hybrid asks twice)
                if (dt < 0 || dt >= 0.5) history.Clear();
                else
                {
                    double step = Math.IEEERemainder(headingRad - last[1], 2 * Math.PI);
                    turn = step / dt;
                    headingRad = last[1] + step;
                }
            }
            history.Add(new[] { t, headingRad });
            while (history.Count > 2 && t - history[0][0] > BackS + 0.05) history.RemoveAt(0);
            double over = t - history[0][0];
            if (over < MinS) return false;
            double mean = (headingRad - history[0][1]) / over;
            return Math.Abs(mean) < MaxTurn && Math.Abs(turn - mean) < MaxJump;
        }
    }

    /// <summary>
    /// How quickly the own offset is learnt. In calm driving slowly: every little steering movement is mistaken for
    /// offset, and learnt in 5 s it makes the tractor weave (simulated with a slow motor: up to a fifth wider). Where the offset
    /// needed stays clearly beside the learnt one (a slope begins, the start with an unknown zero): as quickly as before.
    /// A new pass needs another offset than the last one (the slope and the implement pull to the other side), by 0.3 to 0.4
    /// degrees on the field recordings of Dec 2026: at its beginning what is measured counts nearly at once, then less and less.
    /// The turning must be measured well for that: a heading worked out from the places driven over (no IMU, one antenna) teaches
    /// as slowly as ever.
    /// </summary>
    public sealed class OffsetPace
    {
        public const double CalmS = 8, NoisyCalmS = 15, FilterS = 3, OffDeg = 0.3, StartS = 1;
        private double off, learnt;

        /// <summary>The heading comes from the receiver's places alone.</summary>
        public bool Noisy { get; set; }

        /// <summary>A pass begins: what the last one taught says little.</summary>
        public void Begin() => learnt = 0;

        /// <param name="offDeg">The offset just measured minus the learnt one.</param>
        public double Tau(double offDeg, double dt, bool quickWindow, bool wide)
        {
            double quick = SteerOffset.Tau(quickWindow, wide);
            off += (offDeg - off) * Math.Min(1, dt / FilterS);
            if (quickWindow || wide) return quick;
            learnt += dt;
            // from once to twice the limit it goes over from calm to quick
            double share = Math.Max(0, Math.Min(1, Math.Abs(off) / OffDeg - 1));
            double calm = Noisy ? NoisyCalmS : CalmS, tau = calm + (quick - calm) * share;
            return Noisy ? tau : Math.Min(StartS + learnt, tau);
        }
    }
}
