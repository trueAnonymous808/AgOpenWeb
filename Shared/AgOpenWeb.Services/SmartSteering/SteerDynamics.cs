// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// How the steering itself answers, measured while autosteer works: the dead time from the angle asked to the
    /// wheels following it, how fast the wheels can turn, and the play (backlash) when the direction changes. Large
    /// play or a slow answer is a matter for the workshop, not for tuning: the window says so.
    /// </summary>
    public sealed class SteerDynamics
    {
        public const double StepS = 0.1;             // samples at 10 Hz
        public const int Capacity = 1800;            // three minutes
        public const int MinMoving = 300;            // samples with the asked angle moving, before anything is told
        public const double BehindDeg = 4, MovingDegS = 1;   // the turning speed: the wheels so far behind, and moving

        private readonly record struct Sample(double T, double Asked, double Actual)
        {
            public double this[int i] => i == 0 ? T : i == 1 ? Asked : Actual;
        }

        private readonly List<Sample> s = new List<Sample>();   // t, asked, actual
        private double lastT = -1e9, cameT = -1e9, cameDeg;

        public const int NewSamples = 50;
        private int fresh;

        /// <summary>
        /// Whether enough was driven since the last time this said yes. Standing or driving by hand nothing new comes in, and
        /// the same last minutes would be taken over and over until they are all that is remembered.
        /// </summary>
        public bool TakeNew()
        {
            if (fresh < NewSamples) return false;
            fresh = 0;
            return true;
        }

        public double DelayS { get; private set; } = double.NaN;
        public double MaxRateDegS { get; private set; } = double.NaN;
        /// <summary>The same turning right and left apart: a steering cylinder is often quicker one way.</summary>
        public double MaxRateRightDegS { get; private set; } = double.NaN;
        public double MaxRateLeftDegS { get; private set; } = double.NaN;
        /// <summary>The same, NaN on a side without enough of its own samples (no stand-in from both sides together).</summary>
        public double RightMeasuredDegS { get; private set; } = double.NaN;
        public double LeftMeasuredDegS { get; private set; } = double.NaN;
        /// <summary>How fast the wheels were seen to go, for whatever reason (NaN: hardly moved): the steering can do at least this.</summary>
        public double RightSeenDegS { get; private set; } = double.NaN;
        public double LeftSeenDegS { get; private set; } = double.NaN;
        public double BacklashDeg { get; private set; } = double.NaN;
        /// <summary>
        /// How firmly the wheels go for a small angle still to go (deg/s per degree): the motor is driven by the error, so
        /// near the angle asked it slows down. NaN: not enough seen.
        /// </summary>
        public double AnswerPerS { get; private set; } = double.NaN;
        /// <summary>
        /// The motor as the angles sent explain its movement best: nothing for so long (s), then so much of the angle still
        /// to go each second. The two belong together, unlike the figures above, each read off by itself. NaN: not known.
        /// </summary>
        public double MotorDeadS { get; private set; }
        /// <summary>
        /// How fast the wheels turn over a whole swing, as a share of the turning speed above (which is its upper quarter): soft
        /// and uneven ground holds them back for moments. NaN: not known.
        /// </summary>
        public double MeanRateShare { get; private set; } = double.NaN;
        public double MotorAnswerPerS { get; private set; } = double.NaN;
        public const double AnswerFromDeg = 2, AnswerToDeg = 5;   // above the play and the dead zone, below the motor's limit
        public int Moving { get; private set; }

        /// <summary>
        /// The delay to plan the steering with (s): the dead time as measured, and a part of the time the wheels take to ease
        /// onto the angle. The measured one follows the movement and leaves most of that out: on the recordings of Dec 2026
        /// 0.30-0.37 s, where a motor fitted to them wants 0.3-0.5. Planned 0.15 s too short the tractor weaves twice as wide
        /// at 12 km/h (simulated), planned 0.1 s too long it hardly matters.
        /// </summary>
        public static double PlannedDelayS(double delayS, double answerPerS) =>
            answerPerS > 0 ? delayS + Math.Min(0.2, 0.25 / answerPerS) : delayS;
        public bool Ready => Moving >= MinMoving && !double.IsNaN(DelayS);

        public void Reset()
        {
            s.Clear();
            lastT = -1e9;
            fresh = 0;
            DelayS = MaxRateDegS = BacklashDeg = MaxRateRightDegS = MaxRateLeftDegS = RightMeasuredDegS = LeftMeasuredDegS = RightSeenDegS = LeftSeenDegS = MeanRateShare = AnswerPerS = MotorAnswerPerS = double.NaN;
            Moving = 0;
        }

        public void AddSample(double t, double askedDeg, double actualDeg, bool steering)
        {
            if (!steering || double.IsNaN(askedDeg) || double.IsNaN(actualDeg)) return;
            // A receiver slower than 10 Hz: the samples in between, or nothing here fits together and the steering is never
            // measured. The asked angle stood since the fix before; the wheels went from one reading to the other.
            double since = t - cameT, from = cameDeg;
            cameT = t;
            cameDeg = actualDeg;
            if (since > StepS * 1.2 && since < StepS * 3.5)
            {
                if (lastT < t - since - StepS) lastT = t - since;
                while (lastT + StepS <= t + 1e-6)
                {
                    lastT += StepS;
                    Add(lastT, askedDeg, actualDeg + (from - actualDeg) * Math.Min(1, (t - lastT) / since));
                }
                return;
            }
            if (t - lastT < StepS * 0.9) return;
            lastT = t;
            Add(t, askedDeg, actualDeg);
        }

        private void Add(double t, double askedDeg, double actualDeg)
        {
            s.Add(new Sample(t, askedDeg, actualDeg));
            fresh++;
            if (s.Count > Capacity) s.RemoveAt(0);
        }

        // two samples k steps apart with no gap between them
        private bool Joined(int i, int k) => i - k >= 0 && Math.Abs(s[i][0] - s[i - k][0] - k * StepS) < 0.5 * StepS + 0.02 * k;

        /// <summary>Works the figures out from what was collected (a few milliseconds; once in a while is enough).</summary>
        public void Analyze()
        {
            int n = s.Count;
            Moving = 0;
            for (int i = 2; i < n; i++)
                if (Joined(i, 2) && Math.Abs(s[i][1] - s[i - 2][1]) / (2 * StepS) > 0.5) Moving++;
            FitMotor(n);
            SeenSpeeds(n);
            MeanSpeed(n);
            if (Moving < MinMoving) return;

            // the dead time: the shift at which the wheels' movement matches the asked angle's movement best (the
            // movements, not the angles: play keeps the wheels a little behind, but while they move they move alike)
            int best = 0;
            double bestErr = double.MaxValue;
            var errs = new double[13];
            for (int k = 0; k <= 12; k++)
            {
                double sum = 0;
                int cnt = 0;
                for (int i = k + 1; i < n; i++)
                {
                    if (!Joined(i, k + 1)) continue;
                    double wheels = s[i][2] - s[i - 1][2];
                    if (Math.Abs(wheels) / StepS < 0.5) continue;   // standing still in the play
                    sum += Math.Abs(wheels - (s[i - k][1] - s[i - k - 1][1]));
                    cnt++;
                }
                errs[k] = cnt > 50 ? sum / cnt : double.MaxValue;
                if (errs[k] < bestErr) { bestErr = errs[k]; best = k; }
            }
            if (bestErr == double.MaxValue)
            {
                // the wheels hardly moved for the angles asked (the motor does not start, or is off): that is no dead time of
                // 0 seconds, which the steering would then be planned with and the vehicle would keep
                DelayS = double.NaN;
                return;
            }
            double frac = 0;
            if (best > 0 && best < 12 && errs[best - 1] < double.MaxValue && errs[best + 1] < double.MaxValue)
            {
                double a = errs[best - 1], b = errs[best], c = errs[best + 1];
                double den = a - 2 * b + c;
                if (den > 1e-9) frac = Math.Max(-0.5, Math.Min(0.5, 0.5 * (a - c) / den));
            }
            DelayS = (best + frac) * StepS;

            // the fastest the wheels turn: only known while they are well behind the angle asked (the motor at its limit);
            // otherwise it is only how fast they were asked to move, which tells nothing. The upper quarter: the start and
            // the end of each swing are slower
            var rates = new List<double>();
            var right = new List<double>();
            var left = new List<double>();
            for (int i = best + 1; i < n; i++)
            {
                if (!Joined(i, best + 1)) continue;
                double move = (s[i][2] - s[i - 1][2]) / StepS;
                double wheels = Math.Abs(move);
                // the whole angle still to go, not the asked angle's own movement: after a step it stands still while the
                // wheels go at their fastest. Wheels that stand still (the steering's stop, the sensor's end) tell no speed
                double gap = s[i - best][1] - s[i - 1][2];
                if (Math.Abs(gap) > BehindDeg && Math.Sign(move) == Math.Sign(gap) && wheels > MovingDegS)
                {
                    rates.Add(wheels);
                    (move > 0 ? right : left).Add(wheels);
                }
            }
            rates.Sort();
            right.Sort();
            left.Sort();
            MaxRateDegS = rates.Count >= 20 ? rates[rates.Count * 3 / 4] : double.NaN;
            RightMeasuredDegS = right.Count >= 10 ? right[right.Count * 3 / 4] : double.NaN;
            LeftMeasuredDegS = left.Count >= 10 ? left[left.Count * 3 / 4] : double.NaN;
            MaxRateRightDegS = double.IsNaN(RightMeasuredDegS) ? MaxRateDegS : RightMeasuredDegS;
            MaxRateLeftDegS = double.IsNaN(LeftMeasuredDegS) ? MaxRateDegS : LeftMeasuredDegS;

            var answers = new List<double>();
            for (int i = best + 1; i < n; i++)
            {
                if (!Joined(i, best + 1)) continue;
                double gap = s[i - best][1] - s[i - 1][2];
                if (Math.Abs(gap) < AnswerFromDeg || Math.Abs(gap) > AnswerToDeg) continue;
                answers.Add((s[i][2] - s[i - 1][2]) / StepS / gap);
            }
            answers.Sort();
            AnswerPerS = answers.Count >= 30 ? answers[answers.Count / 2] : double.NaN;

            // the play: moving, the wheels stay behind the asked angle by half of it in whichever direction they go - and by
            // the angle the motor needs to go that fast (a slow motor had 1-2 degrees of play that way). So for each direction
            // a line of the angle still to go over the wheels' speed, both with one slope: the play is what is left at speed 0.
            // The shift is the one the lines fit best with (the dead time above holds a part of the motor's own lag)
            BacklashDeg = double.NaN;
            double least = double.MaxValue;
            for (int k = 0; k <= best; k++)
            {
                double fit = PlayAt(k, n, out double play);
                if (fit < least) { least = fit; BacklashDeg = play; }
            }
        }

        /// <summary>Before there is enough for the rest: the speeds and the motor's answer.</summary>
        public void AnalyzeEarly()
        {
            FitMotor(s.Count);
            EarlySpeeds();
            SeenSpeeds(s.Count);
            MeanSpeed(s.Count);
        }

        // the tenth fastest third of a second (a jump of the signal alone does not make ten)
        private void SeenSpeeds(int n)
        {
            var right = new List<double>();
            var left = new List<double>();
            for (int i = 3; i < n; i++)
            {
                if (!Joined(i, 3)) continue;
                double speed = (s[i][2] - s[i - 3][2]) / (s[i][0] - s[i - 3][0]);
                if (Math.Abs(speed) > MovingDegS) (speed > 0 ? right : left).Add(Math.Abs(speed));
            }
            right.Sort();
            left.Sort();
            RightSeenDegS = right.Count >= 10 ? right[right.Count - 10] : double.NaN;
            LeftSeenDegS = left.Count >= 10 ? left[left.Count - 10] : double.NaN;
        }

        public const double FarBehindDeg = 8;       // the motor at its limit for certain, whatever its dead time
        private const int EarlyDeadSteps = 3;
        // A slow steering far behind the angle asked: that one stands at its limit, so nothing "moves" for the figures above, and
        // the steering went on planning with a speed it does not have (a combine of 7 deg/s taken for 10 swung 2 m either way for
        // minutes). How fast the wheels go then is all there is to know, and is known in a few seconds.
        private void EarlySpeeds()
        {
            int n = s.Count;
            var right = new List<double>();
            var left = new List<double>();
            for (int i = EarlyDeadSteps + 1; i < n; i++)
            {
                if (!Joined(i, EarlyDeadSteps + 1)) continue;
                double move = (s[i][2] - s[i - 1][2]) / StepS, gap = s[i - EarlyDeadSteps][1] - s[i - 1][2];
                if (Math.Abs(gap) > FarBehindDeg && Math.Sign(move) == Math.Sign(gap) && Math.Abs(move) > MovingDegS) (move > 0 ? right : left).Add(Math.Abs(move));
            }
            right.Sort();
            left.Sort();
            RightMeasuredDegS = right.Count >= 10 ? right[right.Count * 3 / 4] : double.NaN;
            LeftMeasuredDegS = left.Count >= 10 ? left[left.Count * 3 / 4] : double.NaN;
        }

        private const int MinMeanSamples = 30;
        // while they are well behind the angle asked: the motor at its limit
        private void MeanSpeed(int n)
        {
            var speeds = new List<double>();
            for (int i = EarlyDeadSteps + 1; i < n; i++)
            {
                if (!Joined(i, EarlyDeadSteps + 1)) continue;
                double move = (s[i][2] - s[i - 1][2]) / StepS, gap = s[i - EarlyDeadSteps][1] - s[i][2];
                if (Math.Abs(gap) > BehindDeg && Math.Sign(move) == Math.Sign(gap) && Math.Abs(move) > MovingDegS) speeds.Add(Math.Abs(move));
            }
            MeanRateShare = double.NaN;
            if (speeds.Count < MinMeanSamples) return;
            speeds.Sort();
            MeanRateShare = Math.Clamp(speeds.Average() / speeds[speeds.Count * 3 / 4], 0.5, 1);
        }

        // The motor's dead time, how firmly it goes for the angle still to go, and its top speed, all three at once: let run free
        // from a reading for a second with the angles that were sent, it has to come to where the wheels were read. (Each tenth
        // of a second by itself, and only within 5 degrees of the angle asked, a slow combine's 0.33 s came out as 0.02: with its
        // steering at top speed all the way, the plan swung it 4 m off the line.)
        private const int RunSteps = 10, RunParts = 2, MostDeadSteps = 7, MinRunSamples = 60;
        private const double RunsFromDeg = 0.6, MostLeftShare = 0.5;
        private static readonly double[] Answers = { 0.8, 1.2, 1.7, 2.3, 3, 4, 5.5, 8, 12 }, Speeds = { 5, 7, 9, 12, 16, 22, 30, 45 };
        private const int Deads = MostDeadSteps * 2 + 1;   // half a step apart
        private readonly List<int> _runs = new List<int>();

        private void FitMotor(int n)
        {
            _runs.Clear();
            double all = 0;
            for (int i = MostDeadSteps + 1; i + RunSteps < n; i += RunSteps)
            {
                if (!Joined(i + RunSteps, MostDeadSteps + 1 + RunSteps)) continue;
                double far = 0;
                for (int k = 0; k < RunSteps; k++) far = Math.Max(far, Math.Abs(s[i + k][1] - s[i][2]));
                if (far < RunsFromDeg) continue;   // (the dead band)
                _runs.Add(i);
                for (int k = 1; k <= RunSteps; k++) all += (s[i + k][2] - s[i][2]) * (s[i + k][2] - s[i][2]);
            }
            if (_runs.Count * RunSteps < MinRunSamples || all < 1e-6) return;

            // downhill from two starts, a step of one figure at a time: some 40 tries instead of a thousand
            double least = double.MaxValue;
            int dead = 0, answer = 0;
            foreach (int start in new[] { 3, 8 })
            {
                int d = start, a = 3, r = 3;
                double here = Left(d, a, r);
                for (bool better = true; better;)
                {
                    better = false;
                    foreach (var (dd, da, dr) in Tries)
                    {
                        int d2 = d + dd, a2 = a + da, r2 = r + dr;
                        if (d2 < 0 || d2 >= Deads || a2 < 0 || a2 >= Answers.Length || r2 < 0 || r2 >= Speeds.Length) continue;
                        double there = Left(d2, a2, r2);
                        if (there >= here * 0.999) continue;
                        (d, a, r, here, better) = (d2, a2, r2, there, true);
                    }
                }
                if (here < least) (least, dead, answer) = (here, d, a);
            }
            if (least > all * MostLeftShare) return;
            MotorDeadS = dead * StepS / 2;
            MotorAnswerPerS = Answers[answer];
        }
        private static readonly (int, int, int)[] Tries = { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1), (1, 1, 0), (-1, -1, 0) };

        // what the free runs of such a motor miss the readings by (deg², all of them together)
        private double Left(int dead, int answer, int speed)
        {
            double h = StepS / RunParts, part = 1 - Math.Exp(-Answers[answer] * h), most = Speeds[speed] * h, left = 0;
            foreach (int i in _runs)
            {
                double w = s[i][2];
                for (int k = 0; k < RunSteps; k++)
                {
                    for (int j = 0; j < RunParts; j++)
                    {
                        // (the angle of a sample is the one sent a step before it: it acted until then)
                        int half = 2 * (i + k) + j - dead;
                        w += Math.Clamp(part * (s[(half >> 1) + 1][1] - w), -most, most);
                    }
                    left += (w - s[i + k + 1][2]) * (w - s[i + k + 1][2]);
                }
            }
            return left;
        }

        // the play as seen with the asked angle k steps earlier, and how badly the lines fit (their mean square miss)
        private double PlayAt(int k, int n, out double playDeg)
        {
            playDeg = double.NaN;
            double[] cnt = new double[2], sx = new double[2], sy = new double[2];
            double xx = 0, xy = 0, yy = 0;
            for (int i = k + 1; i < n - 1; i++)
            {
                if (!Joined(i + 1, k + 2)) continue;
                double speed = (s[i + 1][2] - s[i - 1][2]) / (2 * StepS), toGo = s[i - k][1] - s[i][2];
                if (Math.Abs(speed) < 0.5 || Math.Abs(speed) > 6) continue;
                int side = speed > 0 ? 0 : 1;
                cnt[side]++; sx[side] += speed; sy[side] += toGo;
                xx += speed * speed; xy += speed * toGo; yy += toGo * toGo;
            }
            if (cnt[0] < 30 || cnt[1] < 30) return double.MaxValue;
            for (int q = 0; q < 2; q++) { xx -= sx[q] * sx[q] / cnt[q]; xy -= sx[q] * sy[q] / cnt[q]; yy -= sy[q] * sy[q] / cnt[q]; }
            double slope = xx > 1e-6 ? Math.Max(0, xy / xx) : 0;
            playDeg = Math.Max(0, sy[0] / cnt[0] - sy[1] / cnt[1] - slope * (sx[0] / cnt[0] - sx[1] / cnt[1]));
            return (yy - 2 * slope * xy + slope * slope * xx) / (cnt[0] + cnt[1]);
        }

        /// <summary>The steering is worth a look in the workshop: much play, or a slow answer.</summary>
        public bool MuchPlay => !double.IsNaN(BacklashDeg) && BacklashDeg > 1.0;
        public bool SlowAnswer => !double.IsNaN(DelayS) && DelayS > 0.4;
        public bool SlowMotor => !double.IsNaN(MaxRateDegS) && MaxRateDegS < 10;
    }

    /// <summary>
    /// What is known of this vehicle's steering gear, for the steering itself. SteerDynamics tells only what the last three
    /// minutes show: on a long straight that is nothing, and the steering planned with a guess again (a fast steering, half
    /// the dead time). Here the last measured figures stand until new ones come, and are kept with the vehicle.
    /// </summary>
    public sealed class GearMemory
    {
        public const int Keep = 60;                  // measurements a figure is the middle of (ten minutes: one odd stretch counts for little)
        public const int KeptWeight = 20;            // what the figure kept from before counts for
        public const double SaveChange = 0.1;        // saved when a figure moved by so much of itself

        private readonly List<double> delays = new List<double>(), rights = new List<double>(), lefts = new List<double>(), answers = new List<double>();

        /// <summary>The figures (s, deg/s, deg/s); NaN: never measured.</summary>
        public double DelayS { get; private set; } = double.NaN;
        public double RightDegS { get; private set; } = double.NaN;
        public double LeftDegS { get; private set; } = double.NaN;

        /// <summary>How firmly the wheels go for a small angle still to go (deg/s per degree); NaN: never measured.</summary>
        public double AnswerPerS { get; private set; } = double.NaN;

        /// <summary>The slower side, or the one side known (NaN: neither).</summary>
        public double SlowerDegS => double.IsNaN(RightDegS) ? LeftDegS : double.IsNaN(LeftDegS) ? RightDegS : Math.Min(RightDegS, LeftDegS);

        /// <summary>The fastest the wheels were seen to go since the program started, to whichever side (deg/s; NaN: hardly moved).</summary>
        public double SeenDegS { get; private set; } = double.NaN;

        /// <summary>
        /// What a steering whose speed was never measured is planned with (deg/s): a good deal faster than it was seen to be. The
        /// angle asked of a steering taken for slow rises slowly, the wheels keep up with it, and so nothing is ever measured: a
        /// motor of 45 deg/s was taken for one of 10 for good, and brought a front sprayer 2 m beside its pass after every second
        /// U-turn. Faster than it is, the wheels fall behind and its speed is measured.
        /// </summary>
        public double SupposedDegS(double unknownDegS) => double.IsNaN(SeenDegS) ? unknownDegS : Math.Clamp(SeenShare * SeenDegS, unknownDegS, 60);
        public const double SeenShare = 1.5;

        private void See(SteerDynamics gear)
        {
            foreach (double seen in new[] { gear.RightSeenDegS, gear.LeftSeenDegS })
                if (!double.IsNaN(seen) && !(SeenDegS >= seen)) SeenDegS = seen;
        }

        /// <summary>From the vehicle's settings (0 or less: not measured yet).</summary>
        public void Load(double delayS, double rightDegS, double leftDegS, double answerPerS = 0)
        {
            double Kept(List<double> all, double v, double max)
            {
                all.Clear();
                if (!(v > 0 && v <= max)) return double.NaN;
                for (int i = 0; i < KeptWeight; i++) all.Add(v);
                return v;
            }
            SeenDegS = double.NaN;
            DelayS = Kept(delays, delayS, 1.5);
            RightDegS = Kept(rights, rightDegS, 100);
            LeftDegS = Kept(lefts, leftDegS, 100);
            AnswerPerS = Kept(answers, answerPerS, 50);
        }

        /// <summary>The speeds seen before the rest is known: until they are measured properly, and then forgotten (no measurement
        /// among the others).</summary>
        public void TakeEarly(SteerDynamics gear)
        {
            See(gear);
            if (rights.Count == 0 && !double.IsNaN(gear.RightMeasuredDegS)) RightDegS = gear.RightMeasuredDegS;
            if (lefts.Count == 0 && !double.IsNaN(gear.LeftMeasuredDegS)) LeftDegS = gear.LeftMeasuredDegS;
        }

        public void Take(SteerDynamics gear)
        {
            if (gear == null) return;
            See(gear);
            if (!gear.Ready) return;
            DelayS = Middle(delays, gear.DelayS, double.NaN);
            // the angle asked is held to about the kept speed, so the wheels no longer fall behind it and nothing is
            // measured: a figure once too slow would stay for good. Seen faster, it is faster
            RightDegS = Middle(rights, gear.RightMeasuredDegS, gear.RightSeenDegS);
            LeftDegS = Middle(lefts, gear.LeftMeasuredDegS, gear.LeftSeenDegS);
            AnswerPerS = Middle(answers, gear.AnswerPerS, double.NaN);
        }

        private static double Middle(List<double> all, double now, double seen)
        {
            if (!double.IsNaN(now))
            {
                all.Add(now);
                if (all.Count > Keep) all.RemoveAt(0);
            }
            else if (!double.IsNaN(seen))
            {
                for (int i = 0; i < all.Count; i++) all[i] = Math.Max(all[i], seen);
            }
            if (all.Count == 0) return double.NaN;
            var sorted = new List<double>(all);
            sorted.Sort();
            return sorted[sorted.Count / 2];
        }

        /// <summary>Whether a figure moved enough from the kept one to be saved.</summary>
        public static bool Moved(double kept, double now) => !double.IsNaN(now) && Math.Abs(now - kept) > SaveChange * Math.Max(0.1, Math.Abs(kept));
    }
}
