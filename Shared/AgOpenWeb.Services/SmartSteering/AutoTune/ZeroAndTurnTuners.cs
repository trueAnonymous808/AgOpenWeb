// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>
    /// Roll sensor zero from passes driven both ways over the same ground: the slope's roll changes sign with the
    /// direction, an error of the zero does not. Per 10 m cell the mean roll one way and the other way are averaged:
    /// what is left is the zero error. A zero 1° off puts a 3 m high antenna 5 cm to the side - gaps and overlaps
    /// between passes the GPS itself cannot see.
    /// Neighbouring cells of one pass lean the same way, so twenty of them are one opinion, not twenty: on the Dec 2026
    /// recordings a judgement after 20 cells strayed up to 1.1° while the whole day said 0.1°. So the cells are taken in
    /// blocks, and the zero moves only when the blocks agree on it far beyond their own scatter.
    /// </summary>
    public class RollZeroTune
    {
        public const double CellM = 10, SampleEveryM = 1;
        public const int MinPerSide = 3, MaxCells = 20000;
        public const int Block = 20, MinBlocks = 4, MinPairs = Block * MinBlocks;   // the normal judgement ...
        public const double SureSe = 4, MinStepDeg = 0.2;
        public const int BigBlock = 10, MinBigBlocks = 4;                           // ... and the quick one, of a big error
        public const double BigSureSe = 5, BigStepDeg = 0.8;
        private const int KeepPairs = 240;                                          // the last ones judged by: a box that was pushed over must not be outvoted by the hours before

        private class Cell
        {
            public double RefHeading;
            public double SumA, SumB;
            public int CountA, CountB;
            public bool Listed;
            public double Error => (SumA / CountA + SumB / CountB) / 2;
        }

        private readonly Dictionary<long, Cell> cells = new Dictionary<long, Cell>();
        private readonly List<Cell> both = new List<Cell>();   // the cells driven both ways, as they came
        private double zeroNow = double.NaN;
        private double lastE = double.NaN, lastN, run;
        private readonly object sync = new object();

        public void Reset()
        {
            lock (sync) { cells.Clear(); both.Clear(); zeroNow = double.NaN; lastE = double.NaN; run = 0; }
        }

        /// <summary>
        /// The zero in use now, before each sample: when it was changed - by whomever - what was collected is counted
        /// over to the new one instead of being thrown away.
        /// </summary>
        public void ZeroIs(double rollZero)
        {
            lock (sync)
            {
                if (rollZero == zeroNow) return;
                double moved = double.IsNaN(zeroNow) ? 0 : rollZero - zeroNow;
                zeroNow = rollZero;
                foreach (Cell c in cells.Values)
                {
                    c.SumA -= moved * c.CountA;
                    c.SumB -= moved * c.CountB;
                }
            }
        }

        /// <summary>One fix while autosteer holds a line; heading in radians, roll in degrees (zero already taken off).</summary>
        public void AddSample(double east, double north, double heading, double rollDeg, bool onLine)
        {
            lock (sync)
            {
                // no IMU (88888) or a reading no slope gives: not a roll to learn from
                if (!onLine || !SideHillTune.RollValid(rollDeg)) { lastE = double.NaN; return; }
                if (double.IsNaN(lastE)) { lastE = east; lastN = north; run = 0; return; }
                run += Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                lastE = east;
                lastN = north;
                if (run < SampleEveryM) return;
                run = 0;

                long key = ((long)Math.Floor(east / CellM) << 32) ^ (uint)(int)Math.Floor(north / CellM);
                Cell c;
                if (!cells.TryGetValue(key, out c))
                {
                    if (cells.Count >= MaxCells) return;
                    c = new Cell { RefHeading = heading };
                    cells[key] = c;
                }
                double diff = Math.Abs(Math.IEEERemainder(heading - c.RefHeading, 2 * Math.PI)) * 180 / Math.PI;
                if (diff < 30) { c.SumA += rollDeg; c.CountA++; }
                else if (diff > 150) { c.SumB += rollDeg; c.CountB++; }
                if (!c.Listed && c.CountA >= MinPerSide && c.CountB >= MinPerSide)
                {
                    c.Listed = true;
                    both.Add(c);
                    if (both.Count > KeepPairs) both.RemoveAt(0);
                }
            }
        }

        /// <summary>The zero error (degrees, median over the cells driven both ways), its spread and how many cells.</summary>
        public void Measure(out double errorDeg, out double spreadDeg, out int pairs)
        {
            lock (sync)
            {
                var errors = new List<double>();
                foreach (Cell c in both) errors.Add(c.Error);
                pairs = errors.Count;
                errorDeg = 0;
                spreadDeg = 0;
                if (pairs == 0) return;
                errors.Sort();
                errorDeg = errors[pairs / 2];
                var dev = new List<double>();
                foreach (double e in errors) dev.Add(Math.Abs(e - errorDeg));
                dev.Sort();
                spreadDeg = dev[pairs / 2];
            }
        }

        // the mean of the blocks' medians and its standard error; false: too few blocks
        private bool Blocks(int size, int min, out double mean, out double error)
        {
            mean = error = 0;
            int n = both.Count / size;
            if (n < min) return false;
            var medians = new double[n];
            var one = new double[size];
            for (int b = 0; b < n; b++)
            {
                for (int i = 0; i < size; i++) one[i] = both[b * size + i].Error;
                Array.Sort(one);
                medians[b] = one[size / 2];
                mean += medians[b] / n;
            }
            double sq = 0;
            foreach (double m in medians) sq += (m - mean) * (m - mean);
            error = Math.Sqrt(sq / (n - 1) / n);
            return true;
        }

        /// <summary>The roll zero to use: the zero error moves into the zero (the sensor reading has it taken off).</summary>
        public TuneVerdict Recommend(double rollZero, out double newRollZero)
        {
            newRollZero = rollZero;
            lock (sync)
            {
                // (measured with zeroNow taken off, which may not be the zero asked about any more)
                double since = double.IsNaN(zeroNow) ? 0 : rollZero - zeroNow;
                bool enough = Blocks(Block, MinBlocks, out double error, out double se);
                error -= since;
                if (!(enough && Math.Abs(error) >= Math.Max(MinStepDeg, SureSe * se)))
                {
                    bool quick = Blocks(BigBlock, MinBigBlocks, out error, out se);
                    error -= since;
                    if (!(quick && Math.Abs(error) >= Math.Max(BigStepDeg, BigSureSe * se)))
                        return enough ? TuneVerdict.Good : TuneVerdict.Collecting;
                }
                newRollZero = Math.Round(rollZero + error, 2);
                return TuneVerdict.RollZeroOff;
            }
        }
    }

    /// <summary>
    /// The acquire factor (the look-ahead when far off the line, as a share of the normal one), from coming onto a
    /// line from more than 40 cm off: shooting past it wants a bigger factor, creeping onto it a smaller one.
    /// </summary>
    public class AcquireTune
    {
        public const double SampleEveryM = 0.5, FarM = 0.4, OnM = 0.05, WatchM = 20;
        public const int MinEvents = 5, KeepEvents = 12;
        public const double OvershootM = 0.08, CleanM = 0.03, SlowM = 25, Step = 0.05;

        private enum Phase { Idle, Far, Coming, Watching }
        private Phase phase = Phase.Idle;
        private int side;
        private double comingFrom, cameOver, watchFrom, peak, run, lastE = double.NaN, lastN;
        private readonly List<double> distances = new List<double>(), overshoots = new List<double>();
        private readonly object sync = new object();

        public int Events { get { lock (sync) return distances.Count; } }

        public void Reset()
        {
            lock (sync) { distances.Clear(); overshoots.Clear(); phase = Phase.Idle; lastE = double.NaN; }
        }

        public void AddSample(double east, double north, double offLineM, bool onLine)
        {
            lock (sync)
            {
                if (!onLine) { phase = Phase.Idle; lastE = double.NaN; return; }
                if (double.IsNaN(lastE)) { lastE = east; lastN = north; return; }
                double step = Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                if (step < SampleEveryM) return;
                run += step;
                lastE = east;
                lastN = north;
                double off = Math.Abs(offLineM);
                int s = Math.Sign(offLineM);

                switch (phase)
                {
                    case Phase.Idle:
                        if (off > FarM) { phase = Phase.Far; side = s; }
                        break;
                    case Phase.Far:
                        if (off <= FarM) { phase = Phase.Coming; comingFrom = run; }
                        break;
                    case Phase.Coming:
                        if (off > FarM) { phase = Phase.Far; side = s; }
                        else if (off < OnM || (s != 0 && s != side))
                        {
                            cameOver = run - comingFrom;   // counted once the watch after it is over
                            phase = Phase.Watching;
                            watchFrom = run;
                            peak = 0;
                        }
                        break;
                    case Phase.Watching:
                        if (s == -side) peak = Math.Max(peak, off);   // past the line, on the other side
                        if (run - watchFrom >= WatchM)
                        {
                            distances.Add(cameOver);
                            overshoots.Add(peak);
                            if (distances.Count > KeepEvents) { distances.RemoveAt(0); overshoots.RemoveAt(0); }
                            phase = Phase.Idle;
                        }
                        break;
                }
            }
        }

        public void Measure(out double overshootM, out double distanceM, out int events)
        {
            lock (sync)
            {
                events = overshoots.Count;
                overshootM = Median(overshoots);
                distanceM = Median(distances);
            }
        }

        public TuneVerdict Recommend(double factor, double min, double max, out double newFactor)
        {
            newFactor = factor;
            Measure(out double overshoot, out double distance, out int events);
            if (events < MinEvents) return TuneVerdict.Collecting;
            if (overshoot > OvershootM && factor < max)
            {
                newFactor = Math.Min(max, Math.Round(factor + Step, 2));
                return TuneVerdict.AcquireOvershoots;
            }
            if (distance > SlowM && overshoot < CleanM && factor > min)
            {
                newFactor = Math.Max(min, Math.Round(factor - Step, 2));
                return TuneVerdict.AcquireSlow;
            }
            return TuneVerdict.Good;
        }

        internal static double Median(List<double> values)
        {
            if (values.Count == 0) return 0;
            var sorted = new List<double>(values);
            sorted.Sort();
            return sorted[sorted.Count / 2];
        }
    }

    /// <summary>
    /// The pure pursuit integral gain from long straight runs: staying off to one side wants more, a slow wave across
    /// the line (the integral winding up) wants less.
    /// </summary>
    public class IntegralTune
    {
        public const double SampleEveryM = 0.5, BandM = 0.01;
        public const int MinSamples = 300, MaxSamples = 400;     // 150 m to judge, the last 200 m kept
        public const double BiasM = 0.02, WaveRmsM = 0.03, WaveMinPer100m = 1, WaveMaxPer100m = 6;

        private readonly List<double> offsets = new List<double>();
        private double lastE = double.NaN, lastN, run;
        private readonly object sync = new object();

        public int Count { get { lock (sync) return offsets.Count; } }

        public void Reset() { lock (sync) { offsets.Clear(); lastE = double.NaN; run = 0; } }

        public void AddSample(double east, double north, double offLineM, bool onLine)
        {
            lock (sync)
            {
                if (!onLine) { lastE = double.NaN; return; }
                if (double.IsNaN(lastE)) { lastE = east; lastN = north; run = 0; return; }
                run += Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                lastE = east;
                lastN = north;
                if (run < SampleEveryM) return;
                run = 0;
                offsets.Add(offLineM);
                if (offsets.Count > MaxSamples) offsets.RemoveAt(0);
            }
        }

        public void Measure(out double meanM, out double rmsM, out double crossingsPer100m)
        {
            lock (sync)
            {
                meanM = rmsM = crossingsPer100m = 0;
                if (offsets.Count == 0) return;
                double sum = 0, sq = 0;
                int side = 0, crossings = 0;
                foreach (double x in offsets)
                {
                    sum += x;
                    sq += x * x;
                    int s = x > BandM ? 1 : x < -BandM ? -1 : 0;
                    if (s != 0)
                    {
                        if (side != 0 && s != side) crossings++;
                        side = s;
                    }
                }
                meanM = sum / offsets.Count;
                rmsM = Math.Sqrt(sq / offsets.Count);
                crossingsPer100m = crossings / (offsets.Count * SampleEveryM / 100);
            }
        }

        public TuneVerdict Recommend(double gain, double min, double max, out double newGain)
        {
            newGain = gain;
            if (Count < MinSamples) return TuneVerdict.Collecting;
            Measure(out double mean, out double rms, out double crossings);
            if (Math.Abs(mean) > BiasM && gain < max)
            {
                newGain = Math.Min(max, gain < 0.05 ? 0.1 : Math.Round(gain * 1.25, 2));
                return TuneVerdict.StaysToOneSide;
            }
            if (gain > min && rms > WaveRmsM && crossings >= WaveMinPer100m && crossings <= WaveMaxPer100m)
            {
                newGain = Math.Max(min, Math.Round(gain * 0.8, 2));
                return TuneVerdict.IntegralWaves;
            }
            return TuneVerdict.Good;
        }
    }

    /// <summary>
    /// U-turn compensation from how the tractor comes onto the next line after a U-turn: shooting across it wants
    /// less compensation, ending wide and creeping onto it wants more.
    /// </summary>
    public class UTurnTune
    {
        public const double SampleEveryM = 0.5, WatchM = 20, CrossM = 0.03, OvershootM = 0.08, WideM = 0.15, Step = 0.1;
        public const double TakenOverM = 10;   // driven this far after the turn without autosteer on the line: taken over by hand
        public const int MinTurns = 4, KeepTurns = 10;

        public enum Outcome { Fine, Over, Wide }

        private bool turning, watching, crossed, spoiled;
        private int startSide;
        private double firstOff, peak, run, offRun, lastE = double.NaN, lastN;
        private readonly List<Outcome> outcomes = new List<Outcome>();
        private readonly object sync = new object();

        public int Turns { get { lock (sync) return outcomes.Count; } }

        public void Reset() { lock (sync) { outcomes.Clear(); turning = watching = spoiled = false; lastE = double.NaN; } }

        /// <summary>
        /// One fix: inTurn while the U-turn is driven, onLine while autosteer holds the line after it. goodData false
        /// (the good-data rule, CFixDataGate) anywhere in the turn or in the watch after it: that turn is not counted.
        /// </summary>
        public void AddSample(double east, double north, double offLineM, bool inTurn, bool onLine, bool goodData = true)
        {
            lock (sync)
            {
                if (inTurn)
                {
                    if (!turning) spoiled = false;   // a new turn
                    if (!goodData) spoiled = true;
                    turning = true;
                    watching = false;
                    lastE = double.NaN;
                    offRun = 0;
                    return;
                }
                if (!goodData)
                {
                    // the turn or its watch saw bad data: what follows says nothing reliable of the turn
                    if (turning) spoiled = true;
                    watching = false;
                    return;
                }
                if (turning && !onLine)
                {
                    // the turn is over but autosteer does not hold the next line (yet): a fix or two is the line being
                    // picked up; longer, the driver took over and wherever autosteer comes back says nothing of the turn
                    if (!double.IsNaN(lastE)) offRun += Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                    lastE = east;
                    lastN = north;
                    if (offRun > TakenOverM) turning = false;
                    return;
                }
                if (turning && onLine)
                {
                    if (spoiled)
                    {
                        turning = false;
                        return;
                    }
                    // the turn has just ended: watch the next 20 m
                    turning = false;
                    watching = true;
                    crossed = false;
                    firstOff = offLineM;
                    startSide = Math.Sign(offLineM);
                    peak = 0;
                    run = 0;
                    lastE = east;
                    lastN = north;
                    return;
                }
                if (!watching) return;
                if (!onLine) { watching = false; return; }
                run += Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                lastE = east;
                lastN = north;
                if (startSide != 0 && Math.Sign(offLineM) == -startSide && Math.Abs(offLineM) > CrossM) crossed = true;
                if (crossed) peak = Math.Max(peak, Math.Abs(offLineM));
                if (run < WatchM) return;

                watching = false;
                Outcome o = crossed && peak > OvershootM ? Outcome.Over : !crossed && Math.Abs(firstOff) > WideM ? Outcome.Wide : Outcome.Fine;
                outcomes.Add(o);
                if (outcomes.Count > KeepTurns) outcomes.RemoveAt(0);
            }
        }

        public void Measure(out int over, out int wide, out int turns)
        {
            lock (sync)
            {
                over = wide = 0;
                foreach (Outcome o in outcomes)
                {
                    if (o == Outcome.Over) over++;
                    else if (o == Outcome.Wide) wide++;
                }
                turns = outcomes.Count;
            }
        }

        public TuneVerdict Recommend(double comp, double min, double max, out double newComp)
        {
            newComp = comp;
            Measure(out int over, out int wide, out int turns);
            if (turns < MinTurns) return TuneVerdict.Collecting;
            if (over * 10 >= turns * 6 && comp > min)
            {
                newComp = Math.Max(min, Math.Round(comp - Step, 1));
                return TuneVerdict.TurnOvershoots;
            }
            if (wide * 10 >= turns * 6 && comp < max)
            {
                newComp = Math.Min(max, Math.Round(comp + Step, 1));
                return TuneVerdict.TurnEndsWide;
            }
            return TuneVerdict.Good;
        }
    }

    /// <summary>
    /// IMU fusion (single antenna): how fast the IMU heading is pulled to the GPS heading. Too fast, the GPS heading's
    /// noise comes through; too slow, the IMU's drift stays in. Measured straight on a line above 5 km/h: the noise of
    /// the GPS heading from fix to fix, and how far the fused heading stays off the GPS heading on average. A step up lets
    /// more noise through and a step down more drift, so it is made only where the two together clearly get smaller:
    /// judged each by its own limit they took turns (up to 44 steps in a day on the Dec 2026 recordings, about the best value).
    /// </summary>
    public class FusionTune
    {
        public const int MinSamples = 600, MaxSamples = 1200;
        public const double WorthDeg = 0.15;     // the heading's error from both together: smaller is left alone
        public const double WorthShare = 0.9;    // and a step must leave at most this much of it
        public const double MuchNoiseDeg = 0.3, WorthShareNoisy = 0.95;   // this much noise getting through: less will do

        private readonly List<double> steps = new List<double>(), offsets = new List<double>();
        private double lastGps = double.NaN;
        private readonly object sync = new object();

        public int Count { get { lock (sync) return offsets.Count; } }

        public void Reset() { lock (sync) { steps.Clear(); offsets.Clear(); lastGps = double.NaN; } }

        /// <summary>One fix: GPS heading and fused heading in radians.</summary>
        public void AddSample(double gpsHeading, double fusedHeading, bool straightOnLine)
        {
            lock (sync)
            {
                if (!straightOnLine) { lastGps = double.NaN; return; }
                if (!double.IsNaN(lastGps))
                {
                    steps.Add(Wrap(gpsHeading - lastGps) * 180 / Math.PI);
                    if (steps.Count > MaxSamples) steps.RemoveAt(0);
                }
                lastGps = gpsHeading;
                offsets.Add(Wrap(fusedHeading - gpsHeading) * 180 / Math.PI);
                if (offsets.Count > MaxSamples) offsets.RemoveAt(0);
            }
        }

        /// <summary>GPS heading noise (degrees, one fix), and the drift: the RMS of the fused-minus-GPS offset's means over 10 s blocks.</summary>
        public void Measure(out double noiseDeg, out double driftDeg)
        {
            lock (sync)
            {
                noiseDeg = driftDeg = 0;
                if (steps.Count > 10)
                {
                    double sq = 0;
                    foreach (double s in steps) sq += s * s;
                    noiseDeg = Math.Sqrt(sq / steps.Count) / Math.Sqrt(2);
                }
                const int block = 100;
                double sumSq = 0;
                int blocks = 0;
                for (int i = 0; i + block <= offsets.Count; i += block, blocks++)
                {
                    double sum = 0;
                    for (int j = i; j < i + block; j++) sum += offsets[j];
                    sumSq += sum / block * (sum / block);
                }
                if (blocks > 0) driftDeg = Math.Sqrt(sumSq / blocks);
            }
        }

        public TuneVerdict Recommend(double weight, double min, double max, out double newWeight)
        {
            newWeight = weight;
            if (Count < MinSamples) return TuneVerdict.Collecting;
            Measure(out double noise, out double drift);
            // the error with another weight: the drift stays in so much longer the smaller it is; of the GPS noise about
            // the square root of half the weight gets through the filter
            double Error(double w)
            {
                double stays = drift * weight / w;
                return Math.Sqrt(stays * stays + noise * noise * w / 2);
            }
            double now = Error(weight);
            if (weight <= 0 || now <= WorthDeg) return TuneVerdict.Good;
            double faster = Math.Min(max, Math.Max(weight + 0.001, Math.Round(weight * 1.25, 3)));   // (0.002 would round to itself)
            double slower = Math.Max(min, Math.Round(weight * 0.8, 3));
            if (faster > weight && Error(faster) < WorthShare * now)
            {
                newWeight = faster;
                return TuneVerdict.FusionDrifts;
            }
            bool muchNoise = noise * Math.Sqrt(weight / 2) > MuchNoiseDeg;
            if (slower < weight && Error(slower) < (muchNoise ? WorthShareNoisy : WorthShare) * now)
            {
                newWeight = slower;
                return TuneVerdict.FusionNoisy;
            }
            return TuneVerdict.Good;
        }

        private static double Wrap(double r) => Math.IEEERemainder(r, 2 * Math.PI);
    }
}
