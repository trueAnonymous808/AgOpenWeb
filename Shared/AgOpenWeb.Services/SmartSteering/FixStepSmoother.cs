// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// Works off the position step that comes with an RTK fix-quality change smoothly
    /// instead of letting it reach the steering as a jump. The unexpected part of the step
    /// is kept as an offset O and the output is raw - O; while the receiver has an RTK fix
    /// O shrinks towards zero. Pure logic, no UI or field state.
    /// </summary>
    public sealed class FixStepSmoother
    {
        public const double MinDecayMs = 0.02, DecayPerS = 0.2, MaxOffsetM = 1.0;
        private const double MaxDt = 2.0;

        /// <summary>
        /// The quality the smoother compares: an RTK bridge that carries the position counts as a quality of its own,
        /// so the step when it ends is worked off like a fix-quality change.
        /// </summary>
        public static int QualityKey(int fixQuality, bool bridgeActive) => bridgeActive ? 100 + fixQuality : fixQuality;

        private bool _hasPrev;
        private double _prevT, _prevE, _prevN;
        private int _prevQuality;
        private double _offE, _offN;

        public double OffsetE => _offE;
        public double OffsetN => _offN;
        public double OffsetM => Math.Sqrt(_offE * _offE + _offN * _offN);
        public double LastQualityChangeT { get; private set; } = double.NaN;
        public bool TookJumpAtOnce { get; private set; }

        public void Reset()
        {
            _hasPrev = false;
            _offE = _offN = 0;
            LastQualityChangeT = double.NaN;
            TookJumpAtOnce = false;
        }

        /// <param name="t">time in seconds</param>
        /// <param name="headingRad">bearing in radians, 0 north, clockwise</param>
        /// <param name="slowTauS">without RTK: work the offset off with this time constant (s); 0 holds it</param>
        public void Step(double t, int fixQuality, bool rtkFix, double rawE, double rawN,
            double speedMs, double headingRad, out double outE, out double outN, double slowTauS = 0)
        {
            TookJumpAtOnce = false;

            if (_hasPrev)
            {
                double dt = t - _prevT;
                if (dt > 0 && dt <= MaxDt)
                {
                    if (fixQuality != _prevQuality)
                    {
                        LastQualityChangeT = t;
                        double expE = speedMs * dt * Math.Sin(headingRad);
                        double expN = speedMs * dt * Math.Cos(headingRad);
                        _offE += (rawE - _prevE) - expE;
                        _offN += (rawN - _prevN) - expN;
                        if (OffsetM > MaxOffsetM)
                        {
                            _offE = _offN = 0;
                            TookJumpAtOnce = true;
                        }
                    }

                    double o = OffsetM;
                    if (rtkFix && o > 0)
                    {
                        double shrink = Math.Max(MinDecayMs, DecayPerS * o) * dt;
                        double scale = shrink >= o ? 0 : (o - shrink) / o;
                        _offE *= scale;
                        _offN *= scale;
                    }
                    else if (!rtkFix && slowTauS > 0 && o > 0)
                    {
                        // without RTK (after an RTK bridge ran out): worked off slowly, at the bridge's own blend time,
                        // so the line does not move sideways within a pass
                        double scale = Math.Max(0, 1 - dt / slowTauS);
                        _offE *= scale;
                        _offN *= scale;
                    }
                }
                else if (fixQuality != _prevQuality)
                {
                    LastQualityChangeT = t;
                }
            }

            _hasPrev = true;
            _prevT = t;
            _prevE = rawE;
            _prevN = rawN;
            _prevQuality = fixQuality;

            outE = rawE - _offE;
            outN = rawN - _offN;
        }
    }
}
