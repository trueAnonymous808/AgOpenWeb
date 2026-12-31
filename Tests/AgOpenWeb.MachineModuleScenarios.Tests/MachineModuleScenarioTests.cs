// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using NUnit.Framework;

namespace AgOpenWeb.MachineModuleScenarios.Tests;

/// <summary>
/// The machine module scenarios: the careful operator, then the careless one, into one
/// report. The test fails only when the harness breaks; the findings are the product.
/// </summary>
[TestFixture]
[Category("Scenario")]
[NonParallelizable]
public class MachineModuleScenarioTests
{
    [Test]
    [CancelAfter(1_200_000)]
    public async Task Careful_and_careless_operator()
    {
        var journal = new Journal();
        string? only = Environment.GetEnvironmentVariable("AGOPENWEB_SCENARIO_ONLY");
        if (string.IsNullOrWhiteSpace(only)) only = null;
        string? who = Environment.GetEnvironmentVariable("AGOPENWEB_SCENARIO_OPERATOR");

        if (who is null or "careful") await CarefulOperator.RunAsync(journal, only);
        if (who is null or "careless") await CarelessOperator.RunAsync(journal, only);

        string report = ReportPath.For("machine-module-scenarios-report.md");
        File.WriteAllText(report, journal.ToMarkdown());
        TestContext.Out.WriteLine("Report: " + report);
        foreach (var g in journal.Findings.Values.OrderBy(v => v.First.Severity))
            TestContext.Out.WriteLine($"{g.First.Severity} {g.First.Code} x{g.Count}: {g.First.Message}");

        var harness = journal.Findings.Values.Where(v => v.First.Code == "HARNESS").Select(v => v.First.Message + " (" + string.Join(", ", v.Places) + ")").ToList();
        Assert.That(harness, Is.Empty, "the harness itself failed");
        Assert.That(journal.Rows.Count, Is.GreaterThan(0), "nothing was run (AGOPENWEB_SCENARIO_ONLY matched nothing?)");
    }

    /// <summary>
    /// A fault in the program where the sections are worked out, in every control tick, while spraying. It ended the control
    /// loop: the module got nothing more, and sprayed on until its own 2 s without data were over, with nothing said.
    /// </summary>
    [Test]
    [CancelAfter(120_000)]
    public async Task A_fault_in_the_section_control_closes_the_valves_and_says_so()
    {
        using var module = new EmulatedSprayerModule();
        module.Start();
        module.PowerOn();
        using var steer = new SteerModuleStub { On = true };
        await Task.Delay(EmulatedSprayerModule.BootMs + 200);
        await using var s = await MachineSession.StartAsync(Kit.NewDataRoot("fault"), module);
        await s.SetToolAsync(8, 100, Kit.Relays78);
        Assert.That(await s.StartJobAsync("Fault"), Is.Null);
        Assert.That(await s.Rig.WaitUntilAsync(() => module.SectionsOpen == 0xFF), Is.True, "spraying");

        _faultIn = true;
        s.Sections.SectionStateChanged += (_, _) => { if (_faultIn) throw new InvalidOperationException("a fault put in on purpose"); };
        var since = System.Diagnostics.Stopwatch.StartNew();
        bool closed = await s.Rig.WaitUntilAsync(() => module.SectionsOpen == 0, 5000);
        double closedAfter = since.Elapsed.TotalSeconds;
        int sent = module.Count(239);
        await Task.Delay(1000);
        TestContext.Out.WriteLine($"valves closed: {closed}, after {closedAfter:0.0} s; PGN 239 in the second after: {module.Count(239) - sent}; told: {string.Join(" | ", s.Rig.FailuresSeen)}");
        Assert.Multiple(() =>
        {
            Assert.That(closed, Is.True);
            Assert.That(closedAfter, Is.LessThan(1.5), "the valves closed");
            Assert.That(module.Count(239) - sent, Is.GreaterThan(20), "the module is still sent to");
            Assert.That(s.Rig.FailuresSeen.Count(f => f.Contains("a fault in the program")), Is.EqualTo(1), "told once");
        });

        _faultIn = false;
        Assert.That(await s.Rig.WaitUntilAsync(() => module.SectionsOpen == 0xFF), Is.True, "spraying again once it works");
    }

    private volatile bool _faultIn;
}
