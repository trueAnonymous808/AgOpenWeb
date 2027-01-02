// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>An implement's terminal on a serial port: what the map paints, what the section buttons do, and what is told.</summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton.
public class ImplementTerminalTests
{
    private MainViewModelBuilder _b = null!;
    private MainViewModel _vm = null!;
    private readonly List<string> _told = new();
    private TestClock _clock = null!;
    private SectionControlState[] _sections = null!;
    private ISectionControlService Control => _b.SectionControlService;

    [SetUp]
    public void SetUp()
    {
        Clock.Set(_clock = new TestClock());
        ConfigurationStore.SetInstance(new ConfigurationStore());
        ConfigurationStore.Instance.NumSections = 8;
        _b = new MainViewModelBuilder();
        _sections = Enumerable.Range(0, 8).Select(_ => new SectionControlState { ButtonState = SectionButtonState.Auto }).ToArray();
        Control.SectionStates.Returns(_sections);
        Control.When(c => c.SetSectionState(Arg.Any<int>(), Arg.Any<SectionButtonState>())).Do(c => _sections[c.Arg<int>()].ButtonState = c.Arg<SectionButtonState>());
        Control.IsAnySectionOn.Returns(true);
        _vm = _b.Build();
        _vm.IsFieldOpen = true;
        _told.Clear();
        _vm.FailureReported += _told.Add;
    }

    [TearDown]
    public void TearDown() => Clock.Reset();

    private void Look(ulong open, ulong ordered, int sections = 8, int times = 1)
    {
        _b.Terminal.Status.Returns(new TerminalStatus(true, true, false, sections, open, ordered));
        Again(times);
    }

    private void Again(int times = 1)
    {
        for (int i = 0; i < times; i++) { _vm.UpdateTerminal(); _clock.Advance(TimeSpan.FromMilliseconds(100)); }
    }

    private void Gone(bool quiet = false, int times = 1)
    {
        _b.Terminal.Status.Returns(new TerminalStatus(true, quiet, quiet, 0, 0, 0));
        Again(times);
    }

    private void ByHand(ulong shut, ulong opened) => _b.Terminal.TakeByHand().Returns((shut, opened), (0UL, 0UL));
    private string Buttons => string.Concat(_sections.Select(s => s.ButtonState.ToString()[1]));   // f: Off, n: On, u: Auto

    [Test]
    public void Without_a_terminal_nothing_changes()
    {
        _vm.UpdateIsobusPainting(default);
        Again(100);
        Assert.That(Control.HoldPainting, Is.False);
        Assert.That(Control.PaintAsReported, Is.Null);
        Assert.That(_told, Is.Empty);
    }

    [Test]
    public void A_rate_the_terminal_does_not_take_is_told_with_the_one_it_has()
    {
        _b.Terminal.TakeRefusedRate().Returns(new RateRefused(450, 300), (RateRefused?)null);
        Look(0, 0, times: 3);
        Assert.That(_told.Select(OperatorText.English), Is.EqualTo(new[] { "The implement's terminal did not take the rate 450 kg/ha: it says 300 kg/ha. Set the rate at the terminal" }));
    }

    [Test]
    public void A_sprayers_rate_is_told_in_litres()
    {
        Look(0, 0, times: 3);
        _b.Terminal.Status.Returns(_b.Terminal.Status with { Sort = ImplementSort.Sprayer });
        _b.Terminal.TakeRefusedRate().Returns(new RateRefused(185, 220), (RateRefused?)null);
        Again(3);
        Assert.That(_told.Select(OperatorText.English), Does.Contain("The implement's terminal did not take the rate 185 l/ha: it says 220 l/ha. Set the rate at the terminal"));
    }

    [Test]
    public void A_rate_on_its_way_to_a_terminal_that_goes_is_told()
    {
        _b.Terminal.TakeRefusedRate().Returns(new RateRefused(450, null), (RateRefused?)null);
        Gone();
        Assert.That(_told.Select(OperatorText.English), Has.Some.EqualTo("The implement's terminal did not confirm the rate 450 kg/ha: check the rate at the terminal"));
    }

    [Test]
    public void The_map_paints_what_the_terminal_reports()
    {
        Look(0xFF, 0xFF);
        Assert.That(Control.PaintAsReported, Is.Null, "as ordered: by the program, with the delays in it");
        Look(0b11110111, 0xFF, times: 2);
        Assert.That(Control.PaintAsReported, Is.EqualTo(new ImplementSections(0b1000, 0)));
        _vm.UpdateIsobusPainting(default);
        Assert.That(Control.PaintAsReported, Is.Not.Null, "no task controller has a say in it");
        Look(0b10000001, 0b1, times: 12);
        Assert.That(Control.PaintAsReported, Is.EqualTo(new ImplementSections(0b10000000, 0b10000000)), "opened there by hand");
        _vm.IsFieldOpen = false;
        Again();
        Assert.That(Control.PaintAsReported, Is.Null);
    }

    [Test]
    public void Without_an_answer_nothing_is_painted_and_it_is_told_once_and_when_it_is_back()
    {
        Look(0xFF, 0xFF, times: 3);
        Gone(quiet: true);
        Assert.That(Control.HoldPainting, Is.True, "nobody knows what it does");
        Assert.That(_told, Is.Empty);
        Gone(times: 30);
        Assert.That(Control.HoldPainting, Is.True);
        Assert.That(_told, Has.Count.EqualTo(1));
        Assert.That(_told[0], Does.StartWith("The implement's terminal is not answering"));
        _b.AudioService.Received(1).Play(SoundEffect.SectionOff);
        Look(0xFF, 0xFF);
        Assert.That(Control.HoldPainting, Is.False);
        Assert.That(_told, Has.Count.EqualTo(2));
        Assert.That(_told[1], Does.StartWith("The implement's terminal answers again"));
    }

