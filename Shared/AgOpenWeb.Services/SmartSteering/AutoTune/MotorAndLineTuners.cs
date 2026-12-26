// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering.AutoTune
{
    /// <summary>What a tuner found: nothing yet, fine as it is, or a change with its reason.</summary>
    public enum TuneVerdict { Collecting, Good, Oscillates, DeadBand, Slow, Weaves, ReturnsSlowly, Recommend, ZoneBelowNoise, ZoneAboveNoise, ZoneFlickers, MotorHunts, RollZeroOff, AcquireOvershoots, AcquireSlow, StaysToOneSide, IntegralWaves, TurnOvershoots, TurnEndsWide, FusionDrifts, FusionNoisy, SensorNotLinear }

    /// <summary>
    /// Steer motor tuning (Kp and minimum PWM) from the wanted and the reported wheel angle while autosteer works:
    /// - swinging round the wanted angle while it is held, and the motor's own answer (LoopGain) strong enough to
    ///   swing: the gain is too high. Rough ground and a trembling asked angle look the same whatever the gain;
    /// - stopping short of a held angle: the motor does not start moving for small errors (minimum PWM);
    /// - following changes late: the gain is too low.
    /// Pure logic, fed fix by fix.
    /// </summary>
    public class MotorTune
    {
        public const double HeldDeg = 0.3;             // the wanted angle changed less than this over the last second: held
        public const int MinHeldSamples = 200;
        public const int MinAllSamples = 300;
        public const double SwingPerS = 1.0, SwingRmsDeg = 0.3;
        public const double ShortDeg = 0.6;
        public const double SlowS = 0.6;
        public const double StuckDeg = 0.4;        // the wheels standing still this far from a held angle: the motor does not start
        public const double StillDeg = 0.15;       // the reading moved less than this over half a second: standing still
        public const int MinPwmStep = 5;
        public const double MinKpStep = 0.05;      // a Kp raise smaller than this share is not worth a change
        private const double WindowS = 60;

        // How fast the wheels turn per degree of error (1/s) times how late they do (s). Turning after the error by that
        // much, the wheels swing for ever at pi/2 (1.57) whatever the motor, and come to the angle quickest without
        // swinging at about 0.4-0.5. On the Dec 2026 recordings (Kp 35 taken down to 12 for "swinging" that never got
        // less) it was 0.56 at first and 0.33 at the end, the wheels turning half as fast.
        public const double LoopSwings = 0.9;
        public const double LoopWeak = 0.4;
        public const double LoopEnough = 0.6;      // a late answer from here on is dead time: more gain does not cure it
        private const double LoopFit = 0.3;        // the share of the wheels' turning the error explains, at least

        private struct Sample { public double T, Set, Act; }
        private readonly List<Sample> samples = new List<Sample>();
        // all that was steered, on the line or beside it: only for a motor too weak to get there (see RecommendWeak)
        private readonly List<Sample> steered = new List<Sample>();
        private readonly object sync = new object();

        // the lowest Kp seen swinging: a slow answer is never cured by going back to it (a long dead time looks slow
        // at any Kp). Kept over Reset (that only drops the samples); forgotten when the values change by hand.
        private int swungAtKp = int.MaxValue;

        // the lowest minimum PWM the motor may go back to: under it it stopped short of the angle (-1: none known). One for
        // the plain and the fast gain's tuner: it is the same motor
        private sealed class MinPwmLimit { public int Floor = -1; }
        private readonly MinPwmLimit minPwmLimit;

        /// <param name="sameMotor">The other tuner of the same motor (the gain above 12 km/h beside the plain one); null: alone.</param>
        public MotorTune(MotorTune? sameMotor = null) { minPwmLimit = sameMotor?.minPwmLimit ?? new MinPwmLimit(); }

        public int Count { get { lock (sync) return samples.Count; } }

        public void Reset() { lock (sync) samples.Clear(); }

        /// <summary>The motor's setting changed, or the tractor: also what was steered beside the line is from before.</summary>
        public void ResetAll() { lock (sync) { samples.Clear(); steered.Clear(); } }

        /// <summary>Another tractor or values changed by hand: the Kp that swung says nothing any more.</summary>
        public void ForgetKpLimit() { lock (sync) { swungAtKp = int.MaxValue; minPwmLimit.Floor = -1; } }

        /// <summary>The dead zone in use (degrees): the wheels may stand that far from the angle by design.</summary>
        public double DeadZoneDeg { get; set; }

        public void AddSample(double timeS, double wantedDeg, double reportedDeg, double speedKmh, bool steering)
        {
            lock (sync)
            {
                if (!steering || speedKmh < 2) return;
                samples.Add(new Sample { T = timeS, Set = wantedDeg, Act = reportedDeg });
                while (samples.Count > 0 && timeS - samples[0].T > WindowS) samples.RemoveAt(0);
            }
        }

        /// <summary>A fix with the module steering, wherever the tractor is.</summary>
        public void AddSteered(double timeS, double wantedDeg, double reportedDeg)
        {
            lock (sync)
            {
                steered.Add(new Sample { T = timeS, Set = wantedDeg, Act = reportedDeg });
                while (timeS - steered[0].T > WindowS) steered.RemoveAt(0);
            }
        }

        /// <summary>
        /// A motor so weak that the tractor weaves. The judgement above waits for an angle that is held and drops what it has
        /// when the line is lost: with a weak motor the tractor weaves decimetres wide, no angle is ever held, and the gain that
        /// was the cause stayed for good (40 minutes, 18 km/h, +-35 cm). How fast the wheels turn per degree of error, times how
        /// late, needs neither: a loop this weak is far from swinging, whatever the tractor does meanwhile.
        /// </summary>
        public TuneVerdict RecommendWeak(int kp, out int newKp)
        {
            lock (sync)
            {
                newKp = kp;
                // A quick motor turns too much between two readings to be measured this way and passes for a weak one (1.6 read
                // 0.4). It is on its way in 0.6-0.9 s though, a weak one in 1.1-1.4 s, in every minute of the work.
                double loop = LoopGain(steered, out double answerS);
                if (!(loop < LoopWeak && answerS > WeakAnswerS)) return TuneVerdict.Collecting;
                int ceiling = swungAtKp == int.MaxValue ? 200 : (int)Math.Floor(swungAtKp * 0.9);
                double raise = Math.Max(1.15, Math.Min(WeakMostRaise, 0.5 * (LoopWeak + LoopEnough) / loop));
                newKp = Math.Min(ceiling, Math.Max(kp + 1, (int)Math.Round(kp * raise)));
                if (newKp - kp >= Math.Max(1, kp * MinKpStep)) return TuneVerdict.Slow;
                newKp = kp;
                return TuneVerdict.Good;
            }
        }
        private const double WeakMostRaise = 1.4;
        private const double WeakAnswerS = 1.0;    // the dead time and the time the motor needs for two thirds of the way

        /// <summary>The findings: delay of the wheel behind the wanted angle, swing and shortfall while held.</summary>
        public void Measure(out double delayS, out double swingPerS, out double swingRmsDeg, out double shortDeg, out int heldCount)
        {
            lock (sync)
            {
                delayS = Delay(samples);
                swingPerS = 0; swingRmsDeg = 0; shortDeg = 0; heldCount = 0;
                var errors = new List<double>();
                double sumSq = 0, heldTime = 0;
                int crossings = 0;
                double lastError = double.NaN, lastT = double.NaN;
                int back = 0;
                for (int i = 0; i < samples.Count; i++)
                {
                    while (back < i && samples[i].T - samples[back + 1].T >= 1) back++;
                    bool held = samples[i].T - samples[back].T >= 0.9 && Math.Abs(samples[i].Set - samples[back].Set) < HeldDeg;
                    if (!held) { lastError = double.NaN; continue; }
                    double e = samples[i].Set - samples[i].Act;
                    errors.Add(Math.Abs(e));
                    sumSq += e * e;
                    if (!double.IsNaN(lastError) && samples[i].T - lastT < 0.5)
                    {
                        heldTime += samples[i].T - lastT;
                        if (Math.Sign(e) != Math.Sign(lastError) && Math.Abs(e - lastError) > 0.1) crossings++;
                    }
                    lastError = e;
                    lastT = samples[i].T;
                }
                heldCount = errors.Count;
                if (heldCount == 0) return;
                errors.Sort();
                shortDeg = errors[errors.Count / 2];
                swingRmsDeg = Math.Sqrt(sumSq / heldCount);
                swingPerS = heldTime > 0 ? crossings / heldTime : 0;
            }
        }

        /// <summary>
        /// How far from a held angle the wheels stand still (the median, degrees): a motor that does not start for small
        /// errors stops short and stays there, also when it looks slow (it starts only once the error has grown). 0 when the
        /// wheels seldom stand still while an angle is held.
        /// </summary>
        public double StuckDegrees()
        {
            lock (sync)
            {
                var stuck = new List<double>();
                int heldCount = 0, back = 0, still = 0;
                for (int i = 0; i < samples.Count; i++)
                {
                    while (back < i && samples[i].T - samples[back + 1].T >= 1) back++;
                    bool held = samples[i].T - samples[back].T >= 0.9 && Math.Abs(samples[i].Set - samples[back].Set) < HeldDeg;
                    if (!held) continue;
                    heldCount++;
                    while (still < i && samples[i].T - samples[still].T > 0.5) still++;
                    if (samples[i].T - samples[still].T < 0.4) continue;   // not half a second of readings to judge
                    double lo = double.MaxValue, hi = double.MinValue;
                    for (int k = still; k <= i; k++)
                    {
                        lo = Math.Min(lo, samples[k].Act);
                        hi = Math.Max(hi, samples[k].Act);
                    }
                    if (hi - lo < StillDeg) stuck.Add(Math.Abs(samples[i].Set - samples[i].Act));
                }
                if (heldCount == 0 || stuck.Count < 0.3 * heldCount) return 0;
                stuck.Sort();
                return stuck[stuck.Count / 2];
            }
        }

        /// <summary>
        /// The steering's loop: how fast the wheels turn per degree of error, times how late (see LoopSwings). NaN when the
        /// error does not explain how the wheels turn (they stood still, the ground turned them, too few samples).
        /// </summary>
        public double LoopGain() => LoopGain(samples, out _);

        private double LoopGain(List<Sample> samples, out double answerS)
        {
            answerS = double.NaN;
            lock (sync)
            {
                const int Lags = 11;             // 0 to 1 s, by tenths
                var gain = new double[Lags];
                var fit = new double[Lags];
                int best = -1;
                for (int lag = 0; lag < Lags; lag++)
                {
                    double see = 0, ser = 0, srr = 0;
                    int n = 0, j = 0;
                    for (int i = 1; i + 1 < samples.Count; i++)
                    {
                        double span = samples[i + 1].T - samples[i - 1].T;
                        if (span <= 0.02 || span > 0.6) continue;
                        double at = samples[i].T - lag * 0.1;
                        if (at < samples[0].T) continue;
                        while (j + 1 < i && samples[j + 1].T <= at) j++;
                        Sample a = samples[j], b = samples[j + 1];
                        if (at < a.T || b.T - a.T > 0.3) continue;
                        double part = b.T > a.T ? Math.Min(1, (at - a.T) / (b.T - a.T)) : 0;
                        double e = a.Set - a.Act + part * (b.Set - b.Act - a.Set + a.Act);
                        double rate = (samples[i + 1].Act - samples[i - 1].Act) / span;
                        // far off the angle the motor runs at its limit
                        if (Math.Abs(e) > 3) continue;
                        see += e * e;
                        ser += e * rate;
                        srr += rate * rate;
                        n++;
                    }
                    if (n < MinHeldSamples || see < 1e-6 || srr < 1e-6 || ser <= 0) continue;
                    gain[lag] = ser / see;
                    fit[lag] = ser * ser / see / srr;
                    if (best < 0 || fit[lag] > fit[best]) best = lag;
                }
                if (best < 0 || fit[best] < LoopFit) return double.NaN;
                double late = best;
                if (best > 0 && best < Lags - 1)
                {
                    // between the tenths: the top of the parabola through the three
                    double bend = fit[best - 1] - 2 * fit[best] + fit[best + 1];
                    if (bend < -1e-9) late += Math.Max(-0.5, Math.Min(0.5, 0.5 * (fit[best - 1] - fit[best + 1]) / bend));
                }
                answerS = late * 0.1 + 1 / gain[best];
                return gain[best] * late * 0.1;
            }
        }

        // how long the reported angle follows the wanted one: the shift (0 to 1.5 s) that matches them best
        private static double Delay(List<Sample> s)
        {
            if (s.Count < 50) return double.NaN;
            double mean = 0;
            foreach (Sample x in s) mean += x.Set;
            mean /= s.Count;
            double var = 0;
            foreach (Sample x in s) var += (x.Set - mean) * (x.Set - mean);
            if (Math.Sqrt(var / s.Count) < 0.5) return double.NaN;   // the wanted angle hardly moved: nothing to time

            double best = double.MaxValue, bestShift = 0;
            for (double shift = 0; shift <= 1.5001; shift += 0.1)
            {
                double sum = 0;
                int n = 0, j = 0;
                foreach (Sample x in s)
                {
                    double at = x.T + shift;
                    while (j + 1 < s.Count && s[j + 1].T <= at) j++;
                    if (s[j].T > at || j + 1 >= s.Count) continue;
                    double d = s[j].Act - x.Set;
                    sum += d * d;
                    n++;
                }
                if (n < 30) continue;
                double rms = sum / n;
                if (rms < best) { best = rms; bestShift = shift; }
            }
            return bestShift;
        }

        /// <summary>
        /// What to change: the new Kp and minimum PWM (the same values when nothing should change). highPwm: the
        /// minimum PWM is raised only while 1.2 x it stays within it - the firmware drives small errors with 1.2 x the
        /// minimum, above the high PWM it drove small errors harder than big ones.
        /// </summary>
        public TuneVerdict Recommend(int kp, int minPwm, out int newKp, out int newMinPwm, int highPwm = 255)
        {
            int minPwmTop = Math.Min(100, SteerAutoGuard.MinPwmCap(highPwm));
            newKp = kp;
            newMinPwm = minPwm;
            double delay, swingPerS, swingRms, shortfall;
            int held;
            Measure(out delay, out swingPerS, out swingRms, out shortfall, out held);
            if (held < MinHeldSamples || Count < MinAllSamples) return TuneVerdict.Collecting;

            double loop = LoopGain();
            if (swingPerS > SwingPerS && swingRms > SwingRmsDeg && loop > LoopSwings)
            {
                // The motor gets Kp x error + minimum PWM. Where the minimum is the bigger part of it, it is the minimum that
                // throws the wheels past the angle: a motor that turns at once (a speed controlled one as the Keya) hunts
                // with any Kp, and the Kp went down to its limit without a cure. Not back to where the motor stopped short.
                lock (sync)
                {
                    if (minPwm > kp * swingRms && minPwm > Math.Max(0, minPwmLimit.Floor))
                    {
                        newMinPwm = Math.Max(Math.Max(0, minPwmLimit.Floor), minPwm - MinPwmStep);
                        swungAtKp = int.MaxValue;   // that Kp swung with the bigger minimum
                        return TuneVerdict.Oscillates;
                    }
                }
                lock (sync) swungAtKp = Math.Min(swungAtKp, kp);
                newKp = Math.Max(1, (int)Math.Round(kp * 0.85));
                return TuneVerdict.Oscillates;
            }
            // stopping short: the motor does not start for small errors. Standing still away from the angle says the same
            // (and a Kp raised for a late answer would only make it swing): the minimum PWM first
            // Late and standing still at half of that: the motor waits for the error to grow before it starts.
            double stuck = StuckDegrees(), stuckLimit = Math.Max(StuckDeg, 1.5 * DeadZoneDeg);
            bool late = !double.IsNaN(delay) && delay > SlowS;
            if ((shortfall > ShortDeg || stuck > stuckLimit || (late && stuck > stuckLimit * 0.5)) && minPwm < minPwmTop)
            {
                newMinPwm = Math.Min(minPwmTop, minPwm + MinPwmStep);
                lock (sync) minPwmLimit.Floor = Math.Max(minPwmLimit.Floor, newMinPwm);
                return TuneVerdict.DeadBand;
            }
            if (loop < LoopWeak || (late && !(loop > LoopEnough)))
            {
                int ceiling;
                // well under a Kp that swung (just under it swings again soon: down, up, down for ever)
                lock (sync) ceiling = swungAtKp == int.MaxValue ? 200 : Math.Min(swungAtKp - 1, (int)Math.Floor(swungAtKp * 0.9));
                newKp = Math.Min(Math.Min(200, ceiling), Math.Max(kp + 1, (int)Math.Round(kp * 1.15)));
                if (newKp > kp && newKp - kp >= Math.Max(1, kp * MinKpStep)) return TuneVerdict.Slow;
                newKp = kp;   // just under the Kp that swung: what is left of the delay is the steering's own dead time
            }
            return TuneVerdict.Good;
        }
    }

    /// <summary>
    /// Holding the line, not coming onto it: after autosteer takes a line (after a U-turn, a line picked up by hand, the
    /// distance jumping by more than 25 cm from one fix to the next: another line, a line moved) the tractor is on it once
    /// it has stayed within 5 cm for 4 m, or after 60 m at the latest. (Crossing it once is not enough: what it runs over then was
    /// taken for a weave and the look-ahead made longer, which held 18 of 40 simulated tractors 1 to 5 cm worse.) Drifting off slowly is not a new line: a setting that weaves
    /// wide is judged, not left out. Coming onto the line is the acquire tuner's; the distances of it
    /// (decimetres to metres) in the line tuners' and the change check's figures say how often a line was picked up,
    /// not how well it is held.
    /// </summary>
    public sealed class LineSettle
    {
        public const double JumpM = 0.25, OnM = 0.05, StayM = 4, MaxWaitM = 60, MovedWaitM = 30;
        public const double MovedM = 1;   // the line moved by hand: the first metre still has the old distance in it

        private double waited, near, lastE = double.NaN, lastN, lastOff;

        public bool Settled { get; private set; }

        /// <summary>The driver moved the line and the tractor is not on it yet: that distance is no steering error.</summary>
        public bool Moved { get; private set; }

        /// <summary>The driver moved the line (nudged it, snapped it to the tractor): coming onto it starts again.</summary>
        public void LineMoved()
        {
            Settled = false;
            Moved = true;
            waited = near = 0;
        }

        public void Reset()
        {
            Settled = false;
            Moved = false;
            waited = near = 0;
            lastE = double.NaN;
        }

        /// <summary>One fix; whether it belongs to holding the line.</summary>
        public bool Update(double east, double north, double offLineM, bool onLine)
        {
            if (!onLine || double.IsNaN(offLineM))
            {
                Reset();
                return false;
            }
            double step = double.IsNaN(lastE) ? 0 : Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
            lastE = east;
            lastN = north;
            bool jumped = step > 0 && Math.Abs(offLineM - lastOff) > JumpM;
            lastOff = offLineM;
            double off = Math.Abs(offLineM);
            if (Settled)
            {
                if (jumped)
                {
                    Settled = false;
                    waited = near = 0;
                }
            }
            else
            {
                waited += step;
                near = off < OnM ? near + step : 0;
                // (a line moved by hand is decimetres away: nothing to run over from)
                if (Moved ? (off < OnM && waited >= MovedM) || waited >= MovedWaitM : near >= StayM || waited >= MaxWaitM)
                {
                    Settled = true;
                    Moved = false;
                }
            }
            return Settled;
        }
    }

    /// <summary>
    /// When the motor and dead-zone tuners may learn: only while the line is held (as the look-ahead tuner: on the
    /// line with good fix data, see LineSettle), and never while it is being lost. Losing the line, the wheels slam
    /// from stop to stop and the angle asked runs ahead of them: that looks like a motor that does not start (a minimum
    /// PWM raise) or one that hunts, while the cause is the guidance. A held fix farther off than LosingM marks the
    /// line as being lost; learning waits until it has been held for QuietS after that. The weave grows before it
    /// gets that wide: when a loss begins (LossBegan) the two tuners drop what they have collected.
    /// </summary>
    public sealed class MotorLearnGate
    {
        public const double LosingM = 0.3;
        public const double QuietS = 20;

        private double lostAtS = double.NegativeInfinity;

        public void Reset() => lostAtS = double.NegativeInfinity;

        /// <summary>The last fix began losing the line.</summary>
        public bool LossBegan { get; private set; }

        /// <summary>One fix: whether its wheel angle may go to the motor and dead-zone tuners.</summary>
        public bool MayLearn(double timeS, bool held, double offLineM)
        {
            LossBegan = false;
            if (!held || double.IsNaN(offLineM)) return false;
            if (Math.Abs(offLineM) > LosingM)
            {
                // the weave grew to this from within LosingM: what was learnt just before is part of it
                LossBegan = timeS - lostAtS > QuietS;
                lostAtS = timeS;
            }
            return timeS - lostAtS > QuietS;
        }
    }

    /// <summary>
    /// A longer hold for a line being lost skips the simulated try-out and is kept by the change check (see
    /// LookAheadTune.LosingLine). Not for ever: a weave with another cause (Kp, the motor's dead time, play, swinging
    /// back after a correction drop) would drive the hold up to its limit and leave it there. So at most MaxInRow such
    /// raises in a row, more only while the weave keeps shrinking; and one is kept only while it is not much worse.
    /// </summary>
    public sealed class LostLineRaises
    {
        public const int MaxInRow = 2;
        public const double Shrank = 0.9;          // the weave narrower than this share of the last raise's: the raises help
        public const double LostLineCm = 15;       // weaving wider than this, the figures change by chance

        private int inRow;
        private double lastWeaveM = double.NaN;

        /// <summary>Whether a raise for a lost line, with the weave now (m), may skip the simulation and the check.</summary>
        public bool MayBypass(double weaveM) =>
            inRow < MaxInRow || (!double.IsNaN(lastWeaveM) && weaveM < lastWeaveM * Shrank);

        /// <summary>Such a raise was made.</summary>
        public void Bypassed(double weaveM)
        {
            inRow++;
            lastWeaveM = weaveM;
        }

        /// <summary>Values changed by hand, a plain hold change or the look-ahead's change undone: the row starts again.</summary>
        public void Reset()
        {
            inRow = 0;
            lastWeaveM = double.NaN;
        }

        /// <summary>
        /// A hold change made: a raise that skipped the checks for a lost line counts in the row; a raise for a lost line
        /// the simulation accepted leaves the row as it is; any other hold change ends it.
        /// </summary>
        public void HoldChanged(bool losingLine, bool bypassed, double weaveM)
        {
            if (bypassed) Bypassed(weaveM);
            else if (!losingLine) Reset();
        }

        /// <summary>A change undone: only the look-ahead's own ends the row (another tuner's says nothing about it).</summary>
        public void Undone(bool lookAhead)
        {
            if (lookAhead) Reset();
        }

        /// <summary>A raise for a lost line that the check found worse stays only while it is not much worse.</summary>
        public static bool KeepDespiteWorse(double beforeCm, double afterCm) => afterCm <= Math.Max(LostLineCm, 2 * beforeCm);
    }

    /// <summary>
    /// Look-ahead tuning from the distance off a straight or curved line while autosteer holds it:
    /// crossing the line often (a weave) wants a longer look-ahead, staying off it for long a shorter one.
    /// </summary>
    public class LookAheadTune
    {
        public const double SampleEveryM = 0.5;
        public const int MinSamples = 200;              // 100 m
        public const double WeavePer10m = 0.8, WeaveRmsM = 0.025;
        public const double SlowPer10m = 0.15, SlowRmsM = 0.04;
        public const double CrossBandM = 0.01;           // a crossing counts only from one side of this band to the other
        private const int MaxSamples = 600;              // the last 300 m

        private readonly List<double> offsets = new List<double>();
        private double lastE = double.NaN, lastN = double.NaN, run;
        private readonly object sync = new object();

        public int Count { get { lock (sync) return offsets.Count; } }

        public void Reset()
        {
            lock (sync) { offsets.Clear(); runIds.Clear(); fromUndone.Clear(); lastE = lastN = double.NaN; run = 0; }
        }

        // every sample ever added is numbered: the samples from trialFromSeq on were taken while a change was on trial
        private long addedSeq, trialFromSeq = long.MaxValue;

        // beside each sample: kept from a trial that was undone (the mark stays through later undos)
        private readonly List<bool> fromUndone = new List<bool>();

        /// <summary>A change goes on trial now: what is measured from here on belongs to it (see ResetKeepingLostLine).</summary>
        public void MarkTrialStart()
        {
            lock (sync) trialFromSeq = addedSeq;
        }

        /// <summary>
        /// Another tuner's change undone: what was collected goes, except the runs where the line was being lost. Undoing
        /// some other change says nothing about those, and they are what a longer look-ahead is for. A weave during the
        /// undone trial may have been that change's own doing: those runs still count for the weave, but they alone do not
        /// make a raise for a lost line that skips the simulated try-out and the change check (LosingLine).
        /// </summary>
        public void ResetKeepingLostLine()
        {
            lock (sync)
            {
                var sq = new Dictionary<int, double>();
                var n = new Dictionary<int, int>();
                long firstSeq = addedSeq - offsets.Count;
                // each run's own spread: weaving wider than LostM is losing the line
                for (int i = 0; i < offsets.Count; i++)
                {
                    int id = runIds[i];
                    sq[id] = (sq.TryGetValue(id, out double s) ? s : 0) + offsets[i] * offsets[i];
                    n[id] = (n.TryGetValue(id, out int c) ? c : 0) + 1;
                }
                var keptOffsets = new List<double>();
                var keptRuns = new List<int>();
                var keptUndone = new List<bool>();
                for (int i = 0; i < offsets.Count; i++)
                {
                    int id = runIds[i];
                    if (Math.Sqrt(sq[id] / n[id]) <= LostM) continue;
                    keptOffsets.Add(offsets[i]);
                    keptRuns.Add(id);
                    // this trial's samples, and those an earlier undone trial left
                    keptUndone.Add(fromUndone[i] || firstSeq + i >= trialFromSeq);
                }
                Reset();
                offsets.AddRange(keptOffsets);
                runIds.AddRange(keptRuns);
                fromUndone.AddRange(keptUndone);
                trialFromSeq = long.MaxValue;   // the trial is over with its undo
            }
        }

        // which unbroken run (a pass, mostly) each sample is from: a pull to one side is steady within a pass, but turns
        // with the driving direction (a slope pulls left one way and right the other)
        private readonly List<int> runIds = new List<int>();
        private int runId;

        /// <summary>One fix while autosteer holds a line (onLine false breaks the run).</summary>
        public void AddSample(double east, double north, double offLineM, bool onLine)
        {
            lock (sync)
            {
                if (!onLine) { lastE = double.NaN; return; }
                if (double.IsNaN(lastE)) { lastE = east; lastN = north; run = 0; runId++; return; }
                run += Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                lastE = east;
                lastN = north;
                if (run < SampleEveryM) return;
                run = 0;
                offsets.Add(offLineM);
                runIds.Add(runId);
                fromUndone.Add(false);
                addedSeq++;
                if (offsets.Count > MaxSamples)
                {
                    offsets.RemoveAt(0);
                    runIds.RemoveAt(0);
                    fromUndone.RemoveAt(0);
                }
            }
        }

        public void Measure(out double rmsM, out double crossingsPer10m)
        {
            lock (sync)
            {
                rmsM = 0;
                crossingsPer10m = 0;
                if (offsets.Count == 0) return;
                double sum = 0;
                int side = 0, crossings = 0;
                foreach (double x in offsets)
                {
                    sum += x * x;
                    int s = x > CrossBandM ? 1 : x < -CrossBandM ? -1 : 0;
                    if (s != 0)
                    {
                        if (side != 0 && s != side) crossings++;
                        side = s;
                    }
                }
                rmsM = Math.Sqrt(sum / offsets.Count);
                crossingsPer10m = crossings / (offsets.Count * SampleEveryM / 10);
            }
        }

        /// <summary>
        /// How the tractor comes back after it has been off the line: for each time it was off (beyond a band of half its
        /// spread), the time off on the other side that follows soon after it came back, as a share of it (0 when it stayed
        /// on the line); the median of them. Near 1: it swings across and back - a weave, however long its waves. Near 0:
        /// it comes back without going past.
        /// </summary>
        public double OvershootRatio()
        {
            lock (sync) return Overshoot(offsets, runIds);
        }

        /// <param name="runs">which unbroken run each sample is from: an overshoot is within one (the next pass starting
        /// on the other side is not one); null: all one run</param>
        internal static double Overshoot(List<double> d, List<int> runs = null)
        {
            if (d.Count < 10) return 0;
            double sq = 0;
            foreach (double x in d) sq += x * x;
            double band = Math.Max(CrossBandM, 0.5 * Math.Sqrt(sq / d.Count));

            // the times off: side, peak, first and last sample beyond the band
            var side = new List<int>();
            var peak = new List<double>();
            var from = new List<int>();
            var to = new List<int>();
            for (int i = 0; i < d.Count; i++)
            {
                int s = d[i] > band ? 1 : d[i] < -band ? -1 : 0;
                if (s == 0) continue;
                int last = side.Count - 1;
                bool sameRun = runs == null || i == 0 || runs[i] == runs[i - 1];
                if (last >= 0 && side[last] == s && to[last] == i - 1 && sameRun)
                {
                    to[last] = i;
                    peak[last] = Math.Max(peak[last], Math.Abs(d[i]));
                }
                else
                {
                    side.Add(s);
                    peak.Add(Math.Abs(d[i]));
                    from.Add(i);
                    to.Add(i);
                }
            }
            if (side.Count < 3) return 0;
            var ratios = new List<double>();
            for (int k = 0; k + 1 < side.Count; k++)
            {
                int gap = from[k + 1] - to[k];
                bool soon = gap <= Math.Max(4, 0.35 * (to[k] - from[k] + 1))
                    && (runs == null || runs[from[k + 1]] == runs[to[k]]);   // through the line quickly, as when swinging across it
                ratios.Add(side[k + 1] != side[k] && soon ? Math.Min(2, peak[k + 1] / peak[k]) : 0);
            }
            ratios.Sort();
            return ratios[ratios.Count / 2];
        }

        /// <summary>
        /// How much of the distance off the line is a steady pull to one side within each run (0 to 1): the share of the
        /// mean square that the runs' own means make up. A slope pulls one way on one pass and the other way back.
        /// </summary>
        public double PullShare()
        {
            lock (sync)
            {
                double total = 0, within = 0;
                int i = 0;
                while (i < offsets.Count)
                {
                    int j = i;
                    double sum = 0;
                    while (j < offsets.Count && runIds[j] == runIds[i]) sum += offsets[j++];
                    double mean = sum / (j - i);
                    for (int k = i; k < j; k++)
                    {
                        total += offsets[k] * offsets[k];
                        within += (offsets[k] - mean) * (offsets[k] - mean);
                    }
                    i = j;
                }
                return total > 0 ? 1 - within / total : 0;
            }
        }

        public const double WeaveOvershoot = 0.5, CleanOvershoot = 0.3;
        public const double LostM = 0.1;   // weaving wider than this: the line is being lost

        /// <summary>
        /// The last recommendation is a longer hold because the line is being lost (weaving wider than LostM). That is
        /// measured on the tractor: the simulated try-out must not hold it back, and the change check must not undo it
        /// for a few centimetres on calm passes (its figures leave out the passes where the line was lost).
        /// </summary>
        public bool LosingLine { get; private set; }

        /// <summary>The weave (rms distance off the line, m) the last recommendation was made from (0 while collecting).</summary>
        public double WeaveM { get; private set; }

        /// <summary>
        /// The look-ahead hold distance to use (the same when nothing should change), within min..max. Weaving: crossing the
        /// line often, or swinging across it and back in long waves. Returning slowly: few crossings, off for long, coming
        /// back without going past - and not a steady pull to one side (a slope, an offset): that is the integral's and the
        /// side-hill compensation's, and a look-ahead shortened for it ends up weaving.
        /// </summary>
        // the line lost also without the runs kept from an undone trial (those may be the undone change's own weave)
        private bool LostWithoutUndoneTrial()
        {
            lock (sync)
            {
                double sum = 0;
                int n = 0;
                for (int i = 0; i < offsets.Count; i++)
                {
                    if (fromUndone[i]) continue;
                    sum += offsets[i] * offsets[i];
                    n++;
                }
                return n >= MinSamples && Math.Sqrt(sum / n) > LostM;
            }
        }

        public TuneVerdict Recommend(double hold, double min, double max, out double newHold)
        {
            newHold = hold;
            LosingLine = false;
            WeaveM = 0;
            if (Count < MinSamples) return TuneVerdict.Collecting;
            double rms, crossings;
            Measure(out rms, out crossings);
            double over = OvershootRatio();
            if (rms > WeaveRmsM && (crossings > WeavePer10m || over > WeaveOvershoot))
            {
                // a wide weave (the line being lost): a bigger step, every minute counts
                LosingLine = rms > LostM && LostWithoutUndoneTrial();
                WeaveM = rms;
                newHold = Math.Min(max, Math.Round(hold * (LosingLine ? 1.25 : 1.1), 1));
                return TuneVerdict.Weaves;
            }
            bool steadyPull = PullShare() > 0.5;
            if (crossings < SlowPer10m && rms > SlowRmsM && !steadyPull && over < CleanOvershoot)
            {
                newHold = Math.Max(min, Math.Round(hold * 0.9, 1));
                return TuneVerdict.ReturnsSlowly;
            }
            return TuneVerdict.Good;
        }
    }

    /// <summary>
    /// Side-hill compensation from the wheel angle needed to hold a straight line at each roll: holding the line, the
    /// wheels stand at what the slope needs, whatever the compensation gave and the guidance added. The slope of
    /// wheel angle over roll is the compensation (the guidance adds roll * -factor, so factor = -slope).
    /// </summary>
    public class SideHillTune
    {
        public const double SampleEveryM = 0.5;
        public const int MinSamples = 300;
        public const double MinRollSpreadDeg = 3;     // the roll seen must span this much (10th to 90th percentile)
        public const double MinFit = 0.3;              // R²
        public const double OnLineM = 0.05, StraightDeg = 5;
        private const int MaxSamples = 3000;

        private readonly List<double> rolls = new List<double>(), angles = new List<double>();
        private double lastE = double.NaN, lastN = double.NaN, run;
        private readonly object sync = new object();

        public int Count { get { lock (sync) return rolls.Count; } }

        /// <summary>A roll reading to learn from: the IMU's 88888 (none) or NaN is not, nor anything no field slope gives.</summary>
        public static bool RollValid(double rollDeg) => !double.IsNaN(rollDeg) && Math.Abs(rollDeg) <= 30;

        public void Reset()
        {
            lock (sync) { rolls.Clear(); angles.Clear(); lastE = lastN = double.NaN; run = 0; }
        }

        public void AddSample(double east, double north, double rollDeg, double reportedDeg, double offLineM, bool onLine)
        {
            lock (sync)
            {
                if (!onLine || !RollValid(rollDeg) || Math.Abs(offLineM) > OnLineM || Math.Abs(reportedDeg) > StraightDeg) { lastE = double.NaN; return; }
                if (double.IsNaN(lastE)) { lastE = east; lastN = north; run = 0; return; }
                run += Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
                lastE = east;
                lastN = north;
                if (run < SampleEveryM) return;
                run = 0;
                rolls.Add(rollDeg);
                angles.Add(reportedDeg);
                if (rolls.Count > MaxSamples) { rolls.RemoveAt(0); angles.RemoveAt(0); }
            }
        }

        /// <summary>Wheel degrees per degree of roll, how well a line fits (R²) and the roll spread seen.</summary>
        public void Measure(out double slope, out double fit, out double rollSpread)
        {
            lock (sync)
            {
                slope = 0; fit = 0; rollSpread = 0;
                int n = rolls.Count;
                if (n < 3) return;
                double mx = 0, my = 0;
                for (int i = 0; i < n; i++) { mx += rolls[i]; my += angles[i]; }
                mx /= n; my /= n;
                double sxx = 0, sxy = 0, syy = 0;
                for (int i = 0; i < n; i++)
                {
                    double dx = rolls[i] - mx, dy = angles[i] - my;
                    sxx += dx * dx; sxy += dx * dy; syy += dy * dy;
                }
                if (sxx <= 0) return;
                slope = sxy / sxx;
                fit = syy > 0 ? sxy * sxy / (sxx * syy) : 0;
                var sorted = new List<double>(rolls);
                sorted.Sort();
                rollSpread = sorted[(int)(0.9 * (n - 1))] - sorted[(int)(0.1 * (n - 1))];
            }
        }

        /// <summary>The side-hill compensation to use (the same when nothing should change), within min..max.</summary>
        public TuneVerdict Recommend(double factor, double min, double max, out double newFactor)
        {
            newFactor = factor;
            if (Count < MinSamples) return TuneVerdict.Collecting;
            double slope, fit, spread;
            Measure(out slope, out fit, out spread);
            if (spread < MinRollSpreadDeg || fit < MinFit) return TuneVerdict.Collecting;
            double target = Math.Max(min, Math.Min(max, Math.Round(-slope, 2)));
            if (Math.Abs(target - factor) < 0.02) return TuneVerdict.Good;
            newFactor = target;
            return TuneVerdict.Recommend;
        }
    }

    /// <summary>
    /// Dead zone tuning from the steer angle sensor while autosteer holds an angle:
    /// - the zone should be about twice the sensor's own noise: smaller, the motor chases noise; much larger, it
    ///   reacts late;
    /// - the delay: a zone that switches on and off all the time wants a longer delay, a motor that keeps hunting
    ///   back and forth while the zone is hardly ever on wants a shorter one.
    /// </summary>
    public class DeadZoneTune
    {
        public const double HeldDeg = 0.3;
        public const int MinHeldSamples = 200;
        public const double FlickerPerMin = 30, HuntPerS = 1.5, QuietPerMin = 5;
        private const double WindowS = 60;

        // a delay the zone flickered with, and that zone: the motor hunting later does not bring it back, or the two
        // could take turns for ever. Kept over a Reset.
        private int flickeredAt = -1;
        private double flickeredZone;

        /// <summary>Other steering values, another tractor: every delay may be tried again.</summary>
        public void ForgetDelayLimit() { lock (sync) flickeredAt = -1; }

        private struct Sample { public double T, Set, Act; public bool Zone; }
        private readonly List<Sample> samples = new List<Sample>();
        private readonly object sync = new object();

        public int Count { get { lock (sync) return samples.Count; } }

        public void Reset() { lock (sync) samples.Clear(); }

        public void AddSample(double timeS, double wantedDeg, double reportedDeg, bool inDeadZone, double speedKmh, bool steering)
        {
            lock (sync)
            {
                if (!steering || speedKmh < 2) return;
                samples.Add(new Sample { T = timeS, Set = wantedDeg, Act = reportedDeg, Zone = inDeadZone });
                while (samples.Count > 0 && timeS - samples[0].T > WindowS) samples.RemoveAt(0);
            }
        }

        /// <summary>The sensor noise (degrees), dead zone switches per minute, motor direction changes per second while held.</summary>
        public void Measure(out double noiseDeg, out double switchesPerMin, out double huntsPerS, out int heldCount)
        {
            Measure(out noiseDeg, out switchesPerMin, out huntsPerS, out heldCount, out _);
        }

        /// <param name="stepDeg">The sensor's resolution when it reads in steps coarser than its noise (0 otherwise).</param>
        private void Measure(out double noiseDeg, out double switchesPerMin, out double huntsPerS, out int heldCount, out double stepDeg)
        {
            lock (sync)
            {
                noiseDeg = 0; switchesPerMin = 0; huntsPerS = 0; heldCount = 0; stepDeg = 0;
                if (samples.Count < 2) return;

                int switches = 0;
                for (int i = 1; i < samples.Count; i++) if (samples[i].Zone != samples[i - 1].Zone) switches++;
                double span = samples[samples.Count - 1].T - samples[0].T;
                switchesPerMin = span > 0 ? switches * 60 / span : 0;

                // steps of the reported angle while the wanted one is held: their spread is the noise
                var steps = new List<double>();
                var times = new List<double>();
                int back = 0;
                for (int i = 1; i < samples.Count; i++)
                {
                    while (back < i && samples[i].T - samples[back + 1].T >= 1) back++;
                    bool held = samples[i].T - samples[back].T >= 0.9 && Math.Abs(samples[i].Set - samples[back].Set) < HeldDeg;
                    if (!held || samples[i].T - samples[i - 1].T > 0.3) continue;
                    steps.Add(samples[i].Act - samples[i - 1].Act);
                    times.Add(samples[i].T - samples[i - 1].T);
                }
                heldCount = steps.Count;
                if (steps.Count < 10) return;

                var abs = new List<double>();
                foreach (double d in steps) abs.Add(Math.Abs(d));
                abs.Sort();
                // the median step of white noise is 0.674 * sigma * sqrt(2): back to the noise of one reading
                noiseDeg = abs[abs.Count / 2] / (0.674 * Math.Sqrt(2));
                double gate = 2 * noiseDeg;
                if (noiseDeg <= 0)
                {
                    // a sensor in steps (its resolution coarser than its noise): most readings repeat, the median step
                    // is zero. The noise is then the spread of the steps of about one resolution step, zeros included;
                    // with hardly any steps at all it is not known.
                    double quantum = 0;
                    int moved = 0;
                    foreach (double a in abs) if (a > 1e-9) { if (moved++ == 0) quantum = a; }
                    if (moved < 10) noiseDeg = double.NaN;
                    else
                    {
                        double sq = 0;
                        int n = 0;
                        foreach (double a in abs)
                        {
                            if (a > 1.5 * quantum) continue;
                            sq += a * a;
                            n++;
                        }
                        noiseDeg = Math.Sqrt(sq / n) / Math.Sqrt(2);
                    }
                    // a flip by one resolution step is noise, not the motor
                    gate = quantum * 1.01;
                    stepDeg = quantum;
                }
                else
                {
                    // the wheels turning are in those steps too: the motor working under the angle looked like 0.15 degrees
                    // of noise on a sensor of 0.01, and the zone grew to 0.3 for it
                    double alone = NoiseWithoutMotion();
                    if (alone < noiseDeg) noiseDeg = alone;
                }

                // the motor reverses: a real step (beyond the noise) the other way than the last real step
                int reversals = 0, lastSign = 0;
                double heldTime = 0;
                for (int i = 0; i < steps.Count; i++)
                {
                    heldTime += times[i];
                    if (Math.Abs(steps[i]) <= gate) continue;
                    int sign = Math.Sign(steps[i]);
                    if (lastSign != 0 && sign != lastSign) reversals++;
                    lastSign = sign;
                }
                huntsPerS = heldTime > 0 ? reversals / heldTime : 0;
            }
        }

        // The noise from the fourth differences of five readings in a row: what turns smoothly (up to about 1.5 Hz) all but
        // falls out of them, while noise that differs from reading to reading grows by the square root of 70. NaN: too few.
        private double NoiseWithoutMotion()
        {
            var d = new List<double>();
            int back = 0;
            for (int i = 4; i < samples.Count; i++)
            {
                while (back < i && samples[i].T - samples[back + 1].T >= 1) back++;
                bool held = samples[i].T - samples[back].T >= 0.9 && Math.Abs(samples[i].Set - samples[back].Set) < HeldDeg;
                if (!held || samples[i].T - samples[i - 4].T > 0.8) continue;
                d.Add(Math.Abs(samples[i].Act - 4 * samples[i - 1].Act + 6 * samples[i - 2].Act - 4 * samples[i - 3].Act + samples[i - 4].Act));
            }
            if (d.Count < 50) return double.NaN;
            d.Sort();
            return d[d.Count / 2] / (0.674 * Math.Sqrt(70));
        }

        /// <summary>The dead zone (degrees, one decimal) and delay to use; the same values when nothing should change.</summary>
        public TuneVerdict Recommend(double zoneDeg, int delay, double zoneMin, double zoneMax, int delayMin, int delayMax,
            out double newZoneDeg, out int newDelay)
        {
            newZoneDeg = zoneDeg;
            newDelay = delay;
            double noise, switches, hunts;
            int held;
            Measure(out noise, out switches, out hunts, out held, out double stepDeg);
            if (held < MinHeldSamples) return TuneVerdict.Collecting;

            // the noise not known (a reading that hardly ever moves): the zone stays, only the delay is judged. A sensor
            // in steps: the zone at least two of them, or every one-step flicker leaves it.
            double target = double.IsNaN(noise) ? zoneDeg
                : Math.Max(zoneMin, Math.Min(zoneMax, Math.Round(Math.Max(2 * noise, 2 * stepDeg), 1)));
            if (target - zoneDeg >= 0.1 - 1e-9)
            {
                newZoneDeg = target;
                return TuneVerdict.ZoneBelowNoise;
            }
            if (zoneDeg - target >= 0.1 - 1e-9 && zoneDeg > 2 * target)
            {
                newZoneDeg = target;
                return TuneVerdict.ZoneAboveNoise;
            }
            int tooShort;
            lock (sync)
            {
                if (Math.Abs(zoneDeg - flickeredZone) > 0.05) flickeredAt = -1;
                if (switches > FlickerPerMin && delay > flickeredAt)
                {
                    flickeredAt = delay;
                    flickeredZone = zoneDeg;
                }
                tooShort = flickeredAt;
            }
            if (switches > FlickerPerMin && delay < delayMax)
            {
                newDelay = Math.Min(delayMax, delay + 2);
                return TuneVerdict.ZoneFlickers;
            }
            if (hunts > HuntPerS && switches < QuietPerMin && delay > delayMin && delay - 1 > tooShort)
            {
                newDelay = Math.Max(delayMin, delay - 1);
                return TuneVerdict.MotorHunts;
            }
            return TuneVerdict.Good;
        }
    }

    /// <summary>
    /// The speed factor of the look-ahead, from how the line is held slowly and fast: weaving only when fast wants a
    /// bigger factor (it looks further ahead the faster it goes), staying off the line only when fast a smaller one.
    /// Both alike: the factor is right, the base look-ahead is the one to tune.
    /// </summary>
    public class LookAheadSpeedTune
    {
        public const double SlowMaxKmh = 8, FastMinKmh = 10;
        private readonly LookAheadTune slow = new LookAheadTune(), fast = new LookAheadTune();

        public int SlowCount => slow.Count;
        public int FastCount => fast.Count;

        public void Reset() { slow.Reset(); fast.Reset(); }

        public void AddSample(double east, double north, double offLineM, bool onLine, double speedKmh)
        {
            slow.AddSample(east, north, offLineM, onLine && speedKmh <= SlowMaxKmh);
            fast.AddSample(east, north, offLineM, onLine && speedKmh >= FastMinKmh);
        }

        public void Measure(bool fastSide, out double rmsM, out double crossingsPer10m)
        {
            (fastSide ? fast : slow).Measure(out rmsM, out crossingsPer10m);
        }

        /// <summary>The look-ahead speed factor to use (the same when nothing should change), one decimal, within min..max.</summary>
        public TuneVerdict Recommend(double factor, double min, double max, out double newFactor)
        {
            newFactor = factor;
            TuneVerdict s = slow.Recommend(1, 0, 10, out _), f = fast.Recommend(1, 0, 10, out _);
            if (s == TuneVerdict.Collecting || f == TuneVerdict.Collecting) return TuneVerdict.Collecting;
            if (f == TuneVerdict.Weaves && s != TuneVerdict.Weaves)
            {
                newFactor = Math.Min(max, Math.Round(factor * 1.1, 1));
                return TuneVerdict.Weaves;
            }
            if (f == TuneVerdict.ReturnsSlowly && s != TuneVerdict.ReturnsSlowly)
            {
                newFactor = Math.Max(min, Math.Round(factor * 0.9, 1));
                return TuneVerdict.ReturnsSlowly;
            }
            return TuneVerdict.Good;
        }
    }
}
