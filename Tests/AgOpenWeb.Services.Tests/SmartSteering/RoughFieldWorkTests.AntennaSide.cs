// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.SmartSteering;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    /// <summary>
    /// The whole program on a machine whose antenna is set wrong to the side, swung by hand for three minutes before the work.
    /// </summary>
    [Test]
    public void An_antenna_set_wrong_to_the_side_is_found_by_swinging([Values(-0.2, 0.0, 0.2)] double wrongM, [Values(61001, 61004, 61006)] int seed)
    {
        Clock.Set(_clock = new TestClock());
        var side = new AntennaSide();
        var season = new Season { WithImu = true, SideWrongM = wrongM, SwingS = 185 };
        season.Each = s => side.Add(s.T, s.Easting, s.Northing, s.HeadingRad, s.ImuHeadingDeg * Math.PI / 180, s.SpeedKmh / 3.6, s.GoodData && !s.Reverse);
        Work(seed, 200, null, SteerMethod.Auto, Job.Lines, season);
        TestContext.Out.WriteLine($"{seed} set {wrongM * 100:F0} cm wrong: found {side.OffM * 100:F1} cm, within {side.WithinM * 100:F1}");
        Assert.That(side.WithinM, Is.LessThan(0.1));
        Assert.That(side.OffM, Is.EqualTo(-wrongM).Within(side.WithinM + 0.01));
    }
}
