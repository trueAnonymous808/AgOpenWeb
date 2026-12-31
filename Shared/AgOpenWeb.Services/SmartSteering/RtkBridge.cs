// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// RTK bridge: when the RTK fix is lost, the antenna position is carried on from the last RTK position by dead
    /// reckoning - the GPS speed (Doppler, accurate without RTK too) along a heading from the IMU, corrected by the
    /// IMU's own drift learnt while RTK was good (or, without an IMU, from the steer angle and the wheelbase). The
    /// degraded GPS position, less the offset it shows at the loss, is blended in slowly so the dead reckoning cannot
    /// wander off for ever. The bridge ends when its estimated error or its time runs out, or when RTK is back.
    /// Pure logic: positions in local metres (east, north), heading 0 = north, clockwise.
    /// </summary>
    public class RtkBridge
    {
        public const double OffsetWindowS = 5;      // the degraded position's offset is measured over the first seconds
        public const double FloatBlendS = 60, OtherBlendS = 180;
        public const double LearnSpanS = 120, MinLearnSpanS = 30, MaxDriftDegPerS = 0.02;

        public enum Phase { Idle, Bridging, Expired }

        public double MaxSeconds = 120, MaxErrorCm = 10;

        /// <summary>
        /// How far ahead of the rear axle the antenna stands (m; behind: negative). The axle goes where the tractor points,
        /// the antenna swings sideways too as it turns: a U-turn moves it by twice this.
        /// </summary>
        public double AntennaAheadM;

        /// <summary>Blend the degraded GPS position in (off for a virtual outage: there is no degraded position then).</summary>
        public bool BlendGnss = true;

        /// <summary>The error growth (cm/s) the exams measured for this method; NaN: the built-in guess is used.</summary>
        public double LearnedRateCmPerS = double.NaN;

        /// <summary>
        /// Use a measured movement (TDCP) instead of dead reckoning where it is given; a step without it falls back
        /// to dead reckoning.
        /// </summary>
        public bool UseExternal;
        private double extE, extN;
        private bool extValid, extWaiting;
        // TDCP epochs may come slower than the fixes: a fix without a new epoch is dead-reckoned, and that part is
        // kept as 'pending' so the next measured movement (which covers the same time) replaces it, never adds to it
        private double pendE, pendN;
        // the anchor: the position at the last fix an epoch (or a break) came at, which the next TDCP movement counts
        // from. Kept on every such fix whose position is known (an RTK fix, a bridged fix); unknown after construction,
        // a reset (new frame) and an expired bridge. anchorT: when it was set (or, while unknown, when a position was
        // last known), for how long a wait is still fresh.
        private double anchorE, anchorN, anchorT = double.NegativeInfinity;
        private bool anchorKnown;
        // waiting longer than this (no TDCP movement since) cannot carry the heading or count as TDCP; the pending is still
        // kept: only the solver (a gap in GPS time = a break) decides whether the next movement covers it
        public const double StaleWaitS = 1.5;
        private int steps, extSteps;
        // nothing heard for longer than this: where the tractor went meanwhile is not known, and there is nothing to carry
        // on from. (Carried on as if it were a second, a position 2 s later in float was 2.4 m back at 8 km/h, and stayed so.)
        public const double MaxGapS = 1.5;

        /// <summary>
        /// The movement (east, north metres) since the previous fix from TDCP, before Step. waiting: no new epoch came
        /// since the previous fix but the chain is intact (the next movement will cover this fix's time too).
        /// </summary>
        public void SetExternalStep(double east, double north, bool valid, bool waiting = false)
        {
            bool ok = valid && !double.IsNaN(east) && !double.IsNaN(north) && Math.Abs(east) < 50 && Math.Abs(north) < 50;
            extE = ok ? east : 0;
            extN = ok ? north : 0;
            extValid = ok;
            extWaiting = !valid && waiting;
        }

        /// <summary>The share of this bridge's steps that had the measured movement (or waited for it), 0..1.</summary>
        public double ExternalShare => steps > 0 ? (double)extSteps / steps : 0;

        /// <summary>Whether the position the next TDCP movement counts from is known.</summary>
        public bool AnchorKnown => anchorKnown;

        /// <summary>
        /// A TDCP exam may start on this fix: on a fix with a new epoch (or a break) always; on a fix without one only
        /// when the real bridge knows where the next movement counts from (it gives the exam that anchor).
        /// </summary>
        public static bool CanStartTdcpExam(RtkBridge real, bool waiting) => !waiting || (real != null && real.anchorKnown);

        /// <summary>Where the measured movement counts from, taken from the real bridge (for an exam that starts on a fix
        /// without a new epoch: its own first fix is not where the next movement starts). Only a known anchor is taken.</summary>
        public void CopyAnchorFrom(RtkBridge other)
        {
            if (other == null || !other.anchorKnown) return;
            anchorE = other.anchorE;
            anchorN = other.anchorN;
            anchorT = other.anchorT;
            anchorKnown = true;
        }

        private void SetAnchor(double e, double n, double t)
        {
            anchorE = e;
            anchorN = n;
            anchorT = t;
            anchorKnown = true;
        }

        private void Expire()
        {
            Now = Phase.Expired;
            LastBridgeS = Seconds;
            anchorKnown = false;   // the bridged positions are no longer followed
        }

        public Phase Now { get; private set; } = Phase.Idle;
        public double Seconds { get; private set; }
        public double ErrorCm { get; private set; }
        public double LastBridgeS { get; private set; }
        public double LastErrorAtEndCm { get; private set; } = double.NaN;   // measured when RTK came back
        public int Bridges { get; private set; }
        public bool Active => Now == Phase.Bridging;
        public bool UsesImu { get; private set; }

        // learning while RTK is good: the IMU heading's offset from the GPS heading and how fast it drifts
        private readonly List<double> learnT = new List<double>(), learnDiff = new List<double>();
        // without a heading sensor: how this tractor turns by its wheels' angle
        private readonly SteerReckoner bySteer = new SteerReckoner();
        private bool hadGood;
        private double lastGoodT, lastE, lastN, lastHeading;

        // bridging
        private double startT, prevT, drE, drN, heading, offE, offN, offSum, imuOffset, imuDrift;
        private int offCount, startQuality;

        // the way just driven forwards on RTK: t, the position, and the same way summed up along the heading sensor's own
        // heading; and what each stretch of it said of the sensor's offset: t, deg
        public const double WayS = 10, WayMaxS = 30, WayMinM = 8, WayMinSpeedMs = 0.6, WayKeepS = 180, WayMaxBendDeg = 30;
        private readonly List<double[]> way = new List<double[]>(), wayOffsets = new List<double[]>();

        private void FollowWay(double t, double e, double n, double speedMs, double sensorDeg)
        {
            double all = e + n + speedMs + sensorDeg;
            double[] last = way.Count > 0 ? way[way.Count - 1] : null;
            if (last != null && t == last[0]) return;
            // standing, reversing, a gap: a new stretch (what the ones before said stays)
            if (double.IsNaN(all) || double.IsInfinity(all) || speedMs < WayMinSpeedMs) { way.Clear(); return; }
            if (last != null && (t < last[0] || t - last[0] > 1)) { way.Clear(); last = null; }
            double d = last == null ? 0 : speedMs * (t - last[0]), h = sensorDeg * Math.PI / 180;
            way.Add(new[] { t, e, n, last == null ? 0 : last[3] + d * Math.Sin(h), last == null ? 0 : last[4] + d * Math.Cos(h), h });
            while (way.Count > 2 && t - way[1][0] >= WayMaxS) way.RemoveAt(0);

            // the last ten seconds, longer when slow: where RTK says it went against where the sensor would have taken it
            double[] now = way[way.Count - 1];
            for (int i = way.Count - 2; i >= 0; i--)
            {
                double[] a = way[i];
                if (t - a[0] < WayS) continue;
                if (Math.Abs(Wrap((now[5] - a[5]) * 180 / Math.PI)) > WayMaxBendDeg) return;   // (a turn: the wheels slip)
                double we = now[1] - a[1], wn = now[2] - a[2], se = now[3] - a[3] + AntennaAheadM * (Math.Sin(now[5]) - Math.Sin(a[5])), sn = now[4] - a[4] + AntennaAheadM * (Math.Cos(now[5]) - Math.Cos(a[5]));
                if (we * we + wn * wn < WayMinM * WayMinM || se * se + sn * sn < WayMinM * WayMinM) continue;
                double off = (Math.Atan2(we, wn) - Math.Atan2(se, sn)) * 180 / Math.PI;
                // (continuous across the 0/360 seam)
                off = wayOffsets.Count > 0 ? wayOffsets[wayOffsets.Count - 1][1] + Wrap(off - wayOffsets[wayOffsets.Count - 1][1]) : Wrap(off);
                wayOffsets.Add(new[] { t, off });
                while (wayOffsets.Count > 2 && t - wayOffsets[0][0] > LearnSpanS) wayOffsets.RemoveAt(0);
                return;
            }
        }

        /// <summary>
        /// The heading sensor's offset (deg) and drift (deg/s) now, from the way just driven: twice as true as the GPS
        /// heading's average over two minutes, which has every turn's lag in it. The drift only as far as it stands out
        /// of the noise. False: nothing driven lately.
        /// </summary>
        public bool WayLearnt(double t, out double offsetDeg, out double driftDegPerS)
        {
            offsetDeg = driftDegPerS = 0;
            int n = wayOffsets.Count;
            if (n == 0) return false;
            double lastT = wayOffsets[n - 1][0], span = lastT - wayOffsets[0][0];
            if (t - lastT > WayKeepS || t < lastT) return false;
            offsetDeg = wayOffsets[n - 1][1];
            if (n < 10 || span < MinLearnSpanS) return true;
            double mt = 0, md = 0, stt = 0, std = 0, left = 0;
            foreach (double[] o in wayOffsets) { mt += o[0] / n; md += o[1] / n; }
            foreach (double[] o in wayOffsets)
            {
                stt += (o[0] - mt) * (o[0] - mt);
                std += (o[0] - mt) * (o[1] - md);
            }
            double slope = std / stt;
            foreach (double[] o in wayOffsets) left += Math.Pow(o[1] - md - slope * (o[0] - mt), 2) / n;
            // the stretches overlap: only one in WayS says something new. And with a wide margin: on the Dec 2026 recordings
            // what looked like drift was mostly the ground
            double noise = 10 * left / (stt / n) / Math.Max(1, span / WayS);
            double trust = slope * slope / (slope * slope + noise + 1e-12);
            driftDegPerS = Math.Max(-MaxDriftDegPerS, Math.Min(MaxDriftDegPerS, slope * trust));
            offsetDeg += driftDegPerS * (t - lastT + WayS / 2);   // (a stretch tells of its middle)
            return true;
        }

        /// <summary>Takes over what another bridge has learnt about the heading sensor (for a virtual outage).</summary>
        public void CopyLearningFrom(RtkBridge other)
        {
            way.Clear();
            way.AddRange(other.way);
            wayOffsets.Clear();
            wayOffsets.AddRange(other.wayOffsets);
            learnT.Clear();
            learnDiff.Clear();
            learnT.AddRange(other.learnT);
            learnDiff.AddRange(other.learnDiff);
            bySteer.CopyFrom(other.bySteer);
        }

        /// <summary>
        /// The heading sensor started again and counts from a new zero: what was learnt of the old one goes (averaged with
        /// the new one the bridge set off tens of degrees to the side). A bridge that runs keeps its heading.
        /// </summary>
        public void SensorRestarted(double sensorDeg)
        {
            ResetLearning();
            if (Now == Phase.Bridging && UsesImu && !double.IsNaN(sensorDeg))
                imuOffset = heading * 180 / Math.PI - sensorDeg - imuDrift * Seconds;
        }

        /// <summary>Another vehicle: how it turns by its wheels is forgotten too.</summary>
        public void ForgetVehicle() => bySteer.Forget();

        /// <summary>Forget what was learnt (the heading sensor changed: IMU, dual antenna or none).</summary>
        public void ResetLearning()
        {
            way.Clear();
            wayOffsets.Clear();
            learnT.Clear();
            learnDiff.Clear();
        }

        /// <summary>While RTK is good and the tractor moves: GPS heading (rad) and the heading sensor's heading (deg).</summary>
        public void Learn(double t, double gpsHeading, double imuHeadingDeg)
        {
            if (double.IsNaN(gpsHeading) || double.IsNaN(imuHeadingDeg) || double.IsInfinity(imuHeadingDeg)) return;
            double diff = Wrap(gpsHeading * 180 / Math.PI - imuHeadingDeg);
            if (learnDiff.Count > 0)
            {
                // keep it continuous across the 0/360 seam
                double last = learnDiff[learnDiff.Count - 1];
                while (diff - last > 180) diff -= 360;
                while (diff - last < -180) diff += 360;
            }
            learnT.Add(t);
            learnDiff.Add(diff);
            while (learnT.Count > 2 && t - learnT[0] > LearnSpanS)
            {
                learnT.RemoveAt(0);
                learnDiff.RemoveAt(0);
            }
        }

        /// <summary>The learnt IMU offset (deg) now and its drift (deg/s); drift 0 until enough has been seen.</summary>
        public void Learnt(out double offsetDeg, out double driftDegPerS, out bool ready)
        {
            offsetDeg = driftDegPerS = 0;
            ready = false;
            int n = learnT.Count;
            if (n < 10) return;
            double span = learnT[n - 1] - learnT[0];
            double mt = 0, md = 0;
            for (int i = 0; i < n; i++) { mt += learnT[i]; md += learnDiff[i]; }
            mt /= n;
            md /= n;
            double stt = 0, std = 0;
            for (int i = 0; i < n; i++)
            {
                stt += (learnT[i] - mt) * (learnT[i] - mt);
                std += (learnT[i] - mt) * (learnDiff[i] - md);
            }
            double slope = stt > 0 && span >= MinLearnSpanS ? std / stt : 0;
            driftDegPerS = Math.Max(-MaxDriftDegPerS, Math.Min(MaxDriftDegPerS, slope));
            offsetDeg = md + driftDegPerS * (learnT[n - 1] - mt);   // at the newest sample
            ready = span >= MinLearnSpanS;
        }

        /// <summary>
        /// One fix. rtkGood: RTK fix with fresh corrections. Raw position (local metres), GPS speed (m/s), heading of
        /// the last good fix (rad), heading sensor (IMU or dual antenna, deg; NaN without), steer angle (deg; NaN
        /// without a steer module) and wheelbase (m) for the fallback without a heading sensor. With neither a heading
        /// sensor nor a steer angle the heading cannot be followed: no bridge then (it would take every curve for a
        /// straight line). Returns the position to use (the raw one unless bridging).
        /// </summary>
        public void Step(double t, bool rtkGood, int fixQuality, double rawE, double rawN, double speedMs, double gpsHeading,
            double imuHeadingDeg, double steerDeg, double wheelbase, out double outE, out double outN)
        {
            outE = rawE;
            outN = rawN;
            // (a measured movement covers the time since its last epoch, however long)
            bool gap = t - (Now == Phase.Bridging ? prevT : lastGoodT) > MaxGapS && !(UseExternal && extValid && anchorKnown);
            if (rtkGood)
            {
                if (Now == Phase.Bridging && gap)
                {
                    LastErrorAtEndCm = double.NaN;   // the way in the gap is in it: it says nothing of the bridge
                    LastBridgeS = Seconds;
                    anchorKnown = false;
                }
                else if (Now == Phase.Bridging)
                {
                    // how far the bridge was off when RTK came back: carried on to this moment first
                    double dtEnd = Math.Max(0, Math.Min(MaxGapS, t - prevT));
                    drE += speedMs * dtEnd * Math.Sin(heading);
                    drN += speedMs * dtEnd * Math.Cos(heading);
                    LastErrorAtEndCm = Math.Sqrt((rawE - drE) * (rawE - drE) + (rawN - drN) * (rawN - drN)) * 100;
                    LastBridgeS = Seconds;
                    // back on a fix without a new epoch: the anchor kept is a bridged position, with the bridge's end
                    // error in it; moved by that error onto RTK, so nothing after starts from the old error
                    if (extWaiting && anchorKnown)
                    {
                        anchorE += rawE - drE;
                        anchorN += rawN - drN;
                    }
                }
                if (Now != Phase.Idle) way.Clear();   // (what lies between was not driven on RTK)
                FollowWay(t, rawE, rawN, speedMs, imuHeadingDeg);
                bySteer.Learn(t, gpsHeading, speedMs, steerDeg, wheelbase);
                Now = Phase.Idle;
                hadGood = true;
                lastGoodT = t;
                lastE = rawE;
                lastN = rawN;
                lastHeading = gpsHeading;
                // where the measured movement counts from: this fix, when an epoch (or a break) came with it. On a fix
                // without one the anchor stays where it was (an RTK or bridged epoch fix) - or unknown: the next epoch
                // fix sets it (a wait from here counts as fresh)
                if (!extWaiting) SetAnchor(rawE, rawN, t);
                else if (!anchorKnown) anchorT = t;
                extValid = extWaiting = false;
                return;
            }
            if (!hadGood || Now == Phase.Expired)
            {
                extValid = extWaiting = false;
                anchorKnown = false;   // a position nobody follows: no anchor
                return;
            }
            if (gap)
            {
                if (Now == Phase.Bridging) LastBridgeS = Seconds;
                Now = Phase.Expired;
                extValid = extWaiting = anchorKnown = false;
                return;
            }
            bool waitingFresh = extWaiting && t - anchorT <= StaleWaitS;
            bool canFollowHeading = !double.IsNaN(imuHeadingDeg) || (!double.IsNaN(steerDeg) && wheelbase > 0.5) || (UseExternal && (extValid || waitingFresh));
            if (double.IsNaN(rawE) || double.IsNaN(rawN) || double.IsNaN(speedMs) || double.IsInfinity(speedMs)) canFollowHeading = false;
            if (!canFollowHeading)
            {
                if (Now == Phase.Bridging) Expire();
                extValid = extWaiting = false;
                anchorKnown = false;   // no bridge carries the position: no anchor
                return;
            }

            if (Now == Phase.Idle)
            {
                // the loss: start from the last good position, carried to now
                Now = Phase.Bridging;
                Bridges++;
                startT = lastGoodT;
                prevT = lastGoodT;
                drE = lastE;
                drN = lastN;
                heading = lastHeading;
                offSum = offE = offN = 0;
                offCount = 0;
                startQuality = fixQuality;
                steps = extSteps = 0;
                // the movement from the last epoch to the last good fix is in the start position already (with no known
                // anchor nothing is pending: the first measured movement is not used, it sets the anchor)
                pendE = anchorKnown ? lastE - anchorE : 0;
                pendN = anchorKnown ? lastN - anchorN : 0;
                Learnt(out imuOffset, out imuDrift, out bool ready);
                if (WayLearnt(lastGoodT, out double wayOffset, out double wayDrift))
                {
                    imuOffset = wayOffset;
                    imuDrift = wayDrift;
                    ready = true;
                }
                UsesImu = !double.IsNaN(imuHeadingDeg) && ready;
                if (!UsesImu) imuDrift = 0;
                bySteer.Start();
            }

            double dt = Math.Max(0, Math.Min(MaxGapS, t - prevT));
            prevT = t;
            Seconds = t - startT;

            double headingWas = heading;
            bool bySteerAlone = false;
            // the heading: the IMU with its learnt offset and drift, or the steering geometry
            if (UsesImu && !double.IsNaN(imuHeadingDeg))
                heading = (imuHeadingDeg + imuOffset + imuDrift * Seconds) * Math.PI / 180;
            else if (wheelbase > 0.5 && !double.IsNaN(steerDeg))
            {
                heading += bySteer.Turned(dt, speedMs, steerDeg, wheelbase);
                bySteerAlone = !(UseExternal && (extValid || waitingFresh));
            }

            steps++;
            if (UseExternal && (extValid || waitingFresh)) extSteps++;
            bool epochFix = false;   // a fix the next measured movement counts from
            double sE = speedMs * dt * Math.Sin(heading) + AntennaAheadM * (Math.Sin(heading) - Math.Sin(headingWas));
            double sN = speedMs * dt * Math.Cos(heading) + AntennaAheadM * (Math.Cos(heading) - Math.Cos(headingWas));
            if (UseExternal && extValid)
            {
                // the measured movement: it covers the fixes dead-reckoned since the last epoch, so it replaces them.
                // From an unknown anchor its start is not known: dead reckoning this once, the anchor from here.
                if (anchorKnown)
                {
                    drE += extE - pendE;
                    drN += extN - pendN;
                }
                else
                {
                    drE += sE;
                    drN += sN;
                }
                pendE = pendN = 0;
                epochFix = true;
                // its direction also keeps the heading for a step without it
                if (Math.Sqrt(extE * extE + extN * extN) > 0.05 && speedMs > 0) heading = Math.Atan2(extE, extN);
            }
            else
            {
                drE += sE;
                drN += sN;
                if (UseExternal && extWaiting) { pendE += sE; pendN += sN; }   // the next epoch's movement replaces it
                else
                {
                    pendE = pendN = 0;   // no measured movement will cover this: the dead reckoning stands
                    epochFix = !extWaiting;
                }
            }
            extValid = extWaiting = false;

            // the degraded position's offset, measured early, then blended in slowly
            if (Seconds <= OffsetWindowS)
            {
                offE += rawE - drE;
                offN += rawN - drN;
                offCount++;
            }
            else if (offCount > 0 && BlendGnss)
            {
                double tau = startQuality == 5 ? FloatBlendS : OtherBlendS;
                double gE = rawE - offE / offCount, gN = rawN - offN / offCount;
                drE += (gE - drE) * Math.Min(1, dt / tau);
                drN += (gN - drN) * Math.Min(1, dt / tau);
            }

            ErrorCm = !double.IsNaN(LearnedRateCmPerS) ? 1 + LearnedRateCmPerS * Seconds
                : UseExternal ? 1 + 0.03 * Seconds
                : EstimateCm(Seconds, startQuality == 5, UsesImu);
            // (what the exams measured stands, but most of them were on the line: they say nothing of the turn it is in now)
            if (bySteerAlone) ErrorCm = double.IsNaN(LearnedRateCmPerS) ? Math.Max(ErrorCm, bySteer.ErrorCm) : ErrorCm + bySteer.TurnErrorCm;
            if (double.IsNaN(drE) || double.IsNaN(drN) || double.IsInfinity(drE) || double.IsInfinity(drN))
            {
                Expire();   // something went wrong in the sums: the raw position again
                return;
            }
            if (Seconds > MaxSeconds || ErrorCm > MaxErrorCm)
            {
                Expire();
                return;   // from here the raw position again (the guard takes over)
            }
            // the bridged position at an epoch fix: where the next movement counts from (also if RTK comes back on a
            // fix without a new epoch)
            if (epochFix) SetAnchor(drE, drN, t);
            outE = drE;
            outN = drN;
        }

        /// <summary>
        /// The bridge's own error estimate (cm) after some seconds: dead reckoning grows about linearly (heading
        /// error times distance); with float the blend holds it better than with DGPS; without an IMU it doubles. Half of
        /// 750 outages tried on the Dec 2026 recordings (IMU, nothing blended in) were 25 cm off to the side after 20 s:
        /// it used to say 4 cm.
        /// </summary>
        public static double EstimateCm(double seconds, bool isFloat, bool imu)
        {
            double perS = isFloat ? 0.6 : 1.2;
            if (!imu) perS *= 2;
            return 1 + perS * seconds;
        }

        /// <summary>Back to waiting (the bridge switched off): the position and the learning are forgotten.</summary>
        public void Reset()
        {
            ResetPosition();
            ResetLearning();
        }

        /// <summary>
        /// The local coordinate frame changed (a field opened or closed): every position kept is in the old frame, so
        /// it is forgotten (a running bridge stops; the next one starts from the next RTK fix). The heading sensor's
        /// learnt offset and drift stay: they do not depend on the frame.
        /// </summary>
        public void ResetPosition()
        {
            if (Now == Phase.Bridging) LastBridgeS = Seconds;
            Now = Phase.Idle;
            hadGood = false;
            way.Clear();   // (in the old frame)
            pendE = pendN = 0;
            extValid = extWaiting = false;
            anchorKnown = false;   // the old frame's anchor means nothing now
        }

        private static double Wrap(double deg)
        {
            while (deg > 180) deg -= 360;
            while (deg < -180) deg += 360;
            return deg;
        }
    }
}
