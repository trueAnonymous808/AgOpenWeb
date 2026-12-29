// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Diagnostics;
using AgOpenWeb.Services.Threading;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests;

/// <summary>The guidance goes before the other programs of a busy computer.</summary>
[TestFixture]
[NonParallelizable]
public class GuidanceFirstTests
{
    [TestCase(ProcessPriorityClass.Normal, true, ProcessPriorityClass.AboveNormal)]
    [TestCase(ProcessPriorityClass.High, true, ProcessPriorityClass.High)]
    [TestCase(ProcessPriorityClass.BelowNormal, false, ProcessPriorityClass.BelowNormal)]
    public void One_step_above_normal_unless_another_priority_was_chosen(ProcessPriorityClass before, bool raised, ProcessPriorityClass after)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.That(GuidanceFirst.Raise(), Is.False);
            return;
        }
        using var me = Process.GetCurrentProcess();
        var was = me.PriorityClass;
        try
        {
            me.PriorityClass = before;
            Assert.That(GuidanceFirst.Raise(), Is.EqualTo(raised));
            me.Refresh();
            Assert.That(me.PriorityClass, Is.EqualTo(after));
        }
        finally
        {
            me.PriorityClass = was;
        }
    }
}
