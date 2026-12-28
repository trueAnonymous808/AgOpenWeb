// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using NUnit.Framework;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>What the Draw AB window sends for the lines where the U-turns start.</summary>
public class TurnLimitEditorTests
{
    [Test]
    public void The_lines_are_read_as_they_were_drawn()
    {
        Assert.That(TurnLimitEditor.Parse("[[1,2,3,4.5]]"), Is.EqualTo(new[] { new TurnLimit(new Vec2(1, 2), new Vec2(3, 4.5)) }));
        Assert.That(TurnLimitEditor.Parse("[[1,2,3,4,-6.5],[1,2,3,4,0],[1,2,3,4,-900]]")!.Select(l => l.Distance), Is.EqualTo(new double?[] { -6.5, 0, -30 }));
        Assert.That(TurnLimitEditor.Parse("[]"), Is.Empty, "all deleted");
    }

    [TestCase("")]
    [TestCase("null")]
    [TestCase("[[1,2,3]]")]
    [TestCase("[null]")]
    [TestCase("[[1,2,3,4,5,6]]")]
    [TestCase("[[1,2,3,4,1e999]]")]
    [TestCase("[[1,2,3,1e999]]")]
    [TestCase("{\"a\":1}")]
    public void Anything_else_is_refused(string json) => Assert.That(TurnLimitEditor.Parse(json), Is.Null);
}