    [Test]
    public void One_that_never_answered_is_told_when_the_work_begins()
    {
        Control.IsAnySectionOn.Returns(false);
        Gone(times: 200);
        Assert.That(Control.HoldPainting, Is.True);
        Assert.That(_told, Is.Empty);
        Control.IsAnySectionOn.Returns(true);
        Again();
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void Just_switched_on_it_has_some_seconds_to_answer()
    {
        Gone(times: 40);
        Assert.That(_told, Is.Empty);
        Look(0, 0);
        Assert.That(_told, Is.Empty);
        Assert.That(Control.HoldPainting, Is.False);
    }

    [Test]
    public void Switched_off_by_the_operator_the_map_paints_without_it()
    {
        Look(0xFF, 0xFF);
        Gone(times: 10);
        _b.Terminal.Status.Returns(default(TerminalStatus));
        Again();
        Assert.That(Control.HoldPainting, Is.False);
        Assert.That(Control.PaintAsReported, Is.Null);
    }

    [Test]
    public void The_machine_module_back_does_not_end_the_terminals_hold()
    {
        _vm.UpdateMachineModuleLost(true);
        _vm.UpdateMachineModuleLost(false);
        Gone(times: 2);
        _vm.UpdateMachineModuleLost(true);
        Assert.That(Control.HoldPainting, Is.True);
        Look(0, 0);
        Assert.That(Control.HoldPainting, Is.False);
    }

    [Test]
    public void A_section_shut_there_goes_off_here_and_comes_back_as_it_was()
    {
        _sections[1].ButtonState = SectionButtonState.On;
        ByHand(0b110, 0);
        Look(0b11111001, 0b11111001);
        Assert.That(Buttons, Is.EqualTo("uffuuuuu"));
        Assert.That(_told.Single(), Does.StartWith("Shut at the implement's terminal").And.Contain("2, 3"));
        ByHand(0, 0b110);
        Look(0xFF, 0b11111001);
        Assert.That(Buttons, Is.EqualTo("unuuuuuu"));
        Assert.That(_told[^1], Does.StartWith("Switched on again at the implement's terminal").And.Contain("2, 3"));
    }

    [Test]
    public void A_section_that_was_off_here_anyway_stays_off()
    {
        _sections[0].ButtonState = SectionButtonState.Off;
        ByHand(0b1, 0);
        Look(0, 0);
        ByHand(0, 0b1);
        Look(1, 0);
        Assert.That(Buttons, Is.EqualTo("fuuuuuuu"));
        Assert.That(_told, Is.Empty);
    }

    [Test]
    public void After_the_master_was_switched_here_the_terminal_gives_nothing_back()
    {
        _vm.IsSectionMasterOn = true;
        ByHand(0xFF, 0);
        Look(0, 0);
        Assert.That(Buttons, Is.EqualTo("ffffffff"));
        _vm.IsSectionMasterOn = false;   // as with the GPS lost, or the field closed
        Again();
        ByHand(0, 0xFF);
        Look(0xFF, 0);
        Assert.That(Buttons, Is.EqualTo("ffffffff"), "nothing starts by itself");
    }

    [Test]
    public void Another_number_of_sections_is_told_once_and_the_ones_it_does_not_have_are_not_painted()
    {
        Look(0b111111, 0xFF, sections: 6, times: 60);
        Assert.That(_told, Has.Count.EqualTo(1));
        Assert.That(_told[0], Does.Contain("n=6").And.Contain("m=8"));
        Assert.That(Control.PaintAsReported, Is.EqualTo(new ImplementSections(0b11000000, 0)));
        ConfigurationStore.Instance.NumSections = 6;
        Look(0b111111, 0b111111, sections: 6, times: 20);
        Assert.That(_told, Has.Count.EqualTo(1));
        Assert.That(Control.PaintAsReported, Is.Null);
    }

    [Test]
    public void Nothing_is_painted_before_it_is_started_there()
    {
        var all = new ImplementSections(0xFF, 0);
        _b.Terminal.Status.Returns(new TerminalStatus(true, true, false, 8, 0, 0, Stopped: true));
        Again(20);
        // The tractor drives into the field: the sections are ordered open, and it says all the while that it is stopped.
        for (int i = 0; i < 12; i++)
        {
            _b.Terminal.Status.Returns(new TerminalStatus(true, true, false, 8, 0, 0xFF, Stopped: true));
            Again();
            Assert.That(Control.PaintAsReported, Is.EqualTo(all), $"{i * 100} ms after the order");
        }
        _b.Terminal.Status.Returns(new TerminalStatus(true, true, false, 8, 0xFF, 0xFF));
        Again();
        Assert.That(Control.PaintAsReported, Is.Null, "started: by the program again");
    }

    [Test]
    public void One_that_keeps_its_sections_shut_is_told_of()
    {
        Look(0, 0);
        Look(0, 0b11, times: 60);
        Assert.That(_told.Single(), Does.StartWith("The implement keeps section").And.Contain("1, 2"));
        Assert.That(Control.PaintAsReported, Is.EqualTo(new ImplementSections(0b11, 0)));
    }

    [Test]
    public void One_that_says_nothing_of_its_sections_is_told_of_and_the_map_paints_what_is_switched_here()
    {
        Look(0, 0xFF, sections: 0, times: 200);
        Assert.That(_told.Single(), Does.StartWith("The implement's terminal answers but does not say"));
        Assert.That(Control.HoldPainting, Is.False);
        Assert.That(Control.PaintAsReported, Is.Null);
    }
}
