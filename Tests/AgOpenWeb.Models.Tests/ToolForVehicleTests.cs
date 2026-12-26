// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Configuration;

namespace AgOpenWeb.Models.Tests;

/// <summary>A combine tapped by mistake puts the implement to the front; back on the tractor it goes back.</summary>
[TestFixture]
public class ToolForVehicleTests
{
    private static string TypeOf(ToolConfig t) =>
        t.IsToolFrontFixed ? "front" : t.IsToolTrailing ? "trailing" : t.IsToolTBT ? "tbt" : t.IsToolRearFixed ? "rear" : "";

    [Test]
    public void Back_on_the_tractor_the_implement_is_where_it_was([Values("rear", "trailing", "tbt", "front")] string type)
    {
        var tool = new ToolConfig();
        tool.SetToolType(type);

        Assert.That(tool.SetForVehicle(false, true, "Drill"), Is.False);
        Assert.That(TypeOf(tool), Is.EqualTo("front"));
        tool.SetForVehicle(true, true, "Drill");   // tapped twice

        Assert.That(tool.SetForVehicle(true, false, "Drill"), Is.EqualTo(type != "front"));
        Assert.That(TypeOf(tool), Is.EqualTo(type));
    }

    [Test]
    public void An_implement_loaded_meanwhile_is_left_alone()
    {
        var tool = new ToolConfig();
        tool.SetToolType("trailing");
        tool.SetForVehicle(false, true, "Drill");

        Assert.That(tool.SetForVehicle(true, false, "Front mower"), Is.False);
        Assert.That(TypeOf(tool), Is.EqualTo("front"));
    }
}
