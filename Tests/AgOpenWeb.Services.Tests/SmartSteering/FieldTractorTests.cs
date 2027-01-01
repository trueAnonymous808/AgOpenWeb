// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.SmartSteering;
using System.Text;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    /// <summary>
    /// The hybrid steering as FormGPS puts it together (LQR and MPC blended, the learnt offset, the turning share, the
    /// middle of the line) on a tractor as the field recordings of 19-21 Dec 2026 show it: a sensor standing 3 degrees
    /// off, wheels that answer late and slowly, some play, and a quarter of the wheel angle lost on soft ground.
    /// </summary>
    public partial class FieldTractorTests
    {
        private const double L = 2.8, D = Math.PI / 180;

        internal sealed class Plant
        {
            public string Name;
            public double Dead = 0.2, Gain = 2, Rate = 14, Share = 0.76, YawLag = 0.15, Play = 0.6, ZeroOff = 3.2, Push = 0.35;
            public double ShareLeft = double.NaN, LeftStop = -99;   // (NaN: as to the right); the sensor's reading at the stop
            public double ShareAt(double wheel) => wheel < 0 && !double.IsNaN(ShareLeft) ? ShareLeft : Share;
        }

        internal sealed class Set
        {
            public string Name;
            public bool TurnShare = true, LongEntry = true, Firm = true, Centre = true;
            public double Calm = 4, Horizon = 4.5, HeadingWeight = double.NaN,   // (NaN: as the program weighs it)
                 LqrScale = 1, LqrHeading = 0.5;
            public bool PlayComp;
            public bool FirstTimeOut;   // nothing learnt on passes before
        }

        internal struct Start { public double Off, HeadDeg, Kmh; }

        internal sealed class Out { public double OverCm, SettleS, RmsCm, MeanCm, Busy; }

        /// <summary>The hybrid's angle, as FormGPS puts it together.</summary>
        private sealed class Hybrid
        {
            private readonly Plant p;
            private readonly Set c;
            private readonly LqrSteering lqr;
            private readonly MpcSteering mpc = new MpcSteering();
            private readonly HybridBlend blend = new HybridBlend();
            public double Answer = 1;   // how much finer the sensor reads than the wheels stand: the motor answers it so much quicker
            private double dead => Math.Min(1, p.Dead + 0.55 / (p.Gain * Answer) + 0.05);
            public readonly TurnShare Share = new TurnShare();
            public readonly List<double[]> Sent = new List<double[]>();
            public double Bias, Last;
            private readonly OffsetPace pace = new OffsetPace();
            public readonly TurnGate Gate = new TurnGate();

            // (the turning against what the model takes the wheels for, and quickly where the line is reached: as SmartSteeringStep)
            public void LearnBias(double turning, double reading, double kmh, double off)
            {
                if (Math.Abs(off) < 0.5 && !onLine) pace.Begin();
                onLine = Math.Abs(off) < 0.5;
                double between = double.IsNaN(before) ? reading : (reading + before) / 2;
                before = reading;
                if (double.IsNaN(turning) || Math.Abs(reading + Bias) >= 4) return;
                double offset = turning - Model(between, kmh);
                Bias = SteerOffset.Clamp(SteerOffset.Learn(Bias, offset, 0.1, pace.Tau(offset - Bias, 0.1, false, false)));
            }
            private double before = double.NaN;
            private bool onLine;

            public Hybrid(Plant plant, Set set, double bias)
            {
                p = plant;
                c = set;
                Bias = bias;
                Last = -bias;
                lqr = new LqrSteering { WeightHeading = c.LqrHeading };
                Sent.Add(new[] { -10.0, Last });
            }

            public double Asked(double t) { for (int i = Sent.Count - 1; i >= 0; i--) if (Sent[i][0] <= t) return Sent[i][1]; return Sent[0][1]; }
            private double Model(double w, double kmh) => c.TurnShare ? Share.Turning(w + Bias, kmh) - Bias : w;
            private double Wheels(double m, double kmh) => Math.Max(-30, Math.Min(30, c.TurnShare ? Share.WheelsFor(m + Bias, kmh) - Bias : m));

            // off the line (m, + right), heading (rad, 0 along it), the sensor's reading
            public double Angle(double t, double shifted, double head, double reading, double v)
            {
                double kmh = v * 3.6, y = 0;
                double mix = blend.Update(t, 0, shifted, head / D);
                int m = lqr.DelaySteps(dead);
                var chain = new double[m];
                for (int i = 0; i < m; i++) chain[i] = (Model(Asked(t - (i + 1) * 0.1 + 1e-6), kmh) + Bias) * D;
                lqr.WeightSteer = LqrSteering.StyleWeight((int)c.Calm, c.Firm, Math.Round(dead, 1)) * c.LqrScale;
                double u = Wheels(lqr.Steer(shifted, head, chain, v, L, 0, 30 * D) / D - Bias, kmh);
                if (mix > 0.001)
                {
                    int steps = (int)Math.Round(dead / mpc.StepS);
                    var pending = new double[steps];
                    for (int i = 0; i < steps; i++) pending[i] = Model(Asked(t - dead + i * mpc.StepS), kmh);
                    mpc.WeightMove = 3e-5 * Math.Pow(2, (c.Calm - 5) * 0.6);
                    mpc.HorizonS = c.LongEntry ? MpcSteering.EntryHorizonS(c.Horizon, dead, p.Rate * Answer, shifted, head) : c.Horizon;
                    mpc.WeightHeading = !double.IsNaN(c.HeadingWeight) ? c.HeadingWeight : c.LongEntry ? MpcSteering.EntryWeightHeading(shifted, head) : MpcSteering.PlainWeightHeading;
                    mpc.KeepWayBack = c.LongEntry ? MpcSteering.EntryShare(shifted, head) : 0;
                    var path = new List<Vec2> { new Vec2(0, y), new Vec2(0, y + 200) };
                    double um = Wheels(mpc.Solve(new MpcSteering.State
                    {
                        East = shifted,
                        North = y,
                        HeadingRad = head,
                        SpeedMs = v,
                        WheelbaseM = L,
                        WheelDeg = Model(reading, kmh),
                        MaxDeg = 30,
                        MaxRightDeg = Model(30, kmh),
                        MaxLeftDeg = -Model(-30, kmh),
                        SureRight = Share.Sure(30, kmh),
                        SureLeft = Share.Sure(-30, kmh),
                        RateDegS = p.Rate * Answer * (c.TurnShare ? Share.RateShare(kmh) : 1),
                        AnswerPerS = c.LongEntry ? MpcSteering.EntryAnswer(c.FirstTimeOut ? double.NaN : p.Gain * Answer, shifted, head) : 0,
                        BiasDeg = Bias,
                        LastDeg = Model(Last, kmh),
                        Pending = pending
                    }, path), kmh);
                    u = HybridBlend.Blend(u, um, mix);
                }
                Last = u;
                return u;
            }
        }

        internal static Out Drive(Plant p, Set c, Start st, double seconds, int seed)
        {
            var rnd = new Random(seed);
            double G() => Math.Sqrt(-2 * Math.Log(1 - rnd.NextDouble())) * Math.Cos(2 * Math.PI * rnd.NextDouble());
            double x = st.Off, y = 0, h = st.HeadDeg * D, wheel = 0, reading = 0, turning = 0, push = 0, slip = 0;
            double v = st.Kmh / 3.6;
            var play = new PlayCompensation();
            var hybrid = new Hybrid(p, c, p.ZeroOff);
            TurnShare share = hybrid.Share;
            var centre = new LineCentre();
            // learnt on the passes before (as kept in the vehicle's settings)
            for (int s = -1; s <= 1 && !c.FirstTimeOut; s += 2)
                foreach (double kmh in new[] { 4.0, 10.0 })
                    foreach (double a in new[] { 4.0, 8, 13, 22, 32 })
                    {
                        double hh = 0, w = s * a;
                        for (int i = 0; i < 400; i++) { hh += kmh / 3.6 * Math.Tan(w * p.ShareAt(w) * D) / L * 0.1 / D; share.Learn(i * 0.1, w, hh, kmh / 3.6, L, true); }
                        share.Learn(1e6, double.NaN, 0, 0, L, false);
                    }
            wheel = 0; reading = -p.ZeroOff;
            double over = 0, settle = 0, ss = 0, mean = 0, busy = 0, sign = Math.Sign(st.Off);
            int n = 0;
            for (double t = 0; t < seconds; t += 0.1)
            {
                double seen = x + G() * 0.008, head = h + G() * 0.15 * D;
                hybrid.LearnBias(hybrid.Gate.Straight(t, head, out double rate) ? Math.Atan(rate * L / v) / D : double.NaN, reading, v * 3.6, seen);
                double shifted = seen + (c.Centre ? centre.Apply(t, true) : 0);
                if (c.Centre) centre.Learn(t, seen, true);
                if (c.FirstTimeOut) share.Learn(t, reading + hybrid.Bias, head / D, v, L, true);
                double last = hybrid.Last, u = hybrid.Angle(t, shifted, head, reading, v);
                busy += Math.Abs(u - last);
                hybrid.Sent.Add(new[] { t, c.PlayComp ? play.Apply(u, p.Play) : u });
                push += -push * 0.1 / 2.5 + G() * 0.0032 * p.Push;
                slip += -slip * 0.1 / 8 + G() * 0.0025 * p.Push;
                for (int i = 0; i < 10; i++)
                {
                    double at = t + i * 0.01, r = Math.Max(-p.Rate, Math.Min(p.Rate, p.Gain * (hybrid.Asked(at - p.Dead) - reading)));
                    // the sensor moves with the gear, the wheels follow it over the play
                    reading = Math.Max(p.LeftStop, reading + r * 0.01);
                    double real = reading + p.ZeroOff;
                    wheel = Math.Max(real - p.Play / 2, Math.Min(real + p.Play / 2, wheel));
                    turning += (wheel * p.ShareAt(wheel) - turning) * 0.01 / p.YawLag;
                    h += (v * Math.Tan(turning * D) / L + push) * 0.01;
                    x += (v * Math.Sin(h) + slip) * 0.01;
                    y += v * Math.Cos(h) * 0.01;
                }
                over = Math.Max(over, -sign * x);
                if (Math.Abs(x) > 0.1) settle = t;
                if (t > 20) { ss += x * x; mean += x; n++; }
            }
            return new Out { OverCm = over * 100, SettleS = settle, RmsCm = n > 0 ? Math.Sqrt(ss / n) * 100 : 0, MeanCm = n > 0 ? mean / n * 100 : 0, Busy = busy / seconds };
        }

        internal static readonly Plant[] Plants =
        {
            new Plant { Name = "as recorded" },
            new Plant { Name = "slow motor", Gain = 1.5, Rate = 10, Dead = 0.3 },
            new Plant { Name = "good grip", Share = 0.95, Gain = 2.5, Rate = 20, Play = 0.3 },
            new Plant { Name = "soft ground", Share = 0.6, Push = 0.6, Play = 1.2 },
        };

        [Test]
        public void ItComesOntoTheLineSlowly_WithoutRunningOver()
        {
            foreach (Plant p in Plants)
                foreach (double kmh in new[] { 4.0, 5.0, 8.0 })
                    foreach (var a in new[] { (1.0, -10.0), (2.5, 0.0), (2.5, -25.0) })
                    {
                        var st = new Start { Off = a.Item1, HeadDeg = a.Item2, Kmh = kmh };
                        // (ten runs: when it was last 10 cm off is much a matter of the ground's pushes)
                        var now = Enumerable.Range(1, 10).AsParallel().Select(q => Drive(p, new Set(), st, 22, q)).ToList();
                        var plain = Enumerable.Range(1, 10).AsParallel().Select(q => Drive(p, new Set { HeadingWeight = 0.5 }, st, 22, q)).ToList();
                        string what = p.Name + ", " + kmh + " km/h, " + a;
                        // (at 8 km/h a slow motor cannot turn back in time, whatever is planned: there only no worse than before)
                        Assert.That(now.Average(q => q.OverCm), Is.LessThan(kmh < 8 ? 12 : plain.Average(q => q.OverCm) + 2), what);
                        Assert.That(now.Average(q => q.SettleS), Is.LessThan(plain.Average(q => q.SettleS) + 2), "hardly later on it: " + what);
                    }
        }

        // the steering of the recordings: to the right a quarter of the angle is lost, to the left it turns more than it
        // reads, and there it stands at its stop at 22 degrees while 30 are allowed
        [TestCase(5), TestCase(8)]
        public void AOneSidedSteeringWithAnEarlyStop_ComesOnFromBothSidesAndHolds(double kmh)
        {
            var even = new Plant();
            var oneSided = new Plant { Share = 0.72, ShareLeft = 1.2, ZeroOff = 2.6, LeftStop = -22 };
            foreach (int side in new[] { 1, -1 })
                foreach (var a in new[] { (0.6, 0.0), (2.5, 0.0), (1.0, 40.0) })
                {
                    var st = new Start { Off = side * a.Item1, HeadDeg = side * a.Item2, Kmh = kmh };
                    List<Out> Runs(Plant p) => Enumerable.Range(1, 8).AsParallel().WithDegreeOfParallelism(6).Select(q => Drive(p, new Set(), st, 40, q)).ToList();
                    List<Out> plain = Runs(even), now = Runs(oneSided);
                    string what = "from " + side * a.Item1 + " m, " + side * a.Item2 + " degrees";
                    Assert.That(now.Average(q => q.RmsCm), Is.LessThan(plain.Average(q => q.RmsCm) + 1), what);
                    Assert.That(now.Average(q => q.OverCm), Is.LessThan(plain.Average(q => q.OverCm) + 6), what);
                    Assert.That(now.Average(q => q.SettleS), Is.LessThan(plain.Average(q => q.SettleS) + 2), what);
                }
        }

        [Test]
        public void TheHeadingWeighsMoreOnlyComingOn_WithoutAJump()
        {
            Assert.That(MpcSteering.EntryWeightHeading(0.2, 0.05), Is.EqualTo(MpcSteering.PlainWeightHeading), "holding the line: as before");
            Assert.That(MpcSteering.EntryWeightHeading(-1.5, 0), Is.EqualTo(MpcSteering.EntryWeight));
            Assert.That(MpcSteering.EntryWeightHeading(0, -0.3), Is.EqualTo(MpcSteering.EntryWeight));
            double last = MpcSteering.PlainWeightHeading;
            for (double off = 0; off < 1.2; off += 0.05)
            {
                double w = MpcSteering.EntryWeightHeading(off, 0);
                Assert.That(w, Is.InRange(last, last + 0.2), "at " + off);
                last = w;
            }
        }

        /// <summary>
        /// The next pass chosen from this one, a pass width away: it drove at the line square on, saw too late that the wheels
        /// have to come over first, and ran 40 to 150 cm over.
        /// </summary>
        [TestCase(3), TestCase(5), TestCase(8)]
        public void FromAPassWidthAway_ItComesOnWithoutRunningOver(double kmh)
        {
            foreach (Plant p in Plants.Append(new Plant { Name = "slow and soft", Gain = 3, Rate = 9, Dead = 0.35, Share = 0.7, Play = 1 }))
                foreach (double off in new[] { 6.0, -12 })
                {
                    double seconds = 30 + Math.Abs(off) * 6 / Math.Max(1, kmh / 3);
                    var runs = Enumerable.Range(1, 3).AsParallel().Select(q => Drive(p, new Set(), new Start { Off = off, Kmh = kmh }, seconds, q)).ToList();
                    Assert.That(runs.Max(q => q.OverCm), Is.LessThan(25), p.Name + " from " + off + " m");
                }
        }

        [Test, Explicit("compares, run by name")]
        public void CompareEntriesAndHolding()
        {
            var sets = new[] { new Set { Name = "18 Dec", TurnShare = false, LongEntry = false, Firm = false, Centre = false } }
                .Concat(new[] { double.NaN, 0.5, 1, 2, 4 }.Select(w => new Set { Name = "heading " + w, HeadingWeight = w })).ToArray();
            var starts = new List<Start>();
            foreach (double kmh in new[] { 3.0, 5, 6.5 })
                foreach (var a in new[] { (0.6, 0.0), (1.0, -10.0), (1.5, -20.0), (2.5, 0.0), (2.5, -25.0) }) starts.Add(new Start { Off = a.Item1, HeadDeg = a.Item2, Kmh = kmh });
            var sb = new StringBuilder();
            foreach (Plant p in Plants)
            {
                sb.AppendLine(p.Name + "   over cm / s until within 10 cm, at 3, 5, 6.5 km/h: " + "0.6m 0, 1m -10, 1.5m -20, 2.5m 0, 2.5m -25");
                var lines = sets.AsParallel().AsOrdered().WithDegreeOfParallelism(6).Select(c =>
                {
                    string l = "  " + c.Name.PadRight(12);
                    int k = 0;
                    foreach (Start st in starts)
                    {
                        var r = Enumerable.Range(1, 3).Select(q => Drive(p, c, st, 22, q)).ToList();
                        l += (r.Average(q => q.OverCm).ToString("0") + "/" + r.Average(q => q.SettleS).ToString("0.0")).PadRight(8) + (++k % 5 == 0 ? "| " : "");
                    }
                    var hold = Enumerable.Range(1, 4).Select(q => Drive(p, c, new Start { Off = 0.01, Kmh = 8.4 }, 120, q)).ToList();
                    return l + " hold " + hold.Average(q => q.RmsCm).ToString("0.0") + " busy " + hold.Average(q => q.Busy).ToString("0.0");
                }).ToList();
                foreach (string l in lines) sb.AppendLine(l);
            }
            System.IO.File.WriteAllText(System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "field-entry.txt"), sb.ToString());
        }

        [Test, Explicit("compares, run by name")]
        public void CompareHolding()
        {
            var sets = new[]
            {
                new Set { Name = "8.0.19" }, new Set { Name = "no centre", Centre = false }, new Set { Name = "play comp", PlayComp = true },
                new Set { Name = "steer x0.5", LqrScale = 0.5 }, new Set { Name = "steer x1.5", LqrScale = 1.5 }, new Set { Name = "steer x2.5", LqrScale = 2.5 },
                new Set { Name = "heading 1.5", LqrHeading = 1.5 }, new Set { Name = "heading 4", LqrHeading = 4 }, new Set { Name = "heading 0.1", LqrHeading = 0.1 },
            };
            var plants = Plants.Concat(new[] { new Plant { Name = "no play", Play = 0 } }).ToArray();
            var sb = new StringBuilder("rms cm / steering deg/s, at 5, 8.4, 12 km/h\n");
            var jobs = plants.SelectMany(p => sets.Select(c => (p, c))).ToList();
            var lines = jobs.AsParallel().AsOrdered().WithDegreeOfParallelism(6).Select(j =>
            {
                string l = "  " + j.p.Name.PadRight(12) + j.c.Name.PadRight(16);
                foreach (double kmh in new[] { 5, 8.4, 12 })
                {
                    var h = Enumerable.Range(1, 6).Select(q => Drive(j.p, j.c, new Start { Off = 0.01, Kmh = kmh }, 220, q)).ToList();
                    l += (h.Average(q => q.RmsCm).ToString("0.00") + " / " + h.Average(q => q.Busy).ToString("0.0")).PadRight(14);
                }
                return l;
            }).ToList();
            foreach (string l in lines) sb.AppendLine(l);
            System.IO.File.WriteAllText(System.IO.Path.Combine(TestContext.CurrentContext.WorkDirectory, "field-hold.txt"), sb.ToString());
        }

        /// <summary>
        /// Autosteer on for the very first time, across the line: how little the wheels turn this tractor is not known yet, and
        /// it came at the line as if they turned it fully - 0.6 to 2 m over it.
        /// </summary>
        [TestCase(3.5), TestCase(4.5), TestCase(6)]
        public void TheFirstTimeOut_ItComesOnWithoutRunningFarOver(double kmh)
        {
            foreach (var (share, left) in new[] { (0.62, 1.15), (0.75, 0.75), (0.95, 0.95) })
                foreach (var a in new[] { (4.0, 20.0), (4.0, 80.0), (6.0, 0.0), (-4.0, 0.0) })
                {
                    var p = new Plant { Share = share, ShareLeft = left, Gain = 2.5, Rate = 14, Dead = 0.3, ZeroOff = 1 };
                    var st = new Start { Off = a.Item1, HeadDeg = a.Item2, Kmh = kmh };
                    var runs = Enumerable.Range(1, 4).AsParallel().WithDegreeOfParallelism(4).Select(q => Drive(p, new Set { FirstTimeOut = true }, st, 60, q)).ToList();
                    string what = share + ", from " + a;
                    TestContext.Out.WriteLine($"{kmh} {what}: over {runs.Average(q => q.OverCm):F0} cm, there after {runs.Average(q => q.SettleS):F0} s");
                    Assert.That(runs.Average(q => q.OverCm), Is.LessThan(kmh > 5 ? 50 : 25), what);   // (it was 40 to 117)
                }
        }

        /// <summary>Slow wheels, far turned away from the line: it went from lock to lock over it, metres wide, without end.</summary>
        [TestCase(7.9, -1.0, -50, 0.27, 1.6, 6, 0.57)]
        [TestCase(5.4, 1.0, 49, 0.23, 1.5, 5, 0.62)]
        [TestCase(4.3, 2.2, 54, 0.11, 3.6, 6, 0.75)]
        [TestCase(6.2, 2.7, 58, 0.23, 2.8, 6, 0.97)]
        public void ASlowSteeringTurnedFarAway_DoesNotSwingOverTheLine(double kmh, double off, double headDeg, double dead, double gain, double rate, double share)
        {
            var p = new Plant { Dead = dead, Gain = gain, Rate = rate, Share = share, YawLag = 0.2, Play = 0.5, Push = 0.4 };
            Out o = Drive(p, new Set(), new Start { Off = off, HeadDeg = headDeg, Kmh = kmh }, 60, 3);
            Assert.That(o.RmsCm, Is.LessThan(40), "from 20 s on: the end of coming in, no swinging over it (150-470 cm)");
        }

        /// <summary>A sensor that reads far too little one way: more turning than it says is learnt as well, not cut off.</summary>
        [Test]
        public void WheelsThatTurnMoreThanTheyRead_AreLearntWhole()
        {
            var s = new TurnShare();
            double heading = 0;
            for (int i = 0; i < 900; i++)
            {
                s.Learn(i * 0.1, -15, heading, 2, 2.8, true);
                heading -= 2 * Math.Tan(15 * 1.5 * Math.PI / 180) / 2.8 * 0.1 * 180 / Math.PI;
            }
            Assert.That(s.Measured(-15, 7.2), Is.EqualTo(1.5).Within(0.05));
            var again = new TurnShare();
            again.Load(s.Save());
            Assert.That(again.Measured(-15, 7.2), Is.EqualTo(1.5).Within(0.05), "kept with the vehicle");
            Assert.That(again.Turning(again.WheelsFor(-15, 7.2), 7.2), Is.EqualTo(-15).Within(0.01), "there and back");
        }
    }
}
