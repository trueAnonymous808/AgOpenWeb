// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    public enum TurnsVerdict { Pending, Better, NoBetter }

    /// <summary>
    /// Two settings compared by taking turns, pass by pass (old, new, new, old: each drives both ways). Ground, slope and
    /// implement change along a field more than a setting does: on the Dec 2026 recordings, with nothing changed at all, the
    /// minutes after a moment were "better" or "worse" than those before it more than half of the time. Neighbouring passes
    /// share the ground. The new setting stays only when it is clearly better; as good is not enough.
    /// </summary>
    public sealed class TurnsTrial
    {
        public const int FirstLook = 16, LastLook = 32, AlarmLook = 8;   // passes, both settings together
        public const double MinPassM = 80;
        private const double NearM = 0.15;
        private const int NearPoints = 10;    // (a point a metre)

        // the natural logarithm of each pass's distance off the line: a rough pass is so many times worse, not so many cm
        private readonly List<double> oldOnes = new List<double>(), newOnes = new List<double>();

        public int Passes => oldOnes.Count + newOnes.Count;

        /// <summary>Whether the pass now is the new setting's.</summary>
        public bool NewsTurn => Passes % 4 == 1 || Passes % 4 == 2;

        public void Begin()
        {
            oldOnes.Clear();
            newOnes.Clear();
        }

        /// <summary>The distance off the line (cm RMS) of a pass once it had come onto the line; NaN: too short to tell.</summary>
        public static double HeldRmsCm(IList<double[]> track)
        {
            int near = 0, from = -1;
            for (int i = 0; i < track.Count && from < 0; i++)
            {
                near = Math.Abs(track[i][2]) < NearM ? near + 1 : 0;
                if (near >= NearPoints) from = i;
            }
            if (from < 0 || track.Count - from < MinPassM / 2) return double.NaN;
            double sq = 0;
            for (int i = from; i < track.Count; i++) sq += track[i][2] * track[i][2];
            return Math.Sqrt(sq / (track.Count - from)) * 100;
        }

        /// <summary>A pass has ended, driven with the setting whose turn it was.</summary>
        public TurnsVerdict Add(double rmsCm)
        {
            (NewsTurn ? newOnes : oldOnes).Add(Math.Log(Math.Max(0.3, rmsCm)));
            int n = Passes;
            if (n % 4 != 0 || n < AlarmLook) return TurnsVerdict.Pending;
            double change = Mean(newOnes) - Mean(oldOnes);
            double error = Math.Sqrt(Variance(newOnes) / newOnes.Count + Variance(oldOnes) / oldOnes.Count);
            // clearly worse: not driven any further
            if (change > 0.2 && change > 3 * error) return TurnsVerdict.NoBetter;
            if (n == FirstLook)
            {
                if (change < -0.05 && change < -2.5 * error) return TurnsVerdict.Better;
                if (change > 0) return TurnsVerdict.NoBetter;
            }
            if (n < LastLook) return TurnsVerdict.Pending;
            return change < -0.05 && change < -2 * error ? TurnsVerdict.Better : TurnsVerdict.NoBetter;
        }

        /// <summary>The typical pass of each so far (cm).</summary>
        public double OldCm => Math.Exp(Mean(oldOnes));
        public double NewCm => Math.Exp(Mean(newOnes));

        private static double Mean(List<double> v)
        {
            double s = 0;
            foreach (double x in v) s += x;
            return v.Count == 0 ? double.NaN : s / v.Count;
        }

        private static double Variance(List<double> v)
        {
            double m = Mean(v), s = 0;
            foreach (double x in v) s += (x - m) * (x - m);
            return s / Math.Max(1, v.Count - 1);
        }
    }
    /// <summary>One pass along a line: how far off it the tractor ran, with which steering method.</summary>
    public sealed class PassResult
    {
        public DateTime When;
        public string Method;
        public double RmsCm, MaxCm, LengthM;

        /// <summary>Where the tractor really went (east, north, distance off the line), a point every metre or so -
        /// for the accuracy report: how far the neighbouring passes really were from each other.</summary>
        public List<double[]> Track = new List<double[]>();
    }

    /// <summary>
    /// Cuts the driving into passes - one line, one direction, one steering method, autosteer holding it - and tells
    /// how each went: the distance off the line (only where it counts: RTK fix, at work) and the length.
    /// </summary>
    public sealed class PassTracker
    {
        public const double MinLengthM = 30;     // shorter: not a pass worth telling
        public const int MinSamples = 50;
        public const double PauseS = 3;          // off the line longer than this: the pass has ended

        private string key;
        private double sumSq, max, length, lastE, lastN, offSince = double.NaN;
        private int samples;
        private string method;
        private List<double[]> track = new List<double[]>();
        public const double TrackStepM = 1.0;
        public const int MaxTrackPoints = 5000;

        public bool Active => key != null;
        public double LengthM => length;

        public void Reset() => key = null;

        /// <summary>
        /// Every fix. holding: autosteer holds a line now (any fix quality); counts: the distance off it counts now.
        /// The result of a pass that has just ended, or null.
        /// </summary>
        public PassResult Feed(double t, bool holding, string line, string steerMethod, double east, double north, double offLineM, bool counts)
        {
            string now = holding ? line + "|" + steerMethod : null;
            PassResult done = null;
            if (key != null && now != key)
            {
                // another line, direction or method: the pass ends at once; a short break (a gap in the fix) is waited out
                if (now != null)
                {
                    done = Finish();
                    key = null;
                }
                else
                {
                    if (double.IsNaN(offSince)) offSince = t;
                    if (t - offSince > PauseS)
                    {
                        done = Finish();
                        key = null;
                    }
                }
            }
            if (now == null) return done;
            offSince = double.NaN;
            if (key == null)
            {
                key = now;
                method = steerMethod;
                sumSq = max = length = 0;
                samples = 0;
                lastE = east;
                lastN = north;
                track = new List<double[]>();
            }
            double step = Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
            if (step < 5) length += step;   // (a jump of the position is no driving)
            lastE = east;
            lastN = north;
            if (counts && !double.IsNaN(offLineM) && Math.Abs(offLineM) < 2)
            {
                sumSq += offLineM * offLineM;
                max = Math.Max(max, Math.Abs(offLineM));
                samples++;
                // the way driven, a point every metre (only where it counts: RTK fix, at work)
                double[] last = track.Count > 0 ? track[track.Count - 1] : null;
                if (track.Count < MaxTrackPoints && (last == null || (east - last[0]) * (east - last[0]) + (north - last[1]) * (north - last[1]) >= TrackStepM * TrackStepM))
                    track.Add(new[] { east, north, offLineM });
            }
            return done;
        }

        private PassResult Finish()
        {
            if (length < MinLengthM || samples < MinSamples) return null;
            return new PassResult
            {
                When = DateTime.Now,
                Method = method,
                RmsCm = Math.Sqrt(sumSq / samples) * 100,
                MaxCm = max * 100,
                LengthM = length,
                Track = track
            };
        }

        /// <summary>Each method's passes summed up: the mean distance off the line weighted by length, and how many.</summary>
        public static Dictionary<string, (double RmsCm, int Passes, double LengthM)> Summary(IEnumerable<PassResult> passes)
        {
            var sum = new Dictionary<string, (double SumSq, int N, double L)>();
            foreach (PassResult p in passes)
            {
                sum.TryGetValue(p.Method, out var s);
                sum[p.Method] = (s.SumSq + p.RmsCm * p.RmsCm * p.LengthM, s.N + 1, s.L + p.LengthM);
            }
            var result = new Dictionary<string, (double, int, double)>();
            foreach (var kv in sum) result[kv.Key] = (Math.Sqrt(kv.Value.SumSq / Math.Max(1e-9, kv.Value.L)), kv.Value.N, kv.Value.L);
            return result;
        }
    }
}
