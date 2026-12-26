// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    /// <summary>
    /// The implement in the ground holds the tractor to the side: it turns less for the same angle of the wheels, and more again at
    /// once when it is lifted. (Pearson, Auburn 2007, measured: 452 to 3385 N/deg at the hitch, by implement and depth, none out of
    /// the ground, on tractors of 2400 N/deg at the front axle. With the hitch point about 0.6 of a wheelbase behind the rear axle
    /// that is a turn smaller by 1 / (1 + 0.36 Ch / Cf): 6 to 34 %.)
    /// </summary>
    internal sealed class InTheGround
    {
        private const double LoweredS = 2.5;
        private readonly double _holds;
        private double _down;

        public InTheGround(int seed, bool trailed)
        {
            var rnd = new Random(seed * 5479 + 3);
            // (trailed on a drawbar it holds little by itself: the point of the hitch is free to turn)
            _holds = (trailed ? 0.2 : 1) * (0.06 + 0.29 * rnd.NextDouble());
        }

        public double Holds => _holds;

        /// <summary>By how much less it turns now.</summary>
        public double Turns(double dt, bool down)
        {
            _down += Math.Clamp((down ? 1 : 0) - _down, -dt / LoweredS, dt / LoweredS);
            return 1 / (1 + _holds * _down);
        }
    }
}
