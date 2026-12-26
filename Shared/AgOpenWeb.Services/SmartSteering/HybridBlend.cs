// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// Hybrid steering: the calm LQR holds the line on straights and gentle curves, MPC takes over for what it does
    /// better - a tight curve coming (it plans into it), far off the line or turned away from it (coming onto the line).
    /// The share of MPC moves smoothly between 0 and 1: quickly up (before the curve), slowly down (after it settled),
    /// so the two never swap with a jump.
    /// </summary>
    public sealed class HybridBlend
    {
        public double CurveToMpc = 1 / 20.0;       // a curve tighter than 20 m radius ahead: MPC (wider ones LQR drives calmer, and closer at speed)
        public double CurveToLqr = 1 / 33.0;       // only gentler than 33 m: LQR may take it back
        public double OffToMpcM = 0.20, OffToLqrM = 0.06;
        public double HeadingToMpcDeg = 6, HeadingToLqrDeg = 2;
        public double UpPerS = 2.0, DownPerS = 0.4;

        private double share, lastT = double.NaN;
        private bool wantMpc, resumed;

        /// <summary>
        /// MPC swings from side to side by itself on some steerings (late and with play, fast): 35 cm for minutes, and off the
        /// line that far it was kept steering, where LQR alone ran within 5. So on a straight, a third swing not clearly
        /// smaller than the one before gives the line to LQR, until the tractor is far off it or a bend comes.
        /// </summary>
        public bool Swings { get; private set; }
        /// <summary>The motor is measured: only then LQR is the calmer one (guessing at it, it swung half a metre where MPC held on).</summary>
        public bool MotorKnown { get; set; }
        private const double SwingM = 0.15, FarOffM = 0.8, Dies = 0.6;
        private const int SwingsToTell = 5;
        private double peak, lastPeak;             // the farthest off on this side (signed), and on the other side before
        private int swings;

        private void Watch(double offLineM, bool gentle)
        {
            if (!MotorKnown || !gentle || Math.Abs(offLineM) > FarOffM) { NoSwing(); return; }
            if (offLineM * peak < 0)
            {
                double size = Math.Abs(peak);
                swings = size < SwingM ? 0 : size > Dies * lastPeak ? swings + 1 : 1;
                lastPeak = size;
                peak = 0;
                if (swings >= SwingsToTell) Swings = true;
            }
            if (Math.Abs(offLineM) > Math.Abs(peak)) peak = offLineM;
        }

        private void NoSwing()
        {
            Swings = false;
            peak = lastPeak = 0;
            swings = 0;
        }

        /// <summary>A pause longer than this (a U-turn, reversing, a stop): it comes back by the situation, not ramping.</summary>
        public const double PauseS = 0.5;

        /// <summary>MPC's share of the angle now (0: LQR alone, 1: MPC alone).</summary>
        public double MpcShare => share;

        public void Reset()
        {
            share = 0;
            wantMpc = false;
            resumed = false;
            lastT = double.NaN;
            NoSwing();
        }

        /// <summary>
        /// Not steering for a while (pure pursuit drives a U-turn, reversing, too slow): the share is kept, and when it
        /// steers again it starts with the one the situation wants (MPC when coming onto the line) - the handover after
        /// the blend takes the jump out of the angle.
        /// </summary>
        public void Suspend()
        {
            resumed = true;
            lastT = double.NaN;
        }

        /// <summary>The share for this fix, from the tightest curvature ahead, the distance and heading off the line.</summary>
        public double Update(double t, double curvatureAhead, double offLineM, double headingOffDeg)
        {
            double k = Math.Abs(curvatureAhead), off = Math.Abs(offLineM), hd = Math.Abs(headingOffDeg);
            Watch(offLineM, k < CurveToLqr);
            // with a band between: what it wants changes only past the far edge of the band
            if (k > CurveToMpc || off > OffToMpcM || hd > HeadingToMpcDeg) wantMpc = true;
            else if (k < CurveToLqr && off < OffToLqrM && hd < HeadingToLqrDeg) wantMpc = false;

            if (Swings) wantMpc = false;

            if (!double.IsNaN(lastT) && t - lastT > PauseS) resumed = true;
            if (resumed)
            {
                resumed = false;
                lastT = t;
                wantMpc = !Swings && (k > CurveToMpc || off > OffToMpcM || hd > HeadingToMpcDeg);
                share = wantMpc ? 1 : 0;
                return share;
            }
            double dt = double.IsNaN(lastT) ? 0 : Math.Max(0, Math.Min(0.5, t - lastT));
            lastT = t;
            double target = wantMpc ? 1 : 0;
            double step = (target > share ? UpPerS : DownPerS) * dt;
            share += Math.Max(-step, Math.Min(step, target - share));
            return share;
        }

        /// <summary>The angle from the two: blended by MPC's share.</summary>
        public static double Blend(double lqrDeg, double mpcDeg, double mpcShare)
        {
            if (double.IsNaN(mpcDeg)) return lqrDeg;
            if (double.IsNaN(lqrDeg)) return mpcDeg;
            return lqrDeg + (mpcDeg - lqrDeg) * mpcShare;
        }
    }
}
