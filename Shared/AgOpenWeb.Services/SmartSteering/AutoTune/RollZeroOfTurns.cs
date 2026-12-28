// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>
    /// Roll sensor zero out of every U-turn, whoever drives it: within some 50 m the tractor points every way on the same
    /// piece of ground. What the ground leans goes round with the heading, a zero that is off does not: roll = zero error +
    /// slope to the right of the heading, three numbers from a hundred readings.
    /// On the Dec 2026 recordings one turn is good to 0.63°, four to 0.28°, sixteen to 0.09°: the turns stray each their own
    /// way, where the passes beside each other lean alike for kilometres, and neither strays with the other. So both together
    /// (<see cref="RollZeroTune"/>) are nearer than either.
    /// The pull in the turn tilts the sensor's plumb line and leans the cab; what of it is left differs by the tractor, and shows
    /// as right turns that say something else than left ones (<see cref="Estimate"/>).
    /// </summary>
    public class RollZeroOfTurns
    {
        public const double SampleEveryM = 0.5, JumpM = 3, GapS = 2, MinSpeedMs = 1 / 3.6;
        public const double Curved = 0.03;                                 // 1/m: a radius under 33 m is a turn
        public const int StraightAfter = 16;                               // so many samples straight: the turn is over
        public const double LeastTurnRad = 2.5, MostTurnRad = 4.2, LongestTurnM = 90;
        public const double BesideM = 25;                                  // so much of the way before and after belongs to it
        public const int MinSamples = 30, KeepTurns = 60;
        public const double LeanPerPullDeg = -3;                           // what the sensor shows of 1 m/s² to the right (a plumb line: -5.8)
        public const double OneTurnDeg = 0.7, NeverSurerDeg = 0.06, SidesDifferDeg = 0.4, FarOutDeg = 2.5;

        private struct Point { public double T, E, N, Speed, Roll, Step, H, TurnRate; }   // (H, TurnRate: NaN until the next ones are there)
        private struct Turn { public double Error; public int Side; }                        // side: 1 to the right, -1 to the left

        private readonly List<Point> points = new List<Point>();
        private readonly List<(int From, int To)> open = new List<(int, int)>();             // turns that wait for the way after them
        private readonly List<Turn> turns = new List<Turn>();
        private int next, turnFrom = -1, straight;
        private double turned, turnM;

        public int Turns => turns.Count;

        public void Reset()
        {
            Break();
            turns.Clear();
        }

        /// <summary>The zero was changed by so many degrees: what was collected is counted over.</summary>
        public void ZeroMoved(double byDeg)
        {
            for (int i = 0; i < points.Count; i++) { Point p = points[i]; p.Roll -= byDeg; points[i] = p; }
            for (int i = 0; i < turns.Count; i++) { Turn t = turns[i]; t.Error -= byDeg; turns[i] = t; }
        }

        /// <summary>The way is interrupted (stopped, backing up, no fix): a turn that is over counts, one under way does not.</summary>
        public void Break()
        {
            foreach (var (from, to) in open) Take(from, to);
            open.Clear();
            points.Clear();
            next = 0;
            turnFrom = -1;
        }

        /// <summary>One fix; roll in degrees (zero already taken off), + : the right side down.</summary>
        public void AddSample(double t, double east, double north, double speedMs, double rollDeg, bool forward)
        {
            if (!forward || !(speedMs >= MinSpeedMs) || !SideHillTune.RollValid(rollDeg)) { Break(); return; }
            double step = 0;
            if (points.Count > 0)
            {
                Point last = points[points.Count - 1];
                step = Math.Sqrt((east - last.E) * (east - last.E) + (north - last.N) * (north - last.N));
                if (t - last.T > GapS || step > JumpM) { Break(); step = 0; }
                else if (step < SampleEveryM) return;
            }
            points.Add(new Point { T = t, E = east, N = north, Speed = speedMs, Roll = rollDeg, Step = step, H = double.NaN, TurnRate = double.NaN });
            // the heading from the way driven, two samples to each side; how fast it turns from the headings beside
            int h = points.Count - 3;
            if (h >= 2)
            {
                Point p = points[h], a = points[h - 2], b = points[h + 2];
                p.H = Math.Atan2(b.E - a.E, b.N - a.N);
                points[h] = p;
            }
            if (h >= 4)
            {
                Point p = points[h - 1], a = points[h - 2], b = points[h];
                p.TurnRate = Math.IEEERemainder(b.H - a.H, 2 * Math.PI) / (b.T - a.T);
                points[h - 1] = p;
                next = h - 1;
                Watch(next);
            }
        }

        private void Watch(int i)
        {
            Point p = points[i];
            bool curved = Math.Abs(p.TurnRate / p.Speed) >= Curved;
            if (turnFrom < 0 && curved)
            {
                turnFrom = i;
                turned = turnM = 0;
            }
            if (turnFrom >= 0)
            {
                turned += p.TurnRate * (p.T - points[i - 1].T);
                turnM += p.Step;
                straight = curved ? 0 : straight + 1;
                if (straight >= StraightAfter)
                {
                    if (Math.Abs(turned) > LeastTurnRad && Math.Abs(turned) < MostTurnRad && turnM < LongestTurnM) open.Add((turnFrom, i + 1 - straight));
                    turnFrom = -1;
                }
            }
            for (int k = open.Count - 1; k >= 0; k--)
            {
                double after = 0;
                for (int j = open[k].To + 1; j <= i; j++) after += points[j].Step;
                if (after < BesideM) continue;
                Take(open[k].From, open[k].To);
                open.RemoveAt(k);
            }
            // no more is kept than the way before the next turn; one who drives in circles is not turning round
            if (turnFrom < 0 && open.Count == 0 && points.Count > 400) points.RemoveRange(0, points.Count - 100);
            else if (points.Count > 1000) Break();
        }

        // the turn from sample to sample with the way beside it: least squares for the zero error and the ground's slope
        private void Take(int from, int to)
        {
            for (double m = 0; m < BesideM && from > 0 && !double.IsNaN(points[from - 1].TurnRate);) m += points[--from].Step;
            for (double m = 0; m < BesideM && to < points.Count - 1 && !double.IsNaN(points[to + 1].TurnRate);) m += points[++to].Step;
            int n = to - from + 1;
            if (n < MinSamples) return;
            double e = 0, s = 0, ee = 0, es = 0, ss = 0, r = 0, re = 0, rs = 0, side = 0;
            for (int i = from; i <= to; i++)
            {
                Point p = points[i];
                double x = Math.Cos(p.H), y = -Math.Sin(p.H), roll = p.Roll - LeanPerPullDeg * p.Speed * p.TurnRate;
                e += x / n; s += y / n; ee += x * x / n; es += x * y / n; ss += y * y / n;
                r += roll / n; re += roll * x / n; rs += roll * y / n;
                side += p.TurnRate * (p.T - (i > 0 ? points[i - 1].T : p.T));
            }
            // (the means taken off: two unknowns are left)
            ee -= e * e; es -= e * s; ss -= s * s; re -= r * e; rs -= r * s;
            double det = ee * ss - es * es;
            if (!(det > 1e-3)) return;   // did not point enough ways
            double slopeE = (re * ss - rs * es) / det, slopeS = (rs * ee - re * es) / det;
            turns.Add(new Turn { Error = r - slopeE * e - slopeS * s, Side = side >= 0 ? 1 : -1 });
            if (turns.Count > KeepTurns) turns.RemoveAt(0);
        }

        /// <summary>
        /// The zero error the turns say (degrees) and how far that may be off. Right and left turns may say something else by as much
        /// as the pull in a turn leaves in the reading: that is worked out with it, held to what is usual.
        /// </summary>
        public bool Estimate(out double errorDeg, out double unsureDeg)
        {
            errorDeg = 0;
            unsureDeg = double.PositiveInfinity;
            if (turns.Count == 0) return false;
            var sorted = new List<double>();
            foreach (Turn t in turns) sorted.Add(t.Error);
            sorted.Sort();
            double middle = (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2;
            double Kept(Turn t) => Math.Max(middle - FarOutDeg, Math.Min(middle + FarOutDeg, t.Error));   // (through a ditch)
            double n = turns.Count, sides = 0, sum = 0, sided = 0;
            foreach (Turn t in turns) { sides += t.Side; sum += Kept(t); sided += Kept(t) * t.Side; }
            double hold = OneTurnDeg * OneTurnDeg / (SidesDifferDeg * SidesDifferDeg);
            double det = n * (n + hold) - sides * sides;
            errorDeg = ((n + hold) * sum - sides * sided) / det;
            double differ = (n * sided - sides * sum) / det;
            // how far one turn strays: as usual, and as these do, the more of them the more
            double sq = 10 * OneTurnDeg * OneTurnDeg;
            foreach (Turn t in turns) { double off = Kept(t) - errorDeg - differ * t.Side; sq += off * off; }
            unsureDeg = Math.Sqrt(sq / (10 + n) * (n + hold) / det + NeverSurerDeg * NeverSurerDeg);
            return true;
        }
    }
}
