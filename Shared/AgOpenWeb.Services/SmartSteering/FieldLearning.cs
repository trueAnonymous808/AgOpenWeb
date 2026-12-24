// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// Learning on the field (iterative learning control): where the tractor ran off the line before - a slope, a rut,
    /// a wet patch - is remembered in 3 m cells for each driving direction, and next time the steering is moved to the
    /// other side in advance by as much. Each pass learns a part of what is left, so a repeating error fades away over
    /// a few passes, while a one-off one hardly moves it.
    /// </summary>
    public sealed class FieldLearning
    {
        /// <summary>
        /// The learnt shift as the guidance gets it: the places are learnt each on its own, and from one to the next it may
        /// differ by centimetres - moved over evenly, never a jerk at the edge of a place, also when it is switched off.
        /// </summary>
        public sealed class Easing
        {
            public const double Ms = 0.1;      // how fast the learnt shift may change (m/s)
            private double eased, easedT = double.NaN;

            /// <summary>The shift for this fix (m), towards the one learnt for the place.</summary>
            public double Next(double t, double shiftM)
            {
                double dt = double.IsNaN(easedT) ? 0 : Math.Max(0, Math.Min(0.5, t - easedT));
                easedT = t;
                double step = Ms * dt;
                eased += Math.Max(-step, Math.Min(step, shiftM - eased));
                return eased;
            }

            /// <summary>No line held: the next one begins without a shift.</summary>
            public void Anew()
            {
                eased = 0;
                easedT = double.NaN;
            }
        }

        public const double CellM = 3;
        public const int Directions = 8;
        public double Gain = 0.03;         // a fix's share (about a third of the error a pass at work speed)
        public double MaxShiftM = 0.3;

        private readonly Dictionary<long, double[]> cells = new Dictionary<long, double[]>();   // shift (m), fixes learnt

        private readonly object sync = new object();   // the GPS cycle learns, the host loop saves

        public int Count { get { lock (sync) return cells.Count; } }
        public bool Dirty { get; private set; }

        public void Clear()
        {
            lock (sync)
            {
                cells.Clear();
                Dirty = true;
            }
        }

        private static long Key(double east, double north, double headingRad)
        {
            long x = (long)Math.Floor(east / CellM) & 0xFFFFFF, y = (long)Math.Floor(north / CellM) & 0xFFFFFF;
            double h = headingRad % (2 * Math.PI);
            if (h < 0) h += 2 * Math.PI;
            long d = (long)Math.Round(h / (2 * Math.PI / Directions)) % Directions;
            return (x << 28) | (y << 4) | d;
        }

        /// <summary>The shift (m, + right) learnt for this place and direction; 0 where nothing was learnt.</summary>
        public double ShiftAt(double east, double north, double headingRad)
        {
            lock (sync) return cells.TryGetValue(Key(east, north, headingRad), out double[] c) ? c[0] : 0;
        }

        /// <summary>
        /// One fix on the line: how far the tractor really ran off it (m, + right) with the shift it had. The place's
        /// shift moves towards the error, so next time the steering keeps it on the line.
        /// </summary>
        public void Learn(double east, double north, double headingRad, double offLineM)
        {
            if (double.IsNaN(offLineM) || Math.Abs(offLineM) > 1) return;
            long k = Key(east, north, headingRad);
            lock (sync)
            {
                if (!cells.TryGetValue(k, out double[] c)) cells[k] = c = new double[2];
                c[0] = Math.Max(-MaxShiftM, Math.Min(MaxShiftM, c[0] + Gain * offLineM));
                c[1]++;
                Dirty = true;
            }
        }

        /// <summary>Writes it to a file; a power cut leaves the one before.</summary>
        public void Save(string path)
        {
            var c = CultureInfo.InvariantCulture;
            var text = new System.Text.StringBuilder("key;shift;fixes\n");
            lock (sync)
            {
                foreach (var kv in cells) text.Append(kv.Key.ToString(c)).Append(';').Append(kv.Value[0].ToString("0.0000", c)).Append(';').Append(kv.Value[1].ToString("0", c)).Append('\n');
                Dirty = false;
            }
            try { Storage.AtomicJsonFile.WriteAtomic(path, text.ToString()); }
            catch { Dirty = true; throw; }
        }

        public void Load(string path)
        {
            lock (sync)
            {
                cells.Clear();
                Dirty = false;
                if (File.Exists(path)) Read(path);
            }
        }

        private void Read(string path)
        {
            var c = CultureInfo.InvariantCulture;
            bool first = true;
            foreach (string line in File.ReadLines(path))
            {
                if (first) { first = false; continue; }
                string[] p = line.Split(';');
                if (p.Length < 3) continue;
                if (long.TryParse(p[0], NumberStyles.Integer, c, out long k) && double.TryParse(p[1], NumberStyles.Float, c, out double s)
                    && double.TryParse(p[2], NumberStyles.Float, c, out double n))
                    cells[k] = new[] { s, n };
            }
        }
    }
}
