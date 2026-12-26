// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    /// <summary>
    /// What turns the wheels, driven by the module's own sums (AutosteerPID.ino): the gain times the error and the minimum PWM on
    /// top, under a ceiling that comes down within 3 degrees; there is no dead band in them. Three kinds:
    /// a motor on the steering wheel with its own speed control (Keya): turns at once and evenly, but the wheel's play is before the sensor;
    /// a DC motor with a gear or a friction wheel (Cytron, IBT-2): does not start below some PWM and stops below a lower one, takes
    /// time to get up to speed, and its teeth have play;
    /// a hydraulic valve: strong, no play before the sensor, but it lets no oil through below some PWM, one way is quicker than the
    /// other (the cylinder's rod), and cold oil makes it slow for the first ten minutes.
    /// The figures are guesses around what the forum and the manuals tell, not measured ones; the owner has found the minimum by eye.
    /// </summary>
    internal sealed class SteerDrive
    {
        private readonly AutoSteerConfig _set;
        private readonly double _full, _starts, _keeps, _lagS, _lostDeg, _otherWay, _cold, _bend;
        private readonly Queue<double> _line = new();
        private double _speed, _shaft, _pwm;
        private int _tick;
        public readonly string Kind;

        public SteerDrive(string kind, int seed, double gain, ConfigurationStore cfg)
        {
            var own = new Random(seed * 15485863 + 3);
            double A(double a, double b) => a + own.NextDouble() * (b - a);
            Kind = kind;
            _set = cfg.AutoSteer;
            (_full, _starts, _lagS, _lostDeg, _otherWay, _cold, _bend) = kind switch
            {
                "keya" => (A(25, 45), 0.0, A(0.03, 0.08), A(0.1, 0.6), 1.0, 1.0, 1.0),
                "gear" => (A(15, 32), A(15, 45), A(0.08, 0.2), A(0.2, 1.0), 1.0, 1.0, 1.0),
                "valve" => (A(20, 45), A(15, 50), A(0.04, 0.12), 0.0, A(0.7, 1.3), A(0.6, 1), A(1, 1.5)),
                _ => throw new ArgumentException(kind),
            };
            _keeps = kind == "gear" ? _starts * A(0.5, 0.8) : _starts;
            int delay = (int)Math.Round(100 * (kind switch { "keya" => A(0.04, 0.12), "gear" => A(0.02, 0.08), _ => A(0.04, 0.15) }));
            for (int i = 0; i < delay; i++) _line.Enqueue(0);
            _set.ProportionalGain = (int)Math.Clamp(gain * 255 / _full, 5, 120);
            _set.MinPwm = (int)Math.Clamp(Math.Round(kind == "keya" ? A(2, 8) : _starts * A(0.8, 1.1)), 1, 60);
            _set.MaxPwm = 180;
        }

        public override string ToString() => FormattableString.Invariant(
            $"{Kind} {_full:F0} deg/s, starts at {_starts:F0} PWM, up to speed {_lagS:F2} s, lost {_lostDeg:F1} deg, other way {_otherWay:F2}, cold {_cold:F2}; set {_set.ProportionalGain}/{_set.MinPwm}");

        /// <summary>The reading's move (deg/s) this hundredth of a second, for the error the module sees.</summary>
        public double Move(double t, double error, double power, bool on)
        {
            if (_tick++ % 5 is 0 or 2)   // (40 a second)
            {
                double pwm = Math.Truncate(_set.ProportionalGain * error), low = Math.Truncate(_set.MinPwm * 1.2);
                pwm += Math.Sign(pwm) * _set.MinPwm;
                double most = Math.Abs(error) < 3 ? Math.Truncate(Math.Abs(error) * (_set.MaxPwm - low) / 3 + low) : _set.MaxPwm;
                _pwm = on ? Math.Clamp(pwm, -most, most) : 0;
            }
            _line.Enqueue(_pwm);
            double now = _line.Dequeue(), size = Math.Abs(now), least = Math.Abs(_speed) > 0.3 ? _keeps : _starts;
            double want = size <= least ? 0 : _full * Math.Pow((size - _keeps) / (255 - _keeps), _bend) * Math.Sign(now) * (now < 0 ? _otherWay : 1) * (_cold + (1 - _cold) * Math.Min(1, t / 600));
            _speed += (want * power - _speed) * Math.Min(1, 0.01 / _lagS);
            if (_lostDeg <= 0) return _speed;
            // the teeth or the wheel's play: the motor turns through it before anything moves
            _shaft += _speed * 0.01;
            double moved = Math.Abs(_shaft) > _lostDeg / 2 ? _shaft - Math.Sign(_shaft) * _lostDeg / 2 : 0;
            _shaft -= moved;
            return moved * 100;
        }
    }
}
