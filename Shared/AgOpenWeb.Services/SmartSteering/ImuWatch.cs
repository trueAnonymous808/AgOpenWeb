// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The IMU counts its heading from where it was switched on; what it is off the real heading is learnt while driving.
    /// Started again on its own (the module lost its power while the engine was cranked, a loose plug) it counts from
    /// somewhere else: with the old offset the heading is wrong by any angle, and by more than 90 degrees the tractor
    /// looked as if it was reversing, for good. Gone silent, the module goes on sending its last heading: turns are not
    /// seen. Both are told here, from every fix. Pure logic.
    /// </summary>
    public sealed class ImuWatch
    {
        public enum State { Ok, Restarted, Lost }

        public const double JumpDeg = 30;          // between two fixes in a row: no vehicle turns that fast
        public const double GapS = 0.6;            // longer than this between two fixes: the vehicle may have turned
        public const double SilentS = 2;           // the module's IMU summary missing so long (it came before)
        public const double SameS = 5;             // and the heading the very same so long
        public const double StepM = 2;             // the course is taken over this distance
        public const double CourseDeg = 15;        // the course turned by this, the IMU's heading not at all
        public const double MinKmh = 1.5;
        private const int Courses = 3;

        private double lastDeg = double.NaN, lastT = double.NaN, lastUptimeMs = -1;
        private double lastE, lastN, lastKmh;
        private bool unsure;
        private double beforeDeg = double.NaN, beforeCould;
        private double frozenDeg = double.NaN, sameS;
        private double stepE = double.NaN, stepN;
        private readonly List<double> courses = new List<double>();

        /// <summary>The IMU sends nothing new: its heading and roll are not to be used.</summary>
        public bool Lost => !double.IsNaN(frozenDeg);

        public void Reset()
        {
            lastDeg = lastT = frozenDeg = beforeDeg = double.NaN;
            lastUptimeMs = -1;
            Forget();
        }

        private void Forget()
        {
            sameS = 0;
            stepE = double.NaN;
            courses.Clear();
        }

        /// <summary>
        /// One fix. imuDeg: the IMU's heading as it came (NaN: none). uptimeMs: the module's time since it was switched on
        /// (-1: not known). summaryAgeS: how old the module's last IMU summary is (NaN: the firmware sends none).
        /// Restarted, once: the offset is to be taken afresh from the heading known so far.
        /// </summary>
        public State Step(double t, double imuDeg, double uptimeMs, double summaryAgeS, double east, double north, double speedKmh, double wheelbaseM)
        {
            double dt = t - lastT;   // (NaN on the first fix)
            double moved = Math.Sqrt((east - lastE) * (east - lastE) + (north - lastN) * (north - lastN));
            // (a place that leapt is no way driven: over 40 m it could have turned anywhere, and one wrong heading was believed)
            moved = Math.Min(moved, 0.5 + 1.5 * Math.Max(speedKmh, lastKmh) / 3.6 * (dt > 0 ? dt : 0));
            lastKmh = speedKmh;
            bool moduleRestarted = uptimeMs >= 0 && lastUptimeMs >= 0 && uptimeMs < lastUptimeMs;
            bool moduleRanOn = uptimeMs >= 0 && lastUptimeMs >= 0 && !moduleRestarted;
            if (uptimeMs >= 0) lastUptimeMs = uptimeMs;
            lastT = t;
            lastE = east;
            lastN = north;

            if (double.IsNaN(imuDeg))
            {
                lastDeg = double.NaN;
                Forget();
                return Lost ? State.Lost : State.Ok;
            }

            // the last value sent on and on is still no heading
            if (Lost && imuDeg == frozenDeg && !moduleRestarted) return State.Lost;

            bool came = Lost || double.IsNaN(lastDeg);
            double jump = came ? 0 : Math.Abs(Wrap(imuDeg - lastDeg));
            // the first heading after a silence was the wrong one, and this one goes on from before it
            if (!came && !moduleRestarted && jump > JumpDeg && Math.Abs(Wrap(imuDeg - beforeDeg)) <= beforeCould)
            {
                lastDeg = imuDeg;
                beforeDeg = double.NaN;
                Forget();
                return State.Ok;
            }
            double gapDeg = lastDeg;
            beforeDeg = double.NaN;
            bool same = !came && imuDeg == lastDeg;
            lastDeg = imuDeg;
            frozenDeg = double.NaN;

            // after a gap: as far as the wheels could have turned it on the way (the module ran on: the IMU counted it)
            double could = !(dt > GapS) ? JumpDeg
                : moduleRanOn ? 360
                : JumpDeg + moved * Math.Tan(HeadingLead.MaxWheelDeg * Math.PI / 180) / Math.Max(1, wheelbaseM) * 180 / Math.PI;
            // (a heading that leapt and was followed by a silence: nothing said yet that it was true)
            if (came || moduleRestarted || jump > could || (unsure && dt > GapS))
            {
                unsure = !came && !moduleRestarted;
                Forget();
                return State.Restarted;
            }

            unsure = false;
            if (dt > GapS && jump > JumpDeg) (beforeDeg, beforeCould) = (gapDeg, could);
            if (!same)
            {
                Forget();
                return State.Ok;
            }

            if (dt > 0) sameS += Math.Min(dt, 1);
            if ((summaryAgeS > SilentS && sameS >= SameS) || CourseTurned(east, north, speedKmh))
            {
                Forget();
                frozenDeg = imuDeg;
                return State.Lost;
            }
            return State.Ok;
        }

        // the last courses all off the first ones, to the same side, while the IMU showed the very same heading
        private bool CourseTurned(double east, double north, double speedKmh)
        {
            if (!(speedKmh > MinKmh))
            {
                stepE = double.NaN;
                return false;
            }
            if (double.IsNaN(stepE))
            {
                stepE = east;
                stepN = north;
                return false;
            }
            double de = east - stepE, dn = north - stepN;
            if (de * de + dn * dn < StepM * StepM) return false;
            courses.Add(Math.Atan2(de, dn) * 180 / Math.PI);
            stepE = east;
            stepN = north;
            if (courses.Count < 2 * Courses) return false;

            int side = 0;
            for (int i = 0; i < Courses; i++)
            {
                for (int k = courses.Count - Courses; k < courses.Count; k++)
                {
                    // (forwards or backwards along the same line is no turn)
                    double turned = Wrap(2 * (courses[k] - courses[i])) / 2;
                    if (Math.Abs(turned) < CourseDeg) return false;
                    if (side != 0 && Math.Sign(turned) != side) return false;
                    side = Math.Sign(turned);
                }
            }
            return true;
        }

        private static double Wrap(double deg)
        {
            deg %= 360;
            return deg > 180 ? deg - 360 : deg < -180 ? deg + 360 : deg;
        }
    }
}
