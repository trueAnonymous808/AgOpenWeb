// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>A value the tuner only tries out never gets into the profile.</summary>
[TestFixture]
public class SteerTrialTests
{
    [Test]
    public void The_kept_value_is_saved_while_another_is_tried()
    {
        var s = new SmartSteeringConfig { Calm = 6, HorizonS = 3 };
        s.Trial = new SteerTrial(true, 6, 5);
        Assert.That((s.CalmToSave, s.HorizonToSave), Is.EqualTo((5, 3.0)));
        s.Calm = 8;   // by hand over it
        Assert.That(s.CalmToSave, Is.EqualTo(8));
        s.HorizonS = 3.5;
        s.Trial = new SteerTrial(false, 3.5, 3);
        Assert.That((s.CalmToSave, s.HorizonToSave), Is.EqualTo((8, 3.0)));
        s.Trial = null;
        Assert.That(s.HorizonToSave, Is.EqualTo(3.5));
    }
}
