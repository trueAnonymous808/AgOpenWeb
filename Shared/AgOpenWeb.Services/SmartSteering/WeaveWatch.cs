// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// Sees at once when the angle asked for goes to and fro: a slow steering on rough ground, a play nobody knows, a
    /// position that shakes with the cab. While it does the steering is planned calmer; calmer all the time cost 2 of 100
    /// straight metres held within 3 cm. The tuner finds what is behind it later, over whole passes.
    /// </summary>
    public sealed class WeaveWatch
    {
        public const double FromDeg = 6, FullDeg = 10;      // a swing from side to side, on average, that begins to count; that counts fully
        public const double Most = 4;                       // how many times firmer on the angle then
        private const int Swings = 4;
        private const double TurnedDeg = 1.5, LongestS = 4, RiseS = 1.5, FallS = 40;

        private readonly double[] _swing = new double[Swings];
        private int _seen;
        private double _t = double.NaN, _peak, _peakT, _way, _lastPeak, _lastPeakT;

        /// <summary>1: as always, up to Most while it swings.</summary>
        public double Calm { get; private set; } = 1;

        /// <summary>One fix. angleDeg: asked for; holding: on the line and not in a turn, only there it should stand still.</summary>
        public void Step(double t, double angleDeg, bool holding)
        {
            double dt = t - _t;
            _t = t;
            if (!(dt >= 0 && dt < 2)) { dt = 0; Restart(t, angleDeg); }
            if (!holding || !double.IsFinite(angleDeg)) Restart(t, double.IsFinite(angleDeg) ? angleDeg : 0);
            else Follow(t, angleDeg);

            double mean = 0;
            if (_seen >= Swings && t - _lastPeakT < LongestS) foreach (double s in _swing) mean += s / Swings;
            double want = 1 + (Most - 1) * Math.Clamp((mean - FromDeg) / (FullDeg - FromDeg), 0, 1);
            Calm += (want - Calm) * Math.Min(1, dt / (want > Calm ? RiseS : FallS));
        }

        // the turning points: where it has come back by TurnedDeg from the furthest
        private void Follow(double t, double deg)
        {
            if (_way == 0)
            {
                if (Math.Abs(deg - _peak) < TurnedDeg) return;
                _way = Math.Sign(deg - _peak);
                (_lastPeak, _lastPeakT) = (_peak, _peakT);
                (_peak, _peakT) = (deg, t);
            }
            else if ((deg - _peak) * _way >= 0) (_peak, _peakT) = (deg, t);
            else if ((_peak - deg) * _way >= TurnedDeg)
            {
                if (_peakT - _lastPeakT > LongestS) _seen = 0;
                _swing[_seen++ % Swings] = Math.Abs(_peak - _lastPeak);
                if (_seen >= 2 * Swings) _seen -= Swings;
                (_lastPeak, _lastPeakT) = (_peak, _peakT);
                (_peak, _peakT) = (deg, t);
                _way = -_way;
            }
        }

        private void Restart(double t, double deg)
        {
            _seen = 0;
            _way = 0;
            (_peak, _peakT) = (deg, t);
        }

        /// <summary>Another vehicle: nothing seen of it yet.</summary>
        public void Forget() { Calm = 1; _t = double.NaN; }
    }
}
