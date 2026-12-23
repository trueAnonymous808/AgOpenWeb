// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using AgOpenWeb.Services.Gps.Tdcp;
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    // Review fixes of the RTK bridge and TDCP: epochs slower than the fixes, the field frame, honest "alive" and exams,
    // the F9P's USB port, the MSM lock time, the exams per vehicle and the hand-back after the bridge ends.
    public partial class TdcpTests
    {
        // ---- epochs slower than the fixes (10 Hz fixes, 5 Hz raw data) ----

        // RTK for 60 s, then 30 s without; the TDCP movement comes every other fix (it covers both fixes then), on the
        // fixes between the engine says "waiting". No IMU, no steer angle: TDCP alone carries the heading.
        private static double RunHalfRate(double turnPerFix, int phase, bool withImu, out bool stayedActive, out double share)
        {
            var bridge = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 50, UseExternal = true };
            const double Dt = 0.1;
            double t = 0, e = 0, n = 0, heading = 0, sinceE = 0, sinceN = 0, worst = 0;
            int i = phase;
            stayedActive = true;
            for (; t < 60; t += Dt, i++)
            {
                double de = 3 * Dt * Math.Sin(heading), dn = 3 * Dt * Math.Cos(heading);
                e += de;
                n += dn;
                sinceE += de;
                sinceN += dn;
                bool epoch = i % 2 == 0;
                bridge.SetExternalStep(epoch ? sinceE : 0, epoch ? sinceN : 0, epoch, !epoch);
                if (epoch) sinceE = sinceN = 0;
                bridge.Step(t, true, 4, e, n, 3, heading, withImu ? heading * 180 / Math.PI : double.NaN, double.NaN, 0, out _, out _);
            }
            for (double end = t + 30; t < end; t += Dt, i++)
            {
                heading += turnPerFix;
                double de = 3 * Dt * Math.Sin(heading), dn = 3 * Dt * Math.Cos(heading);
                e += de;
                n += dn;
                sinceE += de;
                sinceN += dn;
                bool epoch = i % 2 == 0;
                bridge.SetExternalStep(epoch ? sinceE : 0, epoch ? sinceN : 0, epoch, !epoch);
                if (epoch) sinceE = sinceN = 0;
                bridge.Step(t, false, 5, e + 0.5, n - 0.3, 3, heading, withImu ? heading * 180 / Math.PI : double.NaN, double.NaN, 0, out double be, out double bn);
                if (!bridge.Active) { stayedActive = false; break; }
                worst = Math.Max(worst, Math.Sqrt((be - e) * (be - e) + (bn - n) * (bn - n)));
            }
            share = bridge.ExternalShare;
            return worst;
        }

        // ---- recheck 2: the anchor is known or it is not ----

        // the tractor drives north at 3 m/s far from the field origin; 10 Hz fixes, a TDCP epoch on every other one
        private sealed class HalfRateDrive
        {
            public double T, E = 5000, N = 3000, SinceN;
            public int I, Every = 2;   // an epoch on every 'Every'th fix

            // the next fix: returns whether an epoch came with it; (east, north) movement since the last epoch fix
            public bool Next(out double mvN)
            {
                T += 0.1;
                N += 0.3;
                SinceN += 0.3;
                I++;
                bool epoch = I % Every == 0;
                mvN = epoch ? SinceN : 0;
                if (epoch) SinceN = 0;
                return epoch;
            }
        }

        // one fix for the real bridge (and, as in FormGPS.RunTdcpExam, the exam first): returns the bridged position
        private static void FixFor(RtkBridge b, HalfRateDrive d, bool epoch, double mvN, bool rtk, double imuDeg,
            out double be, out double bn)
        {
            b.SetExternalStep(0, mvN, epoch, !epoch);
            b.Step(d.T, rtk, rtk ? 4 : 5, d.E + (rtk ? 0 : 0.5), d.N - (rtk ? 0 : 0.3), 3, 0, imuDeg, double.NaN, 0, out be, out bn);
        }

        [TestCase(0.0, 0)]
        [TestCase(0.0, 1)]
        [TestCase(0.004, 0)]
        [TestCase(0.004, 1)]
        public void Bridge_TdcpAtHalfTheFixRate_NoExpiryAndNoOvercount(double turn, int phase)
        {
            double worst = RunHalfRate(turn, phase, false, out bool active, out double share);
            Assert.That(active, Is.True, "a fix without a new epoch must not end the bridge");
            Assert.That(worst, Is.LessThan(0.05));
            Assert.That(share, Is.EqualTo(1).Within(1e-9));
        }

        [TestCase(0.0)]
        [TestCase(0.004)]
        public void Bridge_TdcpAtHalfTheFixRate_WithImuCountsEachMovementOnce(double turn)
        {
            double worst = RunHalfRate(turn, 1, true, out bool active, out double share);
            Assert.That(active, Is.True);
            Assert.That(worst, Is.LessThan(0.05), "the dead-reckoned fix between epochs must be replaced, not added to");
            Assert.That(share, Is.EqualTo(1).Within(1e-9));
        }

        [Test]
        public void Bridge_ShareOfStepsWithTheMeasuredMovement()
        {
            var bridge = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 50, UseExternal = true };
            double t = 0, n = 0;
            for (; t < 10; t += 0.1, n += 0.3) bridge.Step(t, true, 4, 0, n, 3, 0, 0, double.NaN, 0, out _, out _);
            for (int k = 0; k < 100; k++, t += 0.1, n += 0.3)
            {
                // a quarter waiting, a quarter measured, half broken (dead reckoning on the IMU)
                int q = k % 4;
                bridge.SetExternalStep(0, 0.3, q == 0, q == 1);
                bridge.Step(t, false, 5, 0, n, 3, 0, 0, double.NaN, 0, out _, out _);
            }
            Assert.That(bridge.Active, Is.True);
            Assert.That(bridge.ExternalShare, Is.EqualTo(0.5).Within(0.02));
        }

        [Test]
        public void Engine_EpochsSlowerThanFixes_SayWaitingNotBroken()
        {
            List<Ephemeris> ephs = Constellation();
            var engine = new TdcpEngine();
            engine.SetPosition(Lat, Lon, Height);
            foreach (Ephemeris e in ephs) engine.Feed(Encode1019(e));

            double sumE = 0, sumN = 0, gotE = 0, gotN = 0;
            for (int k = 0; k <= 40; k++)
            {
                if (k % 2 == 0) engine.Feed(EncodeMsm4(1074, Tow0 + k * 0.1, Observe(ephs, k).Obs, false));   // 5 Hz
                if (k > 0)
                {
                    TrueMove(k, out double e, out double n);
                    sumE += e;
                    sumN += n;
                }
                engine.Take(out double te, out double tn, out bool valid, out bool waiting);   // 10 Hz
                if (k == 0) continue;
                if (k % 2 == 1)
                {
                    Assert.That(valid, Is.False);
                    Assert.That(waiting, Is.True, "no epoch since the last fix, the chain intact");
                }
                else
                {
                    Assert.That(valid, Is.True, engine.Last?.Reason);
                    Assert.That(waiting, Is.False);
                    gotE += te;
                    gotN += tn;
                }
            }
            Assert.That(gotE, Is.EqualTo(sumE).Within(0.01));
            Assert.That(gotN, Is.EqualTo(sumN).Within(0.01));
        }

        [Test]
        public void Engine_ABrokenChainIsNotWaiting()
        {
            List<Ephemeris> ephs = Constellation();
            var engine = new TdcpEngine();
            engine.SetPosition(Lat, Lon, Height);
            foreach (Ephemeris e in ephs) engine.Feed(Encode1019(e));
            engine.Feed(EncodeMsm4(1074, Tow0, Observe(ephs, 0).Obs, false));
            engine.Feed(EncodeMsm4(1074, Tow0 + 0.1, Observe(ephs, 1).Obs, false));
            engine.Take(out _, out _, out bool valid, out _);
            Assert.That(valid, Is.True);
            // a gap of 2 s: the next epoch cannot be tied to the one before
            engine.Feed(EncodeMsm4(1074, Tow0 + 2.1, Observe(ephs, 21).Obs, false));
            engine.Take(out _, out _, out bool valid2, out bool waiting2);
            Assert.That(valid2, Is.False);
            Assert.That(waiting2, Is.False);
        }

        [Test]
        public void Engine_AliveOnlyWithGoodSolutions()
        {
            List<Ephemeris> ephs = Constellation();
            var engine = new TdcpEngine();
            engine.SetPosition(Lat, Lon, Height);
            // carrier phase comes, but no ephemerides: no TDCP solution at all
            for (int k = 0; k < 10; k++) engine.Feed(EncodeMsm4(1074, Tow0 + k * 0.1, Observe(ephs, k).Obs, false));
            Assert.That(engine.Epochs, Is.EqualTo(10));
            Assert.That(engine.GoodEpochs, Is.EqualTo(0));
            Assert.That(engine.SinceEpochS, Is.LessThan(2));
            Assert.That(engine.Alive, Is.False, "epochs that all fail are not TDCP");

            foreach (Ephemeris e in ephs) engine.Feed(Encode1019(e));
            for (int k = 10; k < 13; k++) engine.Feed(EncodeMsm4(1074, Tow0 + k * 0.1, Observe(ephs, k).Obs, false));
            Assert.That(engine.GoodEpochs, Is.GreaterThan(0));
            Assert.That(engine.Alive, Is.True);
        }

        // ---- MSM4 lock time: a re-lock between two epochs that shows the same coarse indicator ----

        [Test]
        public void Solver_ALockShorterThanTheEpochGapIsASlip()
        {
            List<Ephemeris> ephs = Constellation();
            TdcpSolver s = Solver(ephs);
            int high = HighSatellite(ephs);
            s.Process(Observe(ephs, 0));
            s.Process(Observe(ephs, 1, null, p => p == high ? 32 : 30000));   // 32-63 ms: a lock that just began
            // 100 ms later it reads 32-63 ms again: it can only have re-locked in between (and the phase jumped)
            TdcpResult r = s.Process(Observe(ephs, 2, p => p == high ? 2 * 0.19 : 0, p => p == high ? 32 : 30100));
            Assert.That(r.Ok, Is.True, r.Reason);
            Assert.That(r.Slips, Is.EqualTo(1));
            TrueMove(2, out double e2, out double n2);
            Assert.That(r.East, Is.EqualTo(e2).Within(0.002));
            Assert.That(r.North, Is.EqualTo(n2).Within(0.002));
        }

        // ---- the field's frame: positions kept by the bridge are in the old frame ----

        [Test]
        public void Smoother_SlowHandBackWorksTheOffsetOffAtTheGivenTimeConstant()
        {
            var s = new FixStepSmoother();
            double t = 0, n = 0;
            for (; t < 5; t += 0.1, n += 0.3) s.Step(t, FixStepSmoother.QualityKey(5, true), false, 0, n, 3, 0, out _, out _);
            // the bridge ran out: the raw float position is 0.5 m east of where the bridge had it
            s.Step(t, FixStepSmoother.QualityKey(5, false), false, 0.5, n, 3, 0, out _, out _);
            Assert.That(s.OffsetM, Is.EqualTo(0.5).Within(1e-6));
            double afterOneS = double.NaN;
            for (int k = 1; k <= 600; k++)
            {
                t += 0.1;
                n += 0.3;
                s.Step(t, FixStepSmoother.QualityKey(5, false), false, 0.5, n, 3, 0, out _, out _, RtkBridge.FloatBlendS);
                if (k == 10) afterOneS = s.OffsetM;
            }
            Assert.That(afterOneS, Is.GreaterThan(0.49), "no sideways shift within a pass");
            Assert.That(s.OffsetM, Is.EqualTo(0.5 * Math.Exp(-1)).Within(0.01), "after one time constant");
        }

        // ---- recheck N1: the anchor of a fresh, reset or exam bridge whose first RTK fix is a waiting fix ----

        [TestCase(false)]
        [TestCase(true)]
        public void Bridge_FirstRtkFixWaitingFarFromTheOrigin_DoesNotCollapse(bool resetFirst)
        {
            var bridge = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 50, UseExternal = true };
            if (resetFirst)
            {
                // RTK somewhere else (another frame) first
                for (double t0 = 0; t0 < 10; t0 += 0.1)
                {
                    bridge.SetExternalStep(0, 0.3, true);
                    bridge.Step(t0, true, 4, -200, 100 + t0 * 3, 3, 0, double.NaN, double.NaN, 0, out _, out _);
                }
                bridge.ResetPosition();
            }
            double t = 20, e = 5000, n = 3000;
            bridge.SetExternalStep(0, 0, false, true);   // the only RTK fix: no epoch since the previous fix
            bridge.Step(t, true, 4, e, n, 3, 0, double.NaN, double.NaN, 0, out _, out _);
            double worst = 0;
            for (int k = 1; k <= 100; k++)
            {
                t += 0.1;
                n += 0.3;
                bool epoch = k % 2 == 0;
                bridge.SetExternalStep(0, epoch ? 0.6 : 0, epoch, !epoch);
                bridge.Step(t, false, 5, e + 0.5, n - 0.3, 3, 0, double.NaN, double.NaN, 0, out double be, out double bn);
                Assert.That(bridge.Active, Is.True);
                worst = Math.Max(worst, Math.Sqrt((be - e) * (be - e) + (bn - n) * (bn - n)));
            }
            Assert.That(worst, Is.LessThan(0.05));
        }

        [TestCase(0)]
        [TestCase(1)]
        public void Exam_StartingOnAWaitingFix_TakesTheRealBridgesAnchor(int phase)
        {
            // as in FormGPS: the real bridge runs on every fix; the exam starts on a fix of its own (here a waiting one
            // for phase 1), stepped before the real bridge's step of that fix
            var real = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 50 };
            double t = 0, e = 5000, n = 3000, sinceN = 0;
            int i = phase;
            for (; t < 60; t += 0.1, i++)
            {
                n += 0.3;
                sinceN += 0.3;
                bool epoch = i % 2 == 0;
                real.SetExternalStep(0, epoch ? sinceN : 0, epoch, !epoch);
                if (epoch) sinceN = 0;
                real.Step(t, true, 4, e, n, 3, 0, double.NaN, double.NaN, 0, out _, out _);
            }
            n += 0.3;
            sinceN += 0.3;
            bool startEpoch = i % 2 == 0;
            var exam = new RtkBridge { BlendGnss = false, MaxSeconds = 1e9, MaxErrorCm = 1e9, UseExternal = true };
            exam.CopyLearningFrom(real);
            exam.SetExternalStep(0, startEpoch ? sinceN : 0, startEpoch, !startEpoch);
            exam.Step(t, true, 4, e, n, 3, 0, double.NaN, double.NaN, 0, out _, out _);
            if (!startEpoch) exam.CopyAnchorFrom(real);
            if (startEpoch) sinceN = 0;
            t += 0.1;
            i++;
            double worst = 0;
            for (double end = t + 30; t < end; t += 0.1, i++)
            {
                n += 0.3;
                sinceN += 0.3;
                bool epoch = i % 2 == 0;
                exam.SetExternalStep(0, epoch ? sinceN : 0, epoch, !epoch);
                if (epoch) sinceN = 0;
                exam.Step(t, false, 5, e, n, 3, 0, double.NaN, double.NaN, 0, out double se, out double sn);
                Assert.That(exam.Active, Is.True);
                worst = Math.Max(worst, Math.Sqrt((se - e) * (se - e) + (sn - n) * (sn - n)));
            }
            Assert.That(worst, Is.LessThan(0.05), "an exam is not hundreds of metres off");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Bridge_AnRtkBlipOfWaitingFixesBetweenTwoTdcpBridges_NoJumpBack(bool firstExpired)
        {
            var d = new HalfRateDrive();
            var b = new RtkBridge { MaxSeconds = firstExpired ? 3 : 120, MaxErrorCm = 50, UseExternal = true };
            for (int k = 0; k < 300; k++) { bool ep = d.Next(out double m); FixFor(b, d, ep, m, true, double.NaN, out _, out _); }
            // outage 1: 10 s (TDCP carries it, or it runs out after 3 s)
            for (int k = 0; k < 100; k++) { bool ep = d.Next(out double m); FixFor(b, d, ep, m, false, double.NaN, out _, out _); }
            Assert.That(b.Now, Is.EqualTo(firstExpired ? RtkBridge.Phase.Expired : RtkBridge.Phase.Bridging));
            b.MaxSeconds = 120;   // (the second one may run its full time)
            // RTK back for one fix, a fix without a new epoch
            bool epBlip = d.Next(out double mBlip);
            if (epBlip)
            {
                FixFor(b, d, true, mBlip, false, double.NaN, out _, out _);   // one more outage fix: the blip is a waiting one
                epBlip = d.Next(out mBlip);
            }
            Assert.That(epBlip, Is.False);
            FixFor(b, d, false, 0, true, double.NaN, out _, out _);
            // outage 2
            double worst = 0;
            for (int k = 0; k < 100; k++)
            {
                bool ep = d.Next(out double m);
                FixFor(b, d, ep, m, false, double.NaN, out double be, out double bn);
                Assert.That(b.Active, Is.True);
                worst = Math.Max(worst, Math.Sqrt((be - d.E) * (be - d.E) + (bn - d.N) * (bn - d.N)));
            }
            Assert.That(worst, Is.LessThan(0.05), "no jump back by the first outage's travel");
            // RTK back: what would be filed is the real error, not the jump
            bool epEnd = d.Next(out double mEnd);
            FixFor(b, d, epEnd, mEnd, true, double.NaN, out _, out _);
            Assert.That(b.LastErrorAtEndCm, Is.LessThan(5));
        }

        // ---- recheck 3: a bridge that ends on a waiting RTK fix hands its anchor over in the RTK frame ----

        [Test]
        public void Bridge_EndingOnAWaitingRtkFix_LeavesNoEndErrorInTheAnchor()
        {
            // 2.5 Hz epochs: several fixes without one in a row
            var d = new HalfRateDrive { Every = 4 };
            var real = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 500, UseExternal = true };
            for (int k = 0; k < 300; k++) { bool ep = d.Next(out double m); FixFor(real, d, ep, m, true, double.NaN, out _, out _); }
            // outage 1: TDCP 2 cm per epoch off to the east, so the bridge ends about half a metre off
            double endWorst = 0;
            while (d.T < 40 || d.I % 4 != 0)
            {
                bool ep = d.Next(out double m);
                real.SetExternalStep(ep ? 0.02 : 0, m, ep, !ep);
                real.Step(d.T, false, 5, d.E + 0.5, d.N - 0.3, 3, 0, double.NaN, double.NaN, 0, out double be, out _);
                endWorst = be - d.E;
            }
            Assert.That(real.Active, Is.True);
            Assert.That(endWorst, Is.GreaterThan(0.3), "the test needs a real end error");
            // RTK back on a fix without a new epoch (the next one has none either)
            bool epBack = d.Next(out double mBack);
            Assert.That(epBack, Is.False);
            FixFor(real, d, false, mBack, true, double.NaN, out _, out _);
            Assert.That(real.Active, Is.False);

            // a TDCP exam started on the next fix (waiting too) takes the real bridge's anchor
            bool ep1 = d.Next(out double m1);
            Assert.That(ep1, Is.False);
            Assert.That(RtkBridge.CanStartTdcpExam(real, true), Is.True);
            var exam = new RtkBridge { BlendGnss = false, MaxSeconds = 1e9, MaxErrorCm = 1e9, UseExternal = true };
            exam.SetExternalStep(0, m1, false, true);
            exam.Step(d.T, true, 4, d.E, d.N, 3, 0, double.NaN, double.NaN, 0, out _, out _);
            exam.CopyAnchorFrom(real);
            FixFor(real, d, false, m1, true, double.NaN, out _, out _);

            // RTK blips off: a second bridge (from the real one), with correct TDCP; the exam goes on beside it
            var second = real;
            double worstBridge = 0, worstExam = 0;
            for (int k = 0; k < 100; k++)
            {
                bool ep = d.Next(out double m);
                exam.SetExternalStep(0, m, ep, !ep);
                exam.Step(d.T, false, 5, d.E, d.N, 3, 0, double.NaN, double.NaN, 0, out double se, out double sn);
                worstExam = Math.Max(worstExam, Math.Sqrt((se - d.E) * (se - d.E) + (sn - d.N) * (sn - d.N)));
                FixFor(second, d, ep, m, false, double.NaN, out double be, out double bn);
                Assert.That(second.Active, Is.True);
                worstBridge = Math.Max(worstBridge, Math.Sqrt((be - d.E) * (be - d.E) + (bn - d.N) * (bn - d.N)));
            }
            Assert.That(worstBridge, Is.LessThan(0.05), "the second bridge does not pull back by the first one's end error");
            Assert.That(worstExam, Is.LessThan(0.05), "the exam is not offset by it either");
        }

        public enum ExamStart { AppStart, AfterFieldReset, AfterExpiredBridge }

        [TestCase(ExamStart.AppStart)]
        [TestCase(ExamStart.AfterFieldReset)]
        [TestCase(ExamStart.AfterExpiredBridge)]
        public void Exam_StartingOnAWaitingFix_IsNeverOffByTheAnchor(ExamStart when)
        {
            var d = new HalfRateDrive();
            var real = new RtkBridge { MaxSeconds = 2, MaxErrorCm = 50 };
            if (when == ExamStart.AfterFieldReset)
            {
                d.E = -200;
                for (int k = 0; k < 100; k++) { bool ep = d.Next(out double m); FixFor(real, d, ep, m, true, 0, out _, out _); }
                real.ResetPosition();
                d.E = 5000;   // the new field's frame
            }
            else if (when == ExamStart.AfterExpiredBridge)
            {
                for (int k = 0; k < 100; k++) { bool ep = d.Next(out double m); FixFor(real, d, ep, m, true, 0, out _, out _); }
                for (int k = 0; k < 50; k++) { bool ep = d.Next(out double m); FixFor(real, d, ep, m, false, 0, out _, out _); }
                Assert.That(real.Now, Is.EqualTo(RtkBridge.Phase.Expired));
            }
            // RTK (back); the first fix of it has no new epoch
            if (d.I % 2 == 1) { bool ep0 = d.Next(out double m0); FixFor(real, d, ep0, m0, false, 0, out _, out _); }

            RtkBridge exam = null;
            double worst = 0, examStartT = double.NaN;
            for (int k = 0; k < 400; k++)
            {
                bool ep = d.Next(out double m);
                if (k == 0) Assert.That(ep, Is.False, "the test starts on a waiting fix");
                if (exam == null)
                {
                    if (RtkBridge.CanStartTdcpExam(real, !ep))
                    {
                        exam = new RtkBridge { BlendGnss = false, MaxSeconds = 1e9, MaxErrorCm = 1e9, UseExternal = true };
                        exam.CopyLearningFrom(real);
                        exam.SetExternalStep(0, m, ep, !ep);
                        exam.Step(d.T, true, 4, d.E, d.N, 3, 0, 0, double.NaN, 0, out _, out _);
                        if (!ep) exam.CopyAnchorFrom(real);
                        examStartT = d.T;
                    }
                }
                else
                {
                    exam.SetExternalStep(0, m, ep, !ep);
                    exam.Step(d.T, false, 5, d.E, d.N, 3, 0, 0, double.NaN, 0, out double se, out double sn);
                    worst = Math.Max(worst, Math.Sqrt((se - d.E) * (se - d.E) + (sn - d.N) * (sn - d.N)));
                }
                real.SetExternalStep(0, m, ep, !ep);
                real.Step(d.T, true, 4, d.E, d.N, 3, 0, 0, double.NaN, 0, out _, out _);
            }
            Assert.That(exam, Is.Not.Null);
            Assert.That(d.T - examStartT, Is.GreaterThan(30));
            Assert.That(worst, Is.LessThan(0.05), "an exam is not metres or kilometres off");
        }

        [Test]
        public void Engine_ATransportStallStaysWaitingAndTheCatchUpCountsOnce()
        {
            List<Ephemeris> ephs = Constellation();
            var engine = new TdcpEngine();
            engine.SetPosition(Lat, Lon, Height);
            foreach (Ephemeris e in ephs) engine.Feed(Encode1019(e));
            engine.Feed(EncodeMsm4(1074, Tow0, Observe(ephs, 0).Obs, false));
            engine.Feed(EncodeMsm4(1074, Tow0 + 0.1, Observe(ephs, 1).Obs, false));
            engine.Take(out _, out _, out bool valid, out _);
            Assert.That(valid, Is.True);
            System.Threading.Thread.Sleep(1700);   // nothing arrives for longer than the solver's gap
            engine.Take(out _, out _, out bool v2, out bool waiting);
            Assert.That(v2, Is.False);
            Assert.That(waiting, Is.True, "silence on the wire is not a gap in GPS time");
            // the stalled epochs arrive at once: still chained (0.1 s apart in GPS time)
            for (int k = 2; k <= 5; k++) engine.Feed(EncodeMsm4(1074, Tow0 + k * 0.1, Observe(ephs, k).Obs, false));
            engine.Take(out double te, out double tn, out bool v3, out _);
            Assert.That(v3, Is.True);
            double sumE = 0, sumN = 0;
            for (int k = 2; k <= 5; k++) { TrueMove(k, out double de, out double dn); sumE += de; sumN += dn; }
            Assert.That(te, Is.EqualTo(sumE).Within(0.01));
            Assert.That(tn, Is.EqualTo(sumN).Within(0.01));
        }

        [Test]
        public void Bridge_AStallIsCaughtUpOnce_AndWithoutAHeadingSensorALongStallEndsTheBridge()
        {
            // with an IMU: 2 s of waiting fixes, then one movement covering all of it
            var bridge = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 50, UseExternal = true };
            double t = 0, n = 0;
            for (; t < 60; t += 0.1, n += 0.3)
            {
                bridge.SetExternalStep(0, 0.3, true);
                bridge.Step(t, true, 4, 0, n, 3, 0, 0, double.NaN, 0, out _, out _);
            }
            n -= 0.3;   // the loop above stepped one ahead
            double since = 0, worst = 0;
            for (int k = 0; k < 60; k++, t += 0.1)
            {
                n += 0.3;
                since += 0.3;
                bool epoch = k < 5 || k == 25 || k > 25;   // stalled from k = 5 to 24
                bridge.SetExternalStep(0, epoch ? since : 0, epoch, !epoch);
                if (epoch) since = 0;
                bridge.Step(t, false, 5, 0.5, n - 0.3, 3, 0, 0, double.NaN, 0, out double be, out double bn);
                Assert.That(bridge.Active, Is.True);
                worst = Math.Max(worst, Math.Sqrt(be * be + (bn - n) * (bn - n)));
            }
            Assert.That(worst, Is.LessThan(0.05));
            Assert.That(bridge.ExternalShare, Is.LessThan(1), "a long wait is not counted as TDCP");

            // without a heading sensor: waiting for ever cannot carry the bridge
            var blind = new RtkBridge { MaxSeconds = 120, MaxErrorCm = 50, UseExternal = true };
            t = 0;
            n = 0;
            for (; t < 60; t += 0.1, n += 0.3)
            {
                blind.SetExternalStep(0, 0.3, true);
                blind.Step(t, true, 4, 0, n, 3, 0, double.NaN, double.NaN, 0, out _, out _);
            }
            double startT = t;
            for (; t < startT + 5 && (t == startT || blind.Active); t += 0.1, n += 0.3)
            {
                blind.SetExternalStep(0, 0, false, true);
                blind.Step(t, false, 5, 0, n, 3, 0, double.NaN, double.NaN, 0, out _, out _);
            }
            Assert.That(blind.Active, Is.False);
            Assert.That(t - startT, Is.LessThan(2.5));
        }

        // ---- recheck N4: a profile change during a bridge ----

    }
}
