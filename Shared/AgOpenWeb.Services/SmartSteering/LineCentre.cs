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
    /// Keeping to the middle of the line: a heading a degree off, a sensor zero or a pull to one side makes every steering
    /// method run a few centimetres beside the line, pass after pass on the same side (Dec 2026 field recordings: 4 cm on
    /// the average over 39 passes, the same both ways). That steady part is learnt slowly - far slower than the steering
    /// itself, so it cannot swing with it - kept from pass to pass and with the vehicle, and the guidance is moved by it.
    /// </summary>
    public sealed class LineCentre
    {
        public const double TauS = 30;          // how slowly it is learnt (s)
        public const double MaxM = 0.10;        // more than this is a fault to put right, not to hide
        public const double BandM = 0.15;       // learnt only so near the line ...
        public const double SettleS = 3;        // ... and there for so long: not while coming onto it
        public const double EaseMs = 0.05;      // how fast the guidance is moved (m/s): never a jerk

        private double lastT = double.NaN, nearS, lastApplyT = double.NaN;

        /// <summary>What was learnt: the tractor runs this far beside the line by itself (m, + right).</summary>
        public double LearntM { get; private set; }

        /// <summary>The part of it the guidance is moved by now (eased in and out).</summary>
        public double AppliedM { get; private set; }

        public bool AtLimit => Math.Abs(LearntM) >= MaxM - 0.001;

        /// <summary>From the vehicle's settings.</summary>
        public void Load(double learntM)
        {
            LearntM = double.IsNaN(learntM) ? 0 : Math.Max(-MaxM, Math.Min(MaxM, learntM));
            lastT = double.NaN;
            nearS = 0;
        }

        /// <summary>One fix: the distance off the line (m, + right) as it really is; learn: good data, on a straight line.</summary>
        public void Learn(double t, double offLineM, bool learn)
        {
            double dt = t - lastT;
            lastT = t;
            if (!learn || !(dt > 0 && dt < 0.5) || !(Math.Abs(offLineM) < BandM)) { nearS = 0; return; }
            nearS += dt;
            if (nearS < SettleS) return;
            LearntM = Math.Max(-MaxM, Math.Min(MaxM, LearntM + offLineM * dt / TauS));
        }

        /// <summary>One fix, before the guidance: how far to move the position it sees (m, + right).</summary>
        public double Apply(double t, bool on)
        {
            double dt = double.IsNaN(lastApplyT) ? 0 : Math.Max(0, Math.Min(0.5, t - lastApplyT));
            lastApplyT = t;
            double step = EaseMs * dt;
            AppliedM += Math.Max(-step, Math.Min(step, (on ? LearntM : 0) - AppliedM));
            return AppliedM;
        }
    }
}
