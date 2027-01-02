// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using System.Text;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Serial;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>The talk with an AG-Tronik sprayer controller.</summary>
[TestFixture]
public class AgTronikTerminalTests
{
#pragma warning disable NUnit1032 // (disposed through its queue)
    private EmulatedAgTronik _q = null!;
#pragma warning restore NUnit1032
    private ImplementTerminal _t = null!;
    private long _now;
    private ImplementTerminal.Wish _wish;

    [SetUp]
    public void Up()
    {
        _now = 1_000_000;
        _q = new EmulatedAgTronik { Time = () => _now };
        _t = new ImplementTerminal { Time = () => _now };
        _wish = new(0, 7, 0, true);
        _t.Wanted(TerminalKinds.Find("agromehanika-ag-tronik"));
        _t.Opened();
    }

    [TearDown] public void Down() => _q.In.Dispose();

    private void Run(int ms)
    {
        for (int t = 0; t < ms; t += 10)
        {
            foreach (byte[] f in _t.Due(_wish)) _q.Write(f);
            while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length);
            _now += 10;
        }
    }

    private void Want(string sections) =>
        _wish = _wish with { Open = (ulong)sections.Select((c, i) => c == '1' ? 1L << i : 0).Sum(), Sections = sections.Length };

    private void Working(string sections = "1111111")
    {
        Want(sections);
        Run(2000);
        Assert.That(_q.Sections, Is.EqualTo(sections), "at work");
        Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open));
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
    }

    [Test]
    public void The_sentences_are_those_heard_on_a_cable()
    {
        Assert.That(Encoding.ASCII.GetString(AgTronik.Sentence("WDT")), Is.EqualTo("$PAVPAGT,WDT*2E\r\n"));
        Assert.That(Encoding.ASCII.GetString(AgTronik.Sentence("SWT", "A", "1", "0", "0", "0", "0", "0", "1", "1")), Is.EqualTo("$PAVPAGT,SWT,A,1,0,0,0,0,0,1,1*55\r\n"));
        Assert.That(Encoding.ASCII.GetString(AgTronik.Sentence("SPD", "0")), Is.EqualTo("$PAVPAGT,SPD,0*32\r\n"));
        Assert.That(new AgTronik.Answers().Take("$PAVPAGT,SWT*39$PAVPAGT,ACK,SPD*4B"u8.ToArray(), 34), Is.EqualTo(new[] { new[] { "SWT" }, new[] { "ACK", "SPD" } }), "without an end of line");
    }

    [Test]
    public void It_is_only_asked_for_its_widths_until_it_answers()
    {
        _q.Mute = true;
        Want("1111111");
        Run(5000);
        Assert.That(_q.Heard.Select(h => h.Text).Distinct(), Is.EqualTo(new[] { "WDT" }));
        _q.Mute = false;
        Run(3000);
        Assert.That((_t.Status.Answers, _t.Status.Sections, _t.Status.More.Width, _t.Status.Sort), Is.EqualTo((true, 7, (double?)18, ImplementSort.Sprayer)));
        string[] after = _q.Heard.Select(h => h.Text).SkipWhile(h => h == "WDT").ToArray();
        Assert.That(after[0], Is.EqualTo("VER"));
        Assert.That(after.First(h => h.StartsWith("SCT")), Is.EqualTo("SCT,0,0,0,0,0,0,0"), "all off first");
        Assert.That(after, Has.None.EqualTo("WDT"));
        Assert.That(_q.Sections, Is.EqualTo("1111111"));
    }

    [Test]
    public void It_gets_one_sentence_at_a_time_with_a_gap_between_them()
    {
        Working();
        for (int i = 0; i < 20; i++) { Want(i % 2 == 0 ? "0111110" : "1111111"); Run(30); }
        Run(3000);
        long[] at = _q.Heard.Select(h => h.At).ToArray();
        Assert.That(at.Zip(at.Skip(1), (a, b) => b - a).Min(), Is.GreaterThanOrEqualTo(50));
        var last = _q.Heard.Where(h => h.At >= _now - 3000).Select(h => h.Text).ToArray();
        Assert.That(last.Count(h => h.StartsWith("SCT")), Is.InRange(3, 5), "once a second");
        Assert.That(last.Count(h => h.StartsWith("SPD")), Is.InRange(5, 7), "twice a second");
    }

    [Test]
    public void It_hears_the_speed_and_none_that_is_not_known()
    {
        _wish = _wish with { Speed = 12.5 / 3.6 };
        Working();
        Assert.That(_q.Speed, Is.EqualTo(125));
        _wish = _wish with { SpeedKnown = false };
        Run(1000);
        Assert.That(_q.Speed, Is.Zero);
    }

    [Test]
    public void A_section_opens_and_shuts_at_once_and_an_order_lost_is_made_up_for()
    {
        _q.NoLineEnds = true;
        Working();
        _q.LoseOrders = 1;
        foreach (string w in new[] { "0111110", "0011100", "1111111", "1000001", "0000000" })
        {
            Want(w);
            Run(w == "0111110" ? 900 : 200);
            Assert.That(_q.Sections, Is.EqualTo(w));
            Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open));
        }
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
    }

    [Test]
    public void An_order_it_has_not_confirmed_is_not_open()
    {
        Working("0000000");
        _q.LoseOrders = int.MaxValue;
        Want("1111111");
        Run(3000);
        _q.Switch(1, true);   // it tells its switches, all on
        Run(100);
        Assert.That(_t.Status.Open, Is.Zero);
    }

    [Test]
    public void A_section_or_the_main_switch_off_at_its_box_is_off_here()
    {
        Working();
        _q.Switch(3, false);
        Run(300);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0b100UL, 0UL)));
        Assert.That(_t.Status.Open, Is.EqualTo(0b1111011UL));
        _q.Switch(3, true);
        Run(1500);
        Assert.That(_t.Status.Open, Is.EqualTo(0x7FUL), "switched on there again");
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0b100UL)));
        _q.Main(false);
        Run(300);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0x7FUL, 0UL)));
        Assert.That(_t.Status.Open, Is.Zero);
        _q.Main(true);
        Run(1500);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0x7FUL)));
        Assert.That(_t.Status.Open, Is.EqualTo(0x7FUL));
    }

    [Test]
    public void With_its_main_switch_off_from_the_start_nothing_is_open()
    {
        _q.Main(false);
        Want("1111111");
        Run(3000);
        Assert.That((_q.Sections, _t.Status.Answers, _t.Status.Open), Is.EqualTo(("0000000", true, 0UL)));
        _q.Main(true);
        Run(1500);
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("1111111", 0x7FUL)));
    }

    [Test]
    public void By_hand_its_own_switches_say_what_is_open()
    {
        Working("0000000");
        _q.Auto(false);
        Run(300);
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("1111111", 0x7FUL)), "open there though shut here: painted, and told");
        _q.Auto(true);
        Run(300);
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("0000000", 0UL)));
    }

    [Test]
    public void It_is_there_as_long_as_it_says_anything()
    {
        Working();
        _q.Mute = true;
        Run(3000);
        Assert.That(_t.Status.Quiet, Is.True);
        Run(3000);
        Assert.That(_t.Status.Answers, Is.False);
        _q.Mute = false;
        Run(3000);
        Assert.That(_t.Status is { Answers: true, Quiet: false, Open: 0x7F }, Is.True);
        Assert.That(_t.SetRate(200), Is.False, "it takes no rate");
    }

    [Test]
    public void Noise_and_our_own_words_heard_back_are_no_answer()
    {
        var p = new AgTronikProtocol();
        p.Begin();
        foreach (byte[] b in new[] { p.Alive()!, p.Greeting()!, "$PAVPAGT,WDT,0250*00\r\n"u8.ToArray(), "$GPGGA,1*00\r\n"u8.ToArray(), AgTronik.Sentence("WDT", "0000"), AgTronik.Sentence("SWT", "A", "1", "1"), new byte[500] })
            Assert.That(p.Take(b, b.Length), Is.Empty);
        byte[] whole = AgTronik.Sentence("WDT", "0250", "0250", "0300", "0250", "0250");
        Assert.That(whole.SelectMany(b => p.Take([b], 1)).Count(), Is.EqualTo(1), "byte by byte");
        foreach (byte[] b in new[] { p.Greeting()!, p.Order(1, 5), p.Speed(3, true)!, AgTronik.Sentence("SWT", "A", "1", "1") })
            Assert.That(p.Take(b, b.Length).All(a => a.Sections is null), Is.True);
    }

    [Test]
    public void The_last_word_is_all_off()
    {
        Working();
        foreach (byte[] f in _t.Farewell()) _q.Write(f);
        Assert.That(_q.Sections, Is.EqualTo("0000000"));
        while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length);
        Assert.That(_t.AllShut, Is.True);
        Assert.That(_t.Due(_wish), Is.Empty);
    }
}
