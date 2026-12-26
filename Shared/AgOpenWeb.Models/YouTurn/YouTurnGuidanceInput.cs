// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using System.Collections.Generic;

namespace AgOpenWeb.Models.YouTurn
{
    /// <summary>
    /// Input data for U-turn guidance (following) calculation.
    /// </summary>
    public class YouTurnGuidanceInput
    {
        // Turn path to follow
        public List<Vec3> TurnPath { get; set; } = new List<Vec3>();

        // Vehicle position
        public Vec3 PivotPosition { get; set; }      // For Pure Pursuit
        public Vec3 SteerPosition { get; set; }      // For Stanley

        // Vehicle configuration
        public double Wheelbase { get; set; }
        public double MaxSteerAngle { get; set; }

        // Guidance algorithm selection
        public bool UseStanley { get; set; }         // true = Stanley, false = Pure Pursuit

        // Stanley-specific parameters
        public double StanleyHeadingErrorGain { get; set; }
        public double StanleyDistanceErrorGain { get; set; }

        // Pure Pursuit-specific parameters
        public double GoalPointDistance { get; set; }
        public double UTurnCompensation { get; set; }   // Multiplier for steer angle

        // Vehicle state
        public double FixHeading { get; set; }
        public double AvgSpeed { get; set; }
        public bool IsReverse { get; set; }

        /// <summary>
        /// Where on the path (its points) the tractor may be: as far as it has come, and a little on. A turn that crosses itself or
        /// goes round twice has a nearer point on a part not driven yet, or long left behind.
        /// </summary>
        public int NearestFrom { get; set; }
        public int NearestTo { get; set; } = int.MaxValue;

        // U-turn style
        public int UTurnStyle { get; set; }

        /// <summary>
        /// Further beside the path than this (m) the turn is given up.
        /// </summary>
        public double GiveUpOffM { get; set; } = 4;          // For determining completion logic
    }
}
