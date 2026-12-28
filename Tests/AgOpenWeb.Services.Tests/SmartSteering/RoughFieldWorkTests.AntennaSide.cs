// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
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

    /// <summary>How near the swinging comes on many machines: SIDE=1-40, SIDE_S the seconds swung, SEASON_DIR for the table.</summary>
    [Test, Explicit]
    public void How_near_swinging_comes()
    {
        string Env(string name, string or) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : or;
        var range = Env("SIDE", "1-4").Split('-').Select(int.Parse).ToArray();
        double swing = double.Parse(Env("SIDE_S", "185"));
        var text = new System.Text.StringBuilder();
        for (int seed = range[0]; seed <= range[1]; seed++)
            foreach (var ground in new[] { Ground.Good, Ground.Rough })
            {
                Clock.Set(_clock = new TestClock());
                var side = new AntennaSide();
                double wrongM = (new Random(seed * 7 + 3).NextDouble() - 0.5) * 0.2;
                var season = new Season { Ground = ground, WithImu = true, SideWrongM = wrongM, SwingS = swing };
                double next = 40;
                season.Each = s =>
                {
                    side.Add(s.T, s.Easting, s.Northing, s.HeadingRad, s.ImuHeadingDeg * Math.PI / 180, s.SpeedKmh / 3.6, s.GoodData && !s.Reverse);
                    if (s.T < next || next > swing + 10) return;
                    next += 30;
                    double right = season.LeansAntennaM - wrongM;
                    text.Append(FormattableString.Invariant($"{seed};{ground};{s.T:F0};{right * 100:F1};{side.OffM * 100:F1};{side.WithinM * 100:F1};{s.SpeedKmh:F1}\n"));
                };
                Work(seed, swing + 15, null, SteerMethod.Auto, Job.Lines, season);
            }
        System.IO.File.WriteAllText(System.IO.Path.Combine(Env("SEASON_DIR", TestContext.CurrentContext.WorkDirectory), $"side-{range[0]}.txt"), text.ToString());
    }
}
