// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Linq;
using System.Text;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Serial;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>
/// Sections, speed and rate to a Bogballe CALIBRATOR, against one that is played (<see cref="EmulatedBogballe"/>), each with both ways its
/// word of being started may be meant. Milliseconds are the test's own.
/// </summary>
[TestFixture(false)]
[TestFixture(true)]
public class BogballeTerminalTests(bool startFollowsOrder)
{
#pragma warning disable NUnit1032 // (disposed through its queue)
    private EmulatedBogballe _q = null!;
#pragma warning restore NUnit1032
    private ImplementTerminal _t = null!;
    private long _now;
    private ImplementTerminal.Wish _wish;

    [SetUp]
    public void Up()
    {
        _now = 1_000_000;
        _q = new EmulatedBogballe { Time = () => _now, StartFollowsOrder = startFollowsOrder };
        _t = new ImplementTerminal { Time = () => _now };
        _wish = new(0, 8, 0, true);
        _t.Wanted(TerminalKinds.Find("bogballe-zurf"));
        _t.Opened();
    }

    [TearDown] public void Down() => _q.In.Dispose();

    private void Run(int ms)
    {
        for (int t = 0; t < ms; t += 10)
        {
            foreach (byte[] f in _t.Due(_wish)) _q.Write(f);
            _now += 10;
            while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length);
        }
    }

    private void Want(string sections) =>
        _wish = _wish with { Open = (ulong)sections.Select((c, i) => c == '1' ? 1L << i : 0).Sum(), Sections = sections.Length };

    private void Working(string sections = "11111111")
    {
        _q.Start(true);
        Want(sections);
        Run(3000);
        Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open), "at work");
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
    }

    private string[] Since(long at) => _q.Heard.Where(h => h.At >= at).Select(h => h.Text).ToArray();

    [Test]
    public void It_says_what_is_in_its_hopper()
    {
        _q.Hopper = 1840;
        _q.Start(true);
        Want("11111111");
        Run(4000);
        Assert.That(_t.Status.Hopper, Is.EqualTo(new HopperContents(1840, true, 1840)));
        _t.Fill(3000);
        Assert.That(_t.Status.Hopper!.Value.Kg, Is.EqualTo(1840), "what it weighs counts, not what was typed in");
        foreach (int kg in new[] { 1000, 400, 430, 190 }) { _q.Hopper = kg; Run(2000); }
        Assert.That(_t.Status.Hopper, Is.EqualTo(new HopperContents(190, true, 1840)), "a scale that wavers is no filling");
        Assert.That(_t.Status.Hopper!.Value.Low, Is.False);
        _q.Hopper = 180;
        Run(2000);
        Assert.That(_t.Status.Hopper!.Value.Low, Is.True);
        foreach (int kg in new[] { 300, 700, 1200 }) { _q.Hopper = kg; Run(2000); }
        Assert.That(_t.Status.Hopper, Is.EqualTo(new HopperContents(1200, true, 1200)), "filled");
        _q.Hopper = 0;
        Run(2000);
        Assert.That(_t.Status.Hopper, Is.EqualTo(new HopperContents(0, true, 1200)), "empty");
    }

    [Test]
    public void The_telegrams_are_those_of_the_maker()
    {
        Assert.That(Bogballe.Telegram("SB287"), Is.EqualTo("{SB287\u002C}"u8.ToArray()), "the example with its check character 2C");
        Assert.That(Bogballe.Telegram("AA")[3], Is.EqualTo((byte)'U'), "0 is not sent");
        Assert.That(Bogballe.Telegram("zA")[3], Is.EqualTo((byte)(0x7A ^ 0x41)));
        Assert.That(Bogballe.Telegram("zzx\u0003")[5], Is.EqualTo((byte)'U'), "nor is a bracket");
        Assert.That(new Bogballe.Answers().Take("x{WD2{WD250\u0000}"u8.ToArray(), 13), Is.Empty);
        byte[] two = [.. Bogballe.Telegram("WD250"), .. Bogballe.Telegram("W:SOrlSE:1:")];
        Assert.That(new Bogballe.Answers().Take(two, two.Length), Is.EqualTo(new[] { "WD250", "W:SOrlSE:1:" }));
    }

    [Test]
    public void It_is_only_asked_which_one_it_is_until_it_answers()
    {
        _q.Mute = true;
        Want("11111111");
        Run(5000);
        Assert.That(_q.Heard.Select(h => h.Text).Distinct(), Is.EqualTo(new[] { "R:CalSys:" }));
        _q.Mute = false;
        _q.Start(true);
        Run(3000);
        Assert.That((_t.Status.Answers, _t.Status.Sections, _t.Status.More.Width, _t.Status.Rate, _t.Status.Sort), Is.EqualTo((true, 8, (double?)24, (double?)250, ImplementSort.Spreader)));
        string[] orders = _q.Heard.Select(h => h.Text).Where(h => h.StartsWith("S:SOrl")).ToArray();
        Assert.That(orders[..2], Is.EqualTo(new[] { "S:SOrlSE:0:", "S:SOrlBs:0:0:0:0:0:0:0:0:" }), "all off first");
        Assert.That(_q.Sections, Is.EqualTo("11111111"));
        Assert.That(_t.Status.More.Actual, Is.EqualTo(248));
        Assert.That(_t.Status.Hopper, Is.Null, "a spreader without a scale");
    }

    [Test]
    public void It_opens_only_once_it_is_started_at_its_own_key()
    {
        Want("11111111");
        Run(5000);
        Assert.That((_t.Status.Answers, _t.Status.Open), Is.EqualTo((true, 0UL)));
        _q.Start(true);
        Run(2500);
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("11111111", 0xFFUL)));
    }

    [Test]
    public void It_hears_which_sections_and_how_wide_and_when_all_are_shut_that_first()
    {
        Working();
        foreach (var (w, metres) in new[] { ("01111111", 21.0), ("00111100", 12), ("00011111", 15), ("11111111", 24) })
        {
            Want(w);
            Run(300);
            Assert.That((_q.Sections, _q.Spreads), Is.EqualTo((w, metres)));
            Run(700);
            Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open));
        }
        long at = _now;
        Want("00000000");
        Run(1000);
        Assert.That(Since(at).First(h => h.StartsWith("S:SOrl")), Is.EqualTo("S:SOrlSE:0:"));
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("00000000", 0UL)));
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
    }

    [Test]
    public void It_gets_one_telegram_at_a_time_and_orders_only_when_something_changes()
    {
        Working();
        long at = _now;
        Run(3000);
        Assert.That(Since(at).Where(h => h.StartsWith("S:SOrl") || h.StartsWith("SD")), Is.Empty);
        Assert.That(Since(at).Count(h => h.StartsWith("S:SpdKmh")), Is.InRange(10, 13));
        long[] all = _q.Heard.Select(h => h.At).ToArray();
        Assert.That(all.Zip(all.Skip(1), (a, b) => b - a).Min(), Is.GreaterThan(0));
    }

    [Test]
    public void An_outer_section_is_not_opened_over_a_shut_one()
    {
        _q.Start(true);
        Want("11100111");
        Run(3000);
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("00000000", 0UL)), "a hole in the middle cannot be spread");
        Want("11011111");
        Run(1500);
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("00011111", 0xF8UL)));
    }

    [TestCase("1111", "11111111")]
    [TestCase("0111", "00111111")]
    [TestCase("01", "00001111")]
    [TestCase("1", "11111111")]
    public void Fewer_sections_here_are_several_of_its_own_each(string here, string there)
    {
        Working(here);
        Assert.That((_q.Sections, _t.Status.Sections), Is.EqualTo((there, here.Length)));
    }

    [Test]
    public void A_section_that_it_has_open_only_in_part_is_not_open()
    {
        var p = new BogballeProtocol();
        p.Begin();
        foreach (string said in new[] { "W:CalSys:4:", "WB240", "WP001110311" }) { byte[] b = Bogballe.Telegram(said); p.Take(b, b.Length); }
        p.Order(0xF, 4);
        byte[] parts = Bogballe.Telegram("W:SOrlBs:0:1:1:1:1:1:1:1:"), on = Bogballe.Telegram("W:SOrlSE:1:");
        p.Take(parts, parts.Length);
        Assert.That(p.Take(on, on.Length)[0].Sections, Is.EqualTo((4, 0b1110UL)));
    }

    [Test]
    public void Another_number_of_sections_is_told()
    {
        _q.Start(true);
        Want("111111");
        Run(3000);
        Assert.That(_t.Status.Sections, Is.EqualTo(8));
    }

    [TestCase(1)]
    [TestCase(2)]
    public void A_UNIQ_and_an_ICON_are_only_told_to_spread_or_not(int kind)
    {
        _q.Kind = kind;
        Working("1");
        Assert.That((_q.Sections, _t.Status.Sections, _t.Status.Open), Is.EqualTo(("11111111", 1, 1UL)));
        Assert.That(_q.Heard.Select(h => h.Text).Where(h => h.Contains("SOrlBs") || h.Contains("SOrlWt")), Is.Empty);
        Want("0");
        Run(300);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
        Want("11110000");
        Run(1500);
        Assert.That(_q.Sections, Is.EqualTo("00000000"), "not the whole width for half of it");
    }

    [Test]
    public void An_order_lost_is_made_up_for()
    {
        Working();
        foreach (int lose in new[] { 1, 2, 3 })
        {
            _q.LoseOrders = lose;
            Want("00111111");
            Run(2500);
            Assert.That((_q.Sections, _q.Spreads, _t.Status.Open), Is.EqualTo(("00111111", 18.0, 0xFCUL)));
            _q.LoseOrders = lose;
            Want("00000000");
            Run(2500);
            Assert.That(_q.Sections, Is.EqualTo("00000000"));
            Want("11111111");
            Run(2500);
        }
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
    }

    [Test]
    public void Stopped_at_its_own_key_it_stays_shut_until_it_is_started_again()
    {
        Working();
        _q.Start(false);
        Run(1200);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0xFFUL, 0UL)));
        Assert.That(_t.Status.Open, Is.Zero);
        long at = _now;
        Want("01111111");
        Run(1000);
        Want("11111111");
        Run(1000);
        Assert.That(Since(at), Has.None.EqualTo("S:SOrlSE:1:"), "nothing starts it meanwhile");
        _q.Start(true);
        Run(2500);
        if (startFollowsOrder)   // (it cannot tell: the sections are to be switched on here)
        {
            Assert.That(_t.Status.Open, Is.Zero);
            Want("00000000");
            Run(500);
            Want("11111111");
            Run(2500);
        }
        Assert.That((_q.Sections, _t.Status.Open), Is.EqualTo(("11111111", 0xFFUL)));
    }

    [Test]
    public void It_hears_the_speed_and_none_that_is_not_known()
    {
        _wish = _wish with { Speed = 12.54 / 3.6 };
        Working();
        Assert.That(_q.Speed, Is.EqualTo(12.5));
        Assert.That(_t.Status.More.Speed, Is.EqualTo(12.5 / 3.6).Within(0.001));
        _wish = _wish with { SpeedKnown = false };
        Run(1000);
        Assert.That(_q.Speed, Is.Zero);
    }

    [TestCase(false, 90)]
    [TestCase(false, 1250)]
    [TestCase(true, 310)]
    public void It_takes_a_rate_the_one_way_or_the_other(bool newOnly, int rate)
    {
        _q.NewRatesOnly = newOnly;
        Working();
        Assert.That(_t.SetRate(rate), Is.True);
        Run(5000);
        Assert.That((_q.Rate, _t.Status.Rate, _t.Status.RateOrdered), Is.EqualTo((rate, (double?)rate, (double?)null)));
        Assert.That(_t.TakeRefusedRate(), Is.Null);
        Assert.That(_q.Heard.Select(h => h.Text).First(h => h.StartsWith("SD")), Is.EqualTo(rate switch { 90 => "SD090", 1250 => "SD1250", _ => "SD310" }));
        _q.Rate = 200;   // set there
        Run(2000);
        Assert.That((_q.Rate, _t.Status.Rate), Is.EqualTo((200, (double?)200)), "stays");
    }

    [Test]
    public void A_rate_it_does_not_take_is_told_and_one_it_cannot_take_is_not_sent()
    {
        Working();
        _q.KeepsRate = true;
        long at = _now;
        Assert.That(_t.SetRate(2000), Is.False);
        Run(1000);
        Assert.That(Since(at).Where(h => h.StartsWith("SD") || h.StartsWith("S:App")), Is.Empty);
        Assert.That(_t.SetRate(300), Is.True);
        Run(8000);
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new RateRefused(300, 250)));
        Assert.That(_t.Status.Rate, Is.EqualTo(250));
    }

    [Test]
    public void Another_width_set_there_counts_at_once_for_the_sections_that_are_open()
    {
        Working("00111111");
        _q.Tenths = 280;
        Run(2500);
        Assert.That((_q.Spreads, _t.Status.More.Width), Is.EqualTo((21.0, (double?)28)));
        Want("00001111");
        Run(300);
        Assert.That(_q.Spreads, Is.EqualTo(14));
    }

    [Test]
    public void It_is_not_opened_before_it_has_said_how_wide_it_spreads()
    {
        var p = new BogballeProtocol();
        p.Begin();
        byte[] kind = Bogballe.Telegram("W:CalSys:3:"), width = Bogballe.Telegram("WB180");
        Assert.That(p.Take(kind, kind.Length), Has.Count.EqualTo(1));
        Assert.That(p.Order(0xFF, 8), Is.EqualTo(Bogballe.Telegram("S:SOrlSE:0:")));
        p.Take(width, width.Length);
        Assert.That(p.Order(0xFF, 8), Is.EqualTo(Bogballe.Telegram("S:SOrlBs:1:1:1:1:1:1:1:1:")));
        Assert.That(p.Rest(), Is.EqualTo(Bogballe.Telegram("S:SOrlWt:1:18.0:")));
        Assert.That(p.Rest(), Is.EqualTo(Bogballe.Telegram("S:SOrlSE:1:")));
        Assert.That(p.Rest(), Is.Null);
    }

    [Test]
    public void Noise_and_our_own_words_heard_back_are_no_answer()
    {
        var p = new BogballeProtocol();
        p.Begin();
        foreach (byte[] b in new[] { p.Alive(), p.Greeting(), Bogballe.Telegram("W:CalSys:9:"), Bogballe.Telegram("WD250"), Encoding.ASCII.GetBytes("{W:CalSys:3:x}"), new byte[500] })
            Assert.That(p.Take(b, b.Length), Is.Empty);
        byte[] whole = Bogballe.Telegram("W:CalSys:3:");
        Assert.That(whole.SelectMany(b => p.Take([b], 1)).Count(), Is.EqualTo(1), "byte by byte");
        foreach (byte[] b in new[] { p.Alive(), p.Greeting(), p.Order(1, 8), p.Rest()!, p.AskSections(), p.AskMore(), p.Speed(3, true), p.RateOrders(250)[0][0], Bogballe.Telegram("WDx50") })
            Assert.That(p.Take(b, b.Length), Is.Empty);
        byte[] bs = Bogballe.Telegram("W:SOrlBs:1:1:1:1:1:1:1:1:"), on = Bogballe.Telegram("W:SOrlSE:1:");
        Assert.That(p.Take([.. bs, .. on], bs.Length + on.Length).All(a => a.Sections is null), Is.True, "no section is open before it has said that it is started");
    }

    [Test]
    public void The_last_word_is_all_off()
    {
        Working();
        foreach (byte[] f in _t.Farewell()) _q.Write(f);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
        Assert.That(_t.Due(_wish), Is.Empty);
    }
}
