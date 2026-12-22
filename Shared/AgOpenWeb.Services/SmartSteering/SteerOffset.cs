// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The hybrid method's own steering offset (a slope, a sensor zero a little off): learnt slowly
    /// from the offset the wheels needed, held within a limit.
    /// </summary>
    public static class SteerOffset
    {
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
        /// (new - old) / counts per degree at the same wheel position (both firmware branches add wasOffset / cpd),
        /// so the offset moves the other way and the wheels' real straight ahead stays where it was.
        /// </summary>
        public static double AfterZeroChange(double biasDeg, int oldCounts, int newCounts, int cpd)
        {
            if (cpd <= 0 || newCounts == oldCounts) return biasDeg;
            return Clamp(biasDeg - (newCounts - oldCounts) / (double)cpd);
        }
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
}
