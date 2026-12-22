// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>Which steering gave the angle on a fix.</summary>
    public enum SteerSource
    {
        PurePursuit,   // pure pursuit (plain or adaptive), Stanley, the U-turn, the contour, the field plan's route
        Model          // MPC, LQR or the hybrid
    }

    /// <summary>
    /// A bumpless handover between the steerings: when another one takes over (pure pursuit to MPC, LQR or the
    /// hybrid after a U-turn, and back), the angle goes on from the one given on the fix before and moves over to the
    /// new steering's own evenly within a second - following the new steering's changes meanwhile - instead of jumping.
    /// </summary>
    public sealed class SteerHandover
    {
        public double SpanS = 1.0;

        private SteerSource source;
        private bool any;
        private double offset, rate, lastOut, lastT;

        /// <summary>The difference still being handed over (degrees; 0 when none).</summary>
        public double OffsetDeg => offset;

        public void Reset()
        {
            any = false;
            offset = 0;
        }

        /// <summary>The angle to ask for (degrees) from the steering's angle on this fix.</summary>
        public double Apply(double t, double deg, SteerSource from)
        {
            if (double.IsNaN(deg))
            {
                Reset();
                return deg;
            }
            if (!any)
            {
                any = true;
                source = from;
                offset = 0;
            }
            else if (from != source)
            {
                // from the angle given, the difference to the new steering's to go within the span
                source = from;
                offset = lastOut - deg;
                rate = Math.Abs(offset) / Math.Max(0.1, SpanS);
            }
            else
            {
                double dt = Math.Max(0, Math.Min(0.5, t - lastT));
                double step = rate * dt;
                offset = Math.Abs(offset) <= step ? 0 : offset - Math.Sign(offset) * step;
            }
            lastT = t;
            lastOut = deg + offset;
            return lastOut;
        }
    }
}
