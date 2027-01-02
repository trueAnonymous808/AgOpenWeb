// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Serial;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>The talk with a HARDI sprayer controller, in both meanings its word of the sections may have.</summary>
[TestFixture(false)]
[TestFixture(true)]
public class HardiTerminalTests(bool saysItsSwitches)
{
#pragma warning disable NUnit1032 // (disposed through its queue)
    private EmulatedHardi _q = null!;
#pragma warning restore NUnit1032
    private ImplementTerminal _t = null!;
    private long _now;
    private ImplementTerminal.Wish _wish;
    private int _most;

    [SetUp]
    public void Up()
    {
        _now = 1_000_000;
        _most = 0;
        _q = new EmulatedHardi { SaysItsSwitches = saysItsSwitches };
        _t = new ImplementTerminal { Time = () => _now };
        _wish = new(0, 8, 0, true);
        _t.Wanted(TerminalKinds.Find("hardi-hc5500"));
        _t.Opened();
    }

    [TearDown] public void Down() => _q.In.Dispose();

    private void Run(int ms)
    {
        for (int t = 0; t < ms; t += 50)
        {
            var due = _t.Due(_wish);
            _most = Math.Max(_most, due.Count);
            foreach (byte[] f in due) _q.Write(f);
            while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length);
            _now += 50;
        }
    }

    private void Want(string sections) =>
        _wish = _wish with { Open = (ulong)sections.Select((c, i) => c == '1' ? 1L << i : 0).Sum(), Sections = sections.Length };

    private void Working(string sections = "11111111")
    {
        Want(sections);
        Run(2000);
        Assert.That(_q.Sections, Is.EqualTo(sections), "at work");
        Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open));
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
    }

    private static string Hex(byte[] b) => Convert.ToHexString(b);

    [Test]
    public void The_frames_are_those_seen_on_a_cable()
    {
        Assert.That(Hex(Hardi.Frame("R0D", "6A")), Is.EqualTo("0152304402364103353104"));
        Assert.That(Hex(Hardi.RateFrame(200)), Is.EqualTo("0153304302" + "36382C302E30323030" + "03314504"));
        Assert.That(Hex(Hardi.RateFrame(1200)), Does.EndWith("302E31323030" + "03314604"));
        Assert.That(Hex(Hardi.SectionsFrame(0x1FFF, 13)), Is.EqualTo("0153304302" + "3643" + string.Concat(Enumerable.Repeat("2C31", 13)) + "03343804"));
        Assert.That(Hex(Hardi.SectionsFrame(0, 8)), Is.EqualTo("0153304302" + "3643" + string.Concat(Enumerable.Repeat("2C30", 13)) + "03343904"));
        Assert.That(Hex(Hardi.SectionsFrame(ulong.MaxValue, 2)), Is.EqualTo("0153304302" + "3643" + "2C312C31" + string.Concat(Enumerable.Repeat("2C30", 11)) + "03343904"), "none it does not have here");
    }

    [Test]
    public void It_is_only_asked_what_boom_it_has_until_it_answers()
    {
        _q.Mute = true;
        Want("11111111");
        Run(5000);
        Assert.That(_q.Heard.Distinct(), Is.EqualTo(new[] { "R0D 6A" }));
        _q.Mute = false;
        Run(2000);
        Assert.That((_t.Status.Answers, _t.Status.Sections, _t.Status.More.Width, _t.Status.Sort), Is.EqualTo((true, 8, (double?)24, ImplementSort.Sprayer)));
        Assert.That(_q.Heard.First(h => h.StartsWith("S0C")), Is.EqualTo("S0C 6C,0,0,0,0,0,0,0,0,0,0,0,0,0"), "all off first");
        Assert.That(_q.Sections, Is.EqualTo("11111111"));
        Assert.That(_most, Is.EqualTo(1), "one thing at a time");
    }

    [Test]
    public void It_is_told_its_sections_again_and_again()
    {
        Working("11110000");
        int before = _q.Heard.Length;
        Run(2000);
        string[] since = _q.Heard[before..];
        Assert.That(since.Count(h => h == "S0C 6C,1,1,1,1,0,0,0,0,0,0,0,0,0"), Is.InRange(8, 11), "in two seconds");
        Assert.That(since.Count(h => h == "R0D 6B"), Is.GreaterThanOrEqualTo(3));
        Assert.That(since.Count(h => h == "R0D 69"), Is.GreaterThanOrEqualTo(2));
        Assert.That(since.Any(h => h.StartsWith("S0C 68")), Is.False, "no rate by itself");
    }

    [Test]
    public void A_section_opens_and_shuts_at_once_and_an_order_lost_is_made_up_for()
    {
        Working();
        _q.LoseOrders = 1;
        foreach (string w in new[] { "01111110", "00111100", "11111111", "10000001", "00000000" })
        {
            Want(w);
            Run(w == "01111110" ? 450 : 200);
            Assert.That(_q.Sections, Is.EqualTo(w));
        }
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
        Assert.That(_t.Status.Open, Is.Zero, "what is switched on there and shut here is not open");
    }

    [Test]
    public void A_section_shut_at_its_box_is_shut_here_and_not_painted()
    {
        Working();
        _q.Switch(3, false);
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0b100UL, 0UL)));
        Assert.That(_t.Status.Open, Is.EqualTo(0b11111011UL));
        _q.Switch(3, true);
        Run(1000);
        if (!saysItsSwitches) return;   // (it says nothing of it then, and waits for the button here)
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0b100UL)), "switched on there again");
        Assert.That(_t.Status.Open, Is.EqualTo(0xFFUL));
    }

    [Test]
    public void The_main_switch_at_its_box_shuts_all_of_them()
    {
        Working();
        _q.Main(false);
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0xFFUL, 0UL)));
        Assert.That(_t.Status.Open, Is.Zero);
        _q.Main(true);
        Run(1000);
        if (!saysItsSwitches) Want("00000000");   // it says nothing of it, and waits for the button here
        else Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0xFFUL)), "switched on there again");
        Run(200);
        Want("11111111");
        Run(1000);
        Assert.That(_t.Status.Open, Is.EqualTo(0xFFUL));
    }

    [Test]
    public void A_rate_set_here_counts_when_it_says_it()
    {
        Working();
        Assert.That(_t.Status.Rate, Is.EqualTo(150));
        Assert.That(_t.SetRate(185), Is.True);
        Run(1000);
        Assert.That(_q.Heard.Where(h => h.StartsWith("S0C 68")), Is.EqualTo(new[] { "S0C 68,0.0185" }));
        Assert.That((_t.Status.Rate, _t.Status.RateOrdered, _t.TakeRefusedRate()), Is.EqualTo(((double?)185, (double?)null, (RateRefused?)null)));
        _q.Rate = 220;
        Run(1500);
        Assert.That(_t.Status.Rate, Is.EqualTo(220), "set there");
        _q.KeepsRate = true;
        _t.SetRate(300);
        Run(6000);
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new RateRefused(300, 220)));
    }

    [Test]
    public void Noise_and_our_own_words_heard_back_are_no_answer()
    {
        var p = new HardiProtocol();
        p.Begin();
        byte[] good = [.. "\u0001A0D\u00026A,24.00,08,A\u0003"u8];
        foreach (byte[] b in new[] { p.Alive(), p.Order(1, 8), good, [.. good, (byte)'0', (byte)'0', 4], Hardi.Frame("A0D", "6A,24.00,00,A"), Hardi.Frame("A0D", "6A"), Hardi.Frame("A0D", "6B,1,1,1,1,1,1,1,1,1,1,1,1,1,A"), new byte[500] })
            Assert.That(p.Take(b, b.Length), Is.Empty);
        byte[] whole = Hardi.Frame("A0D", "6A,24.00,08,A");
        Assert.That(whole.SelectMany(b => p.Take([b], 1)).Count(), Is.EqualTo(1), "byte by byte");
    }

    [Test]
    public void The_last_word_is_all_off()
    {
        Working();
        foreach (byte[] f in _t.Farewell()) _q.Write(f);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
        while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length);
        Assert.That(_t.AllShut, Is.True);
        Assert.That(_t.Due(_wish), Is.Empty);
    }
}
