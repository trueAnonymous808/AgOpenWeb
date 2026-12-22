// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    public enum ChangeVerdict { None, Pending, Better, Same, Worse, Unclear }

    /// <summary>
    /// Whether an automatic change made the steering better: the distance off the line before and after, compared
    /// only where the conditions match (the same speed band, straight or on a curve). Clearly worse: it is undone.
    /// The ground alone changes that distance from one stretch to the next: on the Dec 2026 recordings, with nothing
    /// changed, three minutes against ten looked "worse" about every fifth time. So a change that looks worse is driven on
    /// until ten minutes, and undone only when it stands out from the ordinary spread of the minutes.
    /// </summary>
    public sealed class ChangeVerifier
    {
        public const double WindowS = 600;       // the ten minutes before the change
        public const double MinCommonS = 180;    // three minutes after it, in conditions also seen before
        public const double SureCommonS = 600;   // a change that looks worse is judged on this much
        public const double SureSpreads = 2;     // ... and must stand out by this many standard errors
        public const double FarWorse = 2.5;      // so many times the distance: undone at once
        public const double BlockS = 60;
        public const double TimeoutS = 1800;     // not enough comparable driving in half an hour: kept as it is
        public const double StepS = 0.1;

        private readonly List<double[]> samples = new List<double[]>();   // t, bucket, xte^2
        private double lastT = -1e9, trialStart = double.NaN;

        public string Name { get; private set; }
        public bool Active => !double.IsNaN(trialStart);
        public bool TakeOversRose { get; private set; }
        public double TrialSeconds(double t) => Active ? t - trialStart : 0;

        public static int Bucket(double speedKmh, bool curve) => (speedKmh < 6 ? 0 : speedKmh < 10 ? 1 : 2) + (curve ? 3 : 0);

        public void Feed(double t, double xteM, double speedKmh, bool curve, bool onLine)
        {
            if (!onLine || passTakenOver || double.IsNaN(xteM) || Math.Abs(xteM) > 2) return;
            if (t - lastT < StepS * 0.9) return;
            lastT = t;
            samples.Add(new[] { t, Bucket(speedKmh, curve), xteM * xteM });
            passFed = true;
            double keepFrom = Active ? trialStart - WindowS : t - WindowS;
            int drop = 0;
            while (drop < samples.Count && samples[drop][0] < keepFrom) drop++;
            if (drop > 0) samples.RemoveRange(0, drop);
        }

        // the pass now (from its start): one the driver took over (or steered by hand) says nothing about a change -
        // its samples are left out, before and after the change, and what is left of it is not fed
        private double passStart = double.NegativeInfinity;
        private bool passTakenOver;

        // the passes (start, taken over 0/1): a change after which the driver takes over clearly more often is undone,
        // though those passes are left out of the figures
        public const double TakeOverHistoryS = 1800;   // the passes before the change counted from this far back
        public const double AfterSlackS = 5;           // a change is made just after a pass began: that pass is after it
        private readonly List<double[]> passes = new List<double[]>();

        private bool passFed;   // a sample of this pass went into the figures

        /// <summary>
        /// A new pass begins (a U-turn ended, autosteer engaged on a new line). Every real line is one pass, counted once:
        /// taken over when the driver took over anywhere on it, else clean. A second start within AfterSlackS of the last
        /// one, with nothing driven or taken over in between (the U-turn ended and autosteer came back on together), is
        /// the same pass.
        /// </summary>
        public void PassStart(double t)
        {
            double keepFrom = (Active ? trialStart : t) - TakeOverHistoryS;
            passes.RemoveAll(p => p[0] < keepFrom);
            bool same = passes.Count > 0 && passes[passes.Count - 1][0] == passStart && passes[passes.Count - 1][1] == 0
                && !passFed && t - passStart >= 0 && t - passStart < AfterSlackS;
            if (same) passes[passes.Count - 1][0] = t;
            else passes.Add(new[] { t, 0.0 });
            passStart = t;
            passTakenOver = false;
            passFed = false;
        }

        /// <summary>
        /// Autosteer engaged again after the driver let it go outside a U-turn. Back on the same line (turned less than 90
        /// degrees): that line was taken over. Turned round (a headland turn by hand) or not known: a new line.
        /// </summary>
        /// <param name="t">time (s)</param>
        /// <param name="turnedRad">how far the heading turned since autosteer let go (radians); NaN: not known</param>
        public void Reengaged(double t, double turnedRad)
        {
            if (!double.IsNaN(turnedRad) && turnedRad < Math.PI / 2) TakenOver(t);
            else PassStart(t);
        }

        /// <summary>The passes kept for the take-over count, and how many of them were taken over.</summary>
        public int CountPasses(out int takenOver)
        {
            takenOver = 0;
            foreach (double[] p in passes) if (p[1] > 0) takenOver++;
            return passes.Count;
        }

        /// <summary>
        /// The driver took over in this pass: all of it is left out (also the second before autosteer let go, when the
        /// module still drove against the driver). A trial short of comparable driving after this waits for more passes.
        /// </summary>
        public void TakenOver(double t)
        {
            passTakenOver = true;
            if (passes.Count > 0 && passes[passes.Count - 1][0] == passStart) passes[passes.Count - 1][1] = 1;
            else passes.Add(new[] { passStart, 1.0 });
            double from = passStart;
            samples.RemoveAll(x => x[0] >= from);
        }

        public void Begin(double t, string name)
        {
            trialStart = t;
            Name = name;
            TakeOversRose = false;
            looks = 0;
            lookKey = -1;
            looksSpent = false;
        }

        /// <summary>Everything measured so far belongs to old settings (a revert, the tuners started again).</summary>
        public void Forget()
        {
            samples.Clear();
            trialStart = double.NaN;
        }

        public ChangeVerdict Evaluate(double t, out double beforeCm, out double afterCm)
        {
            beforeCm = afterCm = double.NaN;
            if (!Active) return ChangeVerdict.None;
            // the passes the driver took over are not in the figures: the figures alone would keep a change that makes
            // the driver take over. Clearly more often (by chance under RoseChance): undone at once.
            // Each new count of passes (or take-overs) is another look at the same trial: the limit is shared between the
            // looks (each gets RoseChance / MaxLooks), and after MaxLooks looks the take-overs are not looked at again, so
            // the chance of an undo by luck stays under RoseChance however long the trial.
            double takeOverChance = TakeOverChance(out int afterN, out int afterTo);
            if (afterN >= 3 && afterTo >= 2 && lookKey != afterN * 1000 + afterTo)
            {
                lookKey = afterN * 1000 + afterTo;
                if (looks < MaxLooks) looks++;
                else looksSpent = true;
            }
            if (looks > 0 && !looksSpent && takeOverChance < RoseChance / MaxLooks) return TakeOversWorse();
            var nb = new int[6];
            var na = new int[6];
            var sb = new double[6];
            var sa = new double[6];
            foreach (double[] x in samples)
            {
                int b = (int)x[1];
                if (x[0] < trialStart) { nb[b]++; sb[b] += x[2]; }
                else { na[b]++; sa[b] += x[2]; }
            }
            double w = 0, mb = 0, ma = 0;
            for (int b = 0; b < 6; b++)
            {
                if (nb[b] < 100 || na[b] < 100) continue;   // ten seconds each, at least
                w += na[b];
                mb += na[b] * sb[b] / nb[b];
                ma += na[b] * sa[b] / na[b];
            }
            if (w * StepS < MinCommonS)
            {
                if (t - trialStart < TimeoutS) return ChangeVerdict.Pending;
                Finish();
                return ChangeVerdict.Unclear;
            }
            double rb = Math.Sqrt(mb / w), ra = Math.Sqrt(ma / w);
            beforeCm = rb * 100;
            afterCm = ra * 100;
            if (ra > rb * 1.15 && ra - rb > 0.005)
            {
                bool far = ra > rb * FarWorse;
                if (!far && w * StepS < SureCommonS && t - trialStart < TimeoutS) return ChangeVerdict.Pending;
                bool worse = far || Spreads(nb, na, sb) > SureSpreads;
                Finish();
                return worse ? ChangeVerdict.Worse : ChangeVerdict.Same;
            }
            Finish();
            if (ra < rb * 0.95) return ChangeVerdict.Better;
            return ChangeVerdict.Same;
        }

        // how far the minutes after the change stand above those before it, in standard errors (each minute's distance
        // against the one usual in its conditions before the change)
        private double Spreads(int[] nb, int[] na, double[] sb)
        {
            var before = new List<double>();
            var after = new List<double>();
            int per = (int)Math.Round(BlockS / StepS);
            foreach (bool isAfter in new[] { false, true })
            {
                double sum = 0, usual = 0;
                int n = 0;
                foreach (double[] x in samples)
                {
                    int b = (int)x[1];
                    if (x[0] >= trialStart != isAfter || nb[b] < 100 || na[b] < 100) continue;
                    sum += x[2];
                    usual += sb[b] / nb[b];
                    if (++n < per) continue;
                    (isAfter ? after : before).Add(0.5 * Math.Log(Math.Max(1e-9, sum) / Math.Max(1e-9, usual)));
                    sum = usual = 0;
                    n = 0;
                }
            }
            if (before.Count < 3 || after.Count < 3) return 0;
            double mb = Mean(before), ma = Mean(after);
            double error = Math.Sqrt(Variance(before, mb) / before.Count + Variance(after, ma) / after.Count);
            return (ma - mb) / Math.Max(1e-6, error);
        }

        private static double Mean(List<double> v)
        {
            double s = 0;
            foreach (double x in v) s += x;
            return s / v.Count;
        }

        private static double Variance(List<double> v, double mean)
        {
            double s = 0;
            foreach (double x in v) s += (x - mean) * (x - mean);
            return s / (v.Count - 1);
        }

        // the take-overs since the change against those before it: how likely that many by chance
        public const double RoseChance = 0.01;     // less likely than this by chance: the take-overs rose, undone at once

        private int looks, lookKey = -1;   // the looks at this trial so far (a look: a new count of passes or take-overs)
        private bool looksSpent;            // a look past MaxLooks came: the take-over rule is over for this trial
        public const int MaxLooks = 5;   // the limit is shared over at most this many looks (it must not fall away on a long trial)

        /// <summary>The looks at the take-overs of this trial so far (at most MaxLooks).</summary>
        public int Looks => looks;

        private ChangeVerdict TakeOversWorse()
        {
            TakeOversRose = true;
            Finish();
            return ChangeVerdict.Worse;
        }

        /// <summary>
        /// How likely as many take-overs since the change (or more) would be at the share before it: 1 when they did not
        /// rise (fewer than 3 passes since the change, fewer than 2 taken over, or a share under twice the one before).
        /// The share before is counted with one pass of each kind added, so a short or clean history is not taken as never.
        /// </summary>
        private double TakeOverChance(out int afterN, out int afterTo)
        {
            int beforeN = 0, beforeTo = 0;
            afterN = afterTo = 0;
            foreach (double[] p in passes)
            {
                if (p[0] >= trialStart - AfterSlackS) { afterN++; if (p[1] > 0) afterTo++; }
                else if (p[0] >= trialStart - TakeOverHistoryS) { beforeN++; if (p[1] > 0) beforeTo++; }
            }
            if (afterN < 3 || afterTo < 2) return 1;
            double beforeShare = (beforeTo + 1.0) / (beforeN + 2.0);
            if ((double)afterTo / afterN < 2 * (beforeN > 0 ? (double)beforeTo / beforeN : 0)) return 1;
            // the binomial tail: afterTo or more of afterN at beforeShare
            double chance = 0;
            for (int k = afterTo; k <= afterN; k++)
                chance += Choose(afterN, k) * Math.Pow(beforeShare, k) * Math.Pow(1 - beforeShare, afterN - k);
            return chance;
        }

        private static double Choose(int n, int k)
        {
            double c = 1;
            for (int i = 1; i <= k; i++) c = c * (n - k + i) / i;
            return c;
        }

        // the driving after the change is the history of the settings now in use
        private void Finish()
        {
            double from = trialStart;
            samples.RemoveAll(x => x[0] < from);
            trialStart = double.NaN;
        }
    }
}
