// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.SmartSteering;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;
using System;

namespace AgOpenWeb.Services.Tests.SmartSteering
{
    public class GearNotMovingTests
    {
        private static SteerDynamics Gear(Func<double, double> wheels, double from = 0, SteerDynamics gear = null)
        {
            gear = gear ?? new SteerDynamics();
            for (int i = 0; i < SteerDynamics.Capacity; i++) gear.AddSample(from + i * 0.1, 3 * Math.Sin(i * 0.05), wheels(i * 0.1), true);
            gear.Analyze();
            return gear;
        }

        [Test]
        public void WheelsThatDoNotMove_TellNoDeadTime()
        {
            SteerDynamics gear = Gear(t => 0.4);
            Assert.That(gear.Moving, Is.GreaterThan(SteerDynamics.MinMoving));
            Assert.That(gear.DelayS, Is.NaN);
            Assert.That(gear.Ready, Is.False);
        }

        [Test]
        public void TheVehicleKeepsItsDeadTime_WhenTheMotorStops()
        {
            var memory = new GearMemory();
            memory.Load(0.3, 20, 20);
            SteerDynamics gear = Gear(t => 3 * Math.Sin((t - 0.3) * 0.5));
            memory.Take(gear);
            Assert.That(memory.DelayS, Is.EqualTo(0.3).Within(0.05));
            Gear(t => 0.4, 1000, gear);
            for (int i = 0; i < GearMemory.Keep; i++) memory.Take(gear);
            Assert.That(memory.DelayS, Is.EqualTo(0.3).Within(0.05));
        }
    }
}
