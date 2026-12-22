// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// The antenna sits ahead of the rear axle: in a turn it moves sideways too, so the course between two GPS fixes is
    /// not the tractor's heading. This is what comes off the course.
    /// </summary>
    public static class HeadingLead
    {
        /// <summary>Tighter than with the wheels at this angle no tractor turns: the direction changed on the stretch, or the IMU restarted.</summary>
        public const double MaxWheelDeg = 55;

        /// <summary>
        /// From the IMU's turn over the stretch the course was taken on (rad): the antenna swings out by its distance ahead
        /// of the axle times the turn per metre, and the course is the one of the middle of the stretch, half the turn ago.
        /// Backwards the turn per metre has the other sign. No steer angle sensor in it, so its zero and scale do not matter.
        /// NaN: cannot be told.
        /// </summary>
        public static double FromImuRad(double antennaPivotM, double wheelbaseM, double stretchM, double imuThenDeg, double imuNowDeg, bool reverse)
        {
            if (!(stretchM > 0.05) || !(wheelbaseM > 0)) return double.NaN;
            double turnDeg = (imuNowDeg - imuThenDeg) % 360;
            if (turnDeg > 180) turnDeg -= 360;
            else if (turnDeg < -180) turnDeg += 360;
            double turn = turnDeg * Math.PI / 180;
            if (!(Math.Abs(turn) <= Math.Tan(MaxWheelDeg * Math.PI / 180) / wheelbaseM * stretchM)) return double.NaN;   // NaN too
            return (reverse ? -turn : turn) * antennaPivotM / stretchM - turn / 2;
        }

        /// <summary>
        /// How far the wheels really turn the tractor (degrees). The raw reading is not that when the sensor zero is off or
        /// on a slope: straight on it still shows an angle, the heading came out wrong by it for good and the tractor drove
        /// beside the line. The learnt offset belongs to the reading with its linearity, less the side-hill part.
        /// Without an offset to use: the reading, as it always was.
        /// </summary>
        public static double TurningDeg(double readingDeg, double linearity, double sideHillDeg, double offsetDeg, bool useOffset)
        {
            if (!useOffset) return readingDeg;
            double turning = readingDeg * linearity - sideHillDeg + offsetDeg;
            return double.IsNaN(turning) ? readingDeg : turning;
        }

        /// <summary>From a wheel angle (rad): the share of it the vehicle's settings give.</summary>
        public static double CorrectionRad(double antennaPivotM, double wheelsDeg, double comp)
            => antennaPivotM * wheelsDeg * comp * Math.PI / 180;
    }
}
