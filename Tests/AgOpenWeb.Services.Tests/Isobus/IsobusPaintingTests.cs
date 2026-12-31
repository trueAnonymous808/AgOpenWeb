// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;

namespace AgOpenWeb.Services.Tests.Isobus;

/// <summary><see cref="IsobusPainting"/>: the map paints what the implement has open, not what the program believes.</summary>
[TestFixture]
public class IsobusPaintingTests
{
    private const int N = 8;
    private const ulong All = 0xFF;
    private IsobusPainting _painting = new();
    private DateTime _now = new(2026, 12, 28, 10, 0, 0);
    private readonly List<string> _told = new();
    private int _alarms;

    // The last decision after so many seconds of the same.
    private IsobusPainting.Decision Run(double seconds, ulong reported, ulong commanded, bool automatic = true, int count = N, bool alive = true, bool inUse = true)
    {
        IsobusPainting.Decision d = default;
        for (int i = 0; i < (int)Math.Round(seconds * 10); i++)
        {
            d = _painting.Step(alive ? new IsobusStatus(true, automatic, count, count > 0 ? 1 : 0, reported) : default, N, commanded, inUse, _now);
            _now += TimeSpan.FromSeconds(0.1);
            if (d.Tell != null) { _told.Add(d.Tell); if (d.Alarm) _alarms++; }
        }
        return d;
    }

    [SetUp]
    public void SetUp() { _painting = new(); _told.Clear(); _alarms = 0; }

    [Test]
    public void In_automatic_the_programs_own_sections_paint_while_the_reports_only_come_late()
    {
        Run(2, 0, 0);
        for (int k = 0; k < 20; k++)
        {
            Assert.That(Run(0.4, 0, All).Sections, Is.Null, "commanded on, the report on its way");
            Assert.That(Run(3, All, All).Sections, Is.Null);
            Assert.That(Run(0.4, All, 0).Sections, Is.Null);
            Assert.That(Run(1, 0, 0).Sections, Is.Null);
        }
        Assert.That(_told, Is.Empty);
    }

    [Test]
    public void A_valve_that_stays_shut_is_not_painted_and_the_operator_is_told_once()
    {
        Run(5, 0, 0);
        var d = Run(0.9, 0xFB, All);
        Assert.That(d.Sections, Is.Null, "just commanded: its answer may be on the way");
        d = Run(0.3, 0xFB, All);
        Assert.That(d.Sections, Is.EqualTo(new ImplementSections(0b100, 0)), "the third alone goes by the report");
        Run(30, 0xFB, All);
        Assert.That(_told, Is.EqualTo(new[] { OperatorText.Say("The ISOBUS implement keeps section {n} shut: the map does not paint it", OperatorText.Words("n", "3")).Wire }));
        Assert.That(_alarms, Is.EqualTo(1));
        Assert.That(Run(0.1, All, All).Sections, Is.Null, "open again: at once");
    }

    // Lifted by its own work switch, a sprayer in automatic shut all its valves at once and said so. The commands were minutes
    // old, and the map painted for another second: 29.5 m² (trial with a real ISOBUS client, 2026-12-31).
    [Test]
    public void Shut_by_the_implement_itself_with_no_new_command_it_is_painted_no_longer_from_the_report_on()
    {
        Run(5, All, All);
        Assert.That(Run(0.1, 0, All).Sections, Is.EqualTo(new ImplementSections(All, 0)));
        Assert.That(Run(2, 0, All).Sections, Is.EqualTo(new ImplementSections(All, 0)));
        Assert.That(Run(0.1, All, All).Sections, Is.Null, "lowered again: at once");

        // The sections commanded anew have their time to answer, the others none.
        Run(5, 0x0F, 0x0F);
        Assert.That(Run(0.5, 0x0E, All).Sections, Is.EqualTo(new ImplementSections(0x01, 0)));
        Assert.That(Run(0.6, 0x0E, All).Sections, Is.EqualTo(new ImplementSections(0xF1, 0)));
    }

    [Test]
    public void In_manual_every_section_is_as_the_implement_reports_it_at_once()
    {
        Run(5, All, All);
        Assert.That(Run(0.1, All, All, automatic: false).Sections, Is.EqualTo(new ImplementSections(All, All)));
        Assert.That(Run(0.1, 0, All, automatic: false).Sections, Is.EqualTo(new ImplementSections(All, 0)));
        Assert.That(Run(0.1, 0x0F, 0, automatic: false).Sections, Is.EqualTo(new ImplementSections(All, 0x0F)), "opened at its own terminal");
        Run(30, 0, All, automatic: false);
        Assert.That(_told, Is.Empty, "the operator put it so");

        // Automatic again, and the implement has no command yet: as reported until it opens.
        Assert.That(Run(0.1, 0, All).Sections, Is.EqualTo(new ImplementSections(All, 0)));
        Assert.That(Run(0.1, All, All).Sections, Is.Null);
    }

    [TestCase(true, "The ISOBUS implement is gone")]
    [TestCase(false, "ISOBUS task controller not answering")]
    public void Gone_nothing_is_painted_until_it_is_back(bool alive, string says)
    {
        Run(5, All, All);
        Run(0.1, 0, All, count: 0, alive: alive);
        var d = Run(alive ? 0.4 : 5, 0, All, count: 0, alive: alive);
        Assert.That((d.Hold, d.Sections), Is.EqualTo((true, (ImplementSections?)null)));
        Assert.That(_told.Single(), Does.Contain(says));
        Assert.That(_alarms, Is.EqualTo(1));

        // A task controller starting again is heard some seconds before it has its implement.
        Assert.That(Run(6.5, 0, All, count: 0).Hold, Is.True);
        d = Run(0.1, 0, All);
        Assert.That((d.Hold, d.Sections), Is.EqualTo((false, new ImplementSections(All, 0))), "back, and shut until it is told to open");
        Assert.That(_told, Has.Count.EqualTo(2));
        Assert.That(_told[1], Does.Contain("The ISOBUS implement is back"));
        Assert.That(_alarms, Is.EqualTo(1));
    }

    [Test]
    public void The_implement_works_on_for_six_seconds_after_the_task_controllers_last_word_and_is_painted_so()
    {
        Run(5, 0x0F, All, automatic: false);
        // seen alive for up to a second after its last word: five more
        var d = Run(0.1, 0, All, alive: false);
        Assert.That(_told.Single(), Does.Contain("ISOBUS task controller not answering"), "told at once");
        Assert.That((d.Hold, d.Sections), Is.EqualTo((false, new ImplementSections(All, 0x0F))), "as it was reported last");
        d = Run(4.7, 0, 0, alive: false);
        Assert.That((d.Hold, d.Sections), Is.EqualTo((false, new ImplementSections(All, 0x0F))), "no command reaches it");
        d = Run(0.3, 0, All, alive: false);
        Assert.That((d.Hold, d.Sections), Is.EqualTo((true, (ImplementSections?)null)), "it has stopped by itself");
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void The_sections_off_while_it_works_on_it_is_painted_to_its_end_and_nothing_is_held()
    {
        Run(5, All, All);
        Run(1, 0, All, alive: false);
        Assert.That(Run(1, 0, 0, alive: false, inUse: false).Sections, Is.EqualTo(new ImplementSections(All, All)));
        Assert.That(Run(2, 0, All, alive: false).Hold, Is.False);
        Assert.That(Run(5, 0, All, alive: false), Is.EqualTo(default(IsobusPainting.Decision)), "without it, the program's own");
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void Back_within_the_six_seconds_it_is_told_and_painted_on()
    {
        Run(5, All, All);
        Run(2, 0, All, alive: false);
        var d = Run(0.1, All, All);
        Assert.That((d.Hold, d.Sections), Is.EqualTo((false, (ImplementSections?)null)));
        Assert.That(_told[^1], Does.Contain("The ISOBUS implement is back"));
    }

    [Test]
    public void Gone_the_operator_switches_all_sections_off_and_goes_on_without_it()
    {
        Run(5, All, All);
        Assert.That(Run(6, 0, All, alive: false).Hold, Is.True);
        Assert.That(Run(0.1, 0, 0, alive: false, inUse: false).Hold, Is.False);
        Assert.That(Run(60, 0, All, alive: false).Hold, Is.False, "another implement, without ISOBUS");
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void Unhitched_with_the_sections_off_nothing_is_said_or_held()
    {
        Run(5, 0, 0, inUse: false);
        Assert.That(Run(10, 0, 0, count: 0, inUse: false).Hold, Is.False);
        Assert.That(Run(10, 0, All).Sections, Is.Not.Null);
        Assert.That(_told.Where(t => !t.Contains("shut")), Is.Empty);
    }

    [Test]
    public void No_implement_was_ever_there_or_another_number_of_sections_the_program_paints_its_own()
    {
        Assert.That(Run(10, 0, All, alive: false), Is.EqualTo(default(IsobusPainting.Decision)));
        Assert.That(Run(10, 0, All, count: 0), Is.EqualTo(default(IsobusPainting.Decision)));
        Assert.That(Run(10, 0, All, count: 6), Is.EqualTo(default(IsobusPainting.Decision)));
        Assert.That(_told, Is.Empty);
    }
}
