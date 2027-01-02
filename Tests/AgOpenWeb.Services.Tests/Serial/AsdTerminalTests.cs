// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Configurator;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Serial;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>The talk with an implement's terminal that speaks ASD ("GPS Control"): its frames, the sections and the rate.</summary>
[TestFixture]
public class AsdTerminalTests
{
    private ImplementTerminal _t = null!;
#pragma warning disable NUnit1032   // (its port is never opened here; Down clears it up)
    private EmulatedAsd _q = null!;
#pragma warning restore NUnit1032
    private long _now;
    private ImplementTerminal.Wish _wish;
    private int _most;

    [SetUp]
    public void Up()
    {
        _now = 1_000_000;
        _most = 0;
        _q = new EmulatedAsd();
        _t = new ImplementTerminal { Time = () => _now };
        _wish = new(0, 8, 0, true);
        _t.Wanted(TerminalKinds.Find("rauch-quantron-e2-asd"));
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
        Assert.That(_q.Sections, Is.EqualTo(sections.PadRight(16, '0')), "at work");
        Assert.That(_t.Status.Answers, Is.True);
    }

    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    // ---- the frames ----

    [Test]
    public void The_frames_are_those_seen_on_a_cable()
    {
        var p = new AsdProtocol();
        p.Begin();
        Assert.That(Hex(p.Alive()), Is.EqualTo("02" + "0103" + "1002" + "0801" + "f1" + "04"), "the greeting; an 0x02 in it is marked");
        Assert.That(Hex(p.AskSections()), Is.EqualTo("02" + "551002" + "1002" + "0500" + "a2" + "04"));
        Assert.That(Hex(p.Order(0b101, 8)), Is.EqualTo("02" + "550106" + "0500" + "05000080" + "1a" + "04"));
        Assert.That(Hex(Asd.Frame(Asd.Rate, Asd.Ask, 5, 0, 0)), Is.EqualTo("02" + "001002" + "03" + "050000" + "f6" + "04"));
    }

    [TestCase(1)]
    [TestCase(3)]
    public void Answers_are_read_however_they_are_cut_up_and_damaged_ones_dropped(int piece)
    {
        byte[] good = EmulatedAsd.Framed(0x55, 1, [5, 0, 2, 4, 0x10, 0x80]), bad = (byte[])good.Clone();
        bad[5] ^= 1;
        byte[] wire = [0x99, .. bad, .. good, .. good[..6], .. good];
        var answers = new Asd.Answers();
        var found = wire.Chunk(piece).SelectMany(c => answers.Take(c, c.Length)).ToList();
        Assert.That(found.Select(f => f.Thing + ":" + f.Deed + ":" + Hex(f.Data)), Is.EqualTo(new[] { "85:1:050002041080", "85:1:050002041080" }));
    }

    [Test]
    public void Noise_never_makes_a_fault()
    {
        var random = new Random(6);
        var noise = new byte[400_000];
        random.NextBytes(noise);
        var p = new AsdProtocol();
        p.Begin();
        Assert.DoesNotThrow(() => p.Take(noise, noise.Length));
    }

    // ---- the talk ----

    [Test]
    public void Until_it_answers_it_is_only_greeted()
    {
        _q.Mute = true;
        Want("11111111");
        Run(4000);
        Assert.That(_q.Heard.Select(Hex).Distinct(), Is.EqualTo(new[] { "0103020801" }));
        Assert.That(_q.Heard, Has.Count.EqualTo(4), "once a second");
        Assert.That(_t.Status.Answers, Is.False);
    }

    [Test]
    public void The_first_order_is_all_sections_off()
    {
        Working("11110000");
        Assert.That(_q.Orders[0], Is.EqualTo("050000000080"));
        Assert.That(_q.Orders.Distinct(), Is.EqualTo(new[] { "050000000080", "05000F000080" }));
        Assert.That(_t.Status with { More = default }, Is.EqualTo(new TerminalStatus(true, true, false, 8, 0b1111, 0b1111, 200, Sort: ImplementSort.Spreader)));
    }

    [Test]
    public void One_thing_at_a_time_and_what_was_ordered_is_asked_back_at_once()
    {
        Working();
        Assert.That(_most, Is.EqualTo(1), "frames at once");
        int before = _q.Orders.Length;
        Want("11011111");
        Run(200);
        Assert.That(_q.Sections, Does.StartWith("11011111"));
        Assert.That(_t.Status.Open, Is.EqualTo(0b11111011), "known after 0.2 s");
        Run(5000);
        Assert.That(_q.Orders, Has.Length.EqualTo(before + 1), "and not again and again");
    }

    [Test]
    public void It_is_not_written_over_while_it_has_not_answered()
    {
        Working();
        _q.Mute = true;
        int before = _q.Heard.Count;
        Run(1000);
        Assert.That(_q.Heard.Count - before, Is.InRange(2, 5), "questions in a second without an answer");
    }

    [Test]
    public void An_order_that_got_lost_is_sent_again()
    {
        Working("11110000");
        _q.LoseOrders = 1;
        Want("00000000");
        Run(1500);
        Assert.That(_q.Sections, Is.EqualTo("0000000000000000"));
    }

    [Test]
    public void Started_at_the_terminal_only_later_it_opens_what_is_wanted_then()
    {
        _q.Stopped = true;
        Want("11110000");
        Run(20_000);
        Assert.That(_q.Sections, Does.Not.Contain("1"));
        int orders = _q.Orders.Length;
        Run(10_000);
        Assert.That(_q.Orders.Length - orders, Is.InRange(8, 11), "once a second");
        _q.Stopped = false;
        Run(1300);
        Assert.That(_q.Sections, Does.StartWith("11110000"));
        orders = _q.Orders.Length;
        Run(10_000);
        Assert.That(_q.Orders, Has.Length.EqualTo(orders), "it has it");
    }

    [Test]
    public void A_section_shut_at_the_terminal_is_not_ordered_open_again()
    {
        Working();
        _q.Hand(3, false);
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0b100UL, 0UL)));
        int before = _q.Orders.Length;
        Run(3000);
        Assert.That(_q.Sections, Does.StartWith("11011111"));
        Assert.That(_q.Orders.Skip(before).All(o => o == "0500FB000080"), Is.True);
        _q.Hand(3, true);
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0b100UL)));
    }

    [Test]
    public void It_is_lost_when_it_is_silent_and_hears_all_off_first_when_it_is_back()
    {
        Working();
        _q.Mute = true;
        Run(3000);
        Assert.That(_t.Status.Quiet, Is.True);
        Run(3000);
        Assert.That(_t.Status.Answers, Is.False);
        int before = _q.Orders.Length;
        _q.Mute = false;
        Run(2000);
        Assert.That(_q.Orders[before], Is.EqualTo("050000000080"));
        Assert.That(_q.Sections, Does.StartWith("11111111"));
    }

    [Test]
    public void One_that_says_nothing_of_its_sections_is_there_all_the_same()
    {
        _q.NoSections = true;
        Want("11111111");
        Run(3000);
        Assert.That(_t.Status with { More = default }, Is.EqualTo(new TerminalStatus(true, true, false, 0, 0, 0xFF, 200, Sort: ImplementSort.Spreader)));
    }

    // What a real QUANTRON-E2 with "GPS Control" ticked answered to the greeting, byte for byte (2027-01-01): 4 sections.
    private const string RealGreeting = "02450106050000000000AF0402460106050033C6FFFFB7040225010605005C760000FD040235010605002C01000092040240010705000000006041120402540103050010049F0402"
        + "4001070500013333734099040240010705001002CDCC4C408C0402400107050003CDCC4C408B04024001070500100433337340960402000310020801F204";

    [Test]
    public void The_real_one_says_how_many_sections_it_has_before_it_greets_back()
    {
        var p = new AsdProtocol();
        p.Begin();
        p.Alive();
        byte[] said = Convert.FromHexString(RealGreeting);
        Assert.That(p.Take(said, said.Length), Has.Count.EqualTo(1), "only the greeting shows that it is there");
        p.Order(0xFF, 8);
        p.AskSections();
        byte[] sections = EmulatedAsd.Framed(0x55, 1, [5, 0, 0b0110, 0, 0, 0]);
        Assert.That(p.Take(sections, sections.Length)[0].Sections, Is.EqualTo((4, 0b0110UL)), "its own number, not the one it was told");
        byte[] rate = EmulatedAsd.Framed(0, 1, [5, 0, 0, 0, 0, 0xB9, 0x44]);
        p.Alive();
        Assert.That(p.Take(rate, rate.Length)[0].Rate, Is.EqualTo(1480));
    }

    [TestCase(4, 4)]
    [TestCase(0, 8)]
    public void The_number_of_its_sections_is_its_own_where_it_says_it(int has, int known)
    {
        _q.Has = has;
        Want("11111111");
        Run(3000);
        Assert.That(_t.Status.Sections, Is.EqualTo(known));
        _q.Mute = true;
        Run(6000);
        _q.Mute = false;
        _q.Has = 6;
        Run(3000);
        Assert.That(_t.Status.Sections, Is.EqualTo(6), "another one after the cable was out");
    }

    [Test]
    public void More_than_16_sections_are_not_ordered_and_the_program_can_tell()
    {
        _q.Has = 16;
        Want("11111111111111111111");
        Run(3000);
        Assert.That(_q.Orders[^1], Is.EqualTo("0500FFFF0080"));
        Assert.That(_t.Status.Sections, Is.EqualTo(16));
    }

    [Test]
    public void The_last_word_is_all_sections_off_and_the_question_whether_they_are()
    {
        Working();
        foreach (byte[] f in _t.Farewell()) _q.Write(f);
        while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length);
        Assert.That(_q.Sections, Is.EqualTo("0000000000000000"));
        Assert.That(_t.AllShut, Is.True);
        Assert.That(_t.Due(_wish), Is.Empty);
    }

    // ---- the rate ----

    [Test]
    public void The_rate_set_at_the_terminal_is_shown_and_never_written_unasked()
    {
        Working();
        Assert.That(_t.Status.Rate, Is.EqualTo(200));
        _q.Dial(340);
        Run(1500);
        Assert.That(_t.Status.Rate, Is.EqualTo(340));
        Assert.That(_q.Rates, Is.Empty);
    }

    [Test]
    public void A_rate_set_here_counts_when_the_terminal_says_it()
    {
        Working();
        Assert.That(_t.SetRate(250), Is.True);
        Assert.That(_t.Status.RateOrdered, Is.EqualTo(250));
        Assert.That(_t.Status.Rate, Is.EqualTo(200), "what it says until then");
        Run(1000);
        Assert.That(_q.Rate, Is.EqualTo(250));
        Assert.That((_t.Status.Rate, _t.Status.RateOrdered), Is.EqualTo(((double?)250, (double?)null)));
        Run(10_000);
        Assert.That(_q.Rates, Is.EqualTo(new[] { "0:250" }), "once");
        Assert.That(_t.TakeRefusedRate(), Is.Null);
    }

    [Test]
    public void A_rate_that_got_lost_is_sent_once_more()
    {
        Working();
        _q.LoseRates = 1;
        _t.SetRate(250);
        Run(5000);
        Assert.That(_q.Rates, Is.EqualTo(new[] { "0:250", "0:250" }));
        Assert.That(_t.Status.Rate, Is.EqualTo(250));
    }

    [Test]
    public void One_that_takes_the_rate_only_for_each_side_gets_it_so()
    {
        Working();
        _q.OnlySides = true;
        _t.SetRate(250);
        Run(8000);
        Assert.That(_q.Rates, Is.EqualTo(new[] { "0:250", "0:250", "1:250", "2:250" }));
        Assert.That(_t.Status.Rate, Is.EqualTo(250));
        Assert.That(_t.TakeRefusedRate(), Is.Null);
    }

    [Test]
    public void Another_rate_than_the_one_set_is_told_and_not_tried_for_ever()
    {
        Working();
        _q.Takes = r => Math.Min(r, 300);
        _t.SetRate(450);
        Run(12_000);
        Assert.That(_t.Status.RateOrdered, Is.Null);
        Assert.That(_t.Status.Rate, Is.EqualTo(300));
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new RateRefused(450, 300)));
        Assert.That(_t.TakeRefusedRate(), Is.Null, "once");
        int before = _q.Rates.Length;
        Run(20_000);
        Assert.That(_q.Rates, Has.Length.EqualTo(before));
    }

    [Test]
    public void A_rate_ten_times_too_high_at_the_terminal_is_never_taken_for_set()
    {
        Working();
        _q.Takes = r => r * 10;
        _t.SetRate(250);
        Run(12_000);
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new RateRefused(250, 2500)));
    }

    [Test]
    public void A_rate_on_its_way_when_the_cable_is_pulled_is_told_and_not_sent_later()
    {
        Working();
        _q.Mute = true;
        _t.SetRate(250);
        Run(400);
        int before = _q.Rates.Length;
        _t.Closed();
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new RateRefused(250, null)));
        _q.Mute = false;
        _t.Opened();
        Run(10_000);
        Assert.That(_q.Rates, Has.Length.EqualTo(before));
        Assert.That(_t.Status.Rate, Is.EqualTo(200));
    }

    [Test]
    public void Sections_go_before_a_rate()
    {
        Working();
        _q.Takes = _ => 77;
        _t.SetRate(250);
        Want("00000000");
        Run(150);
        Assert.That(_q.Sections, Is.EqualTo("0000000000000000"));
    }

    [TestCase(0)]
    [TestCase(-5)]
    [TestCase(5001)]
    [TestCase(double.NaN)]
    public void A_rate_that_cannot_be_meant_is_not_sent(double rate)
    {
        Working();
        Assert.That(_t.SetRate(rate), Is.False);
        Run(1000);
        Assert.That(_q.Rates, Is.Empty);
    }

    [Test]
    public void There_is_no_rate_to_set_at_one_that_is_not_there_or_says_none()
    {
        Assert.That(_t.SetRate(250), Is.False, "not there yet");
        _q.NoRate = true;
        Working();
        Assert.That(_t.Status.Rate, Is.Null);
        Assert.That(_t.SetRate(250), Is.False, "says none");
    }

    [Test]
    public void Our_own_words_heard_back_are_no_terminal_and_no_rate_taken()
    {
        _q.Echo = true;
        Run(3000);
        Assert.That(_t.Status.Answers, Is.False);

        _q.Echo = false;
        Working();
        _q.NoRate = true;   // it no longer says one, and everything comes back on the cable
        _t.SetRate(250);
        for (int i = 0; i < 200; i++)
        {
            foreach (byte[] f in _t.Due(_wish)) _t.Take(f, f.Length);
            _now += 50;
        }
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new RateRefused(250, null)));
    }

    // ---- on a port ----

    [Test]
    public void Chosen_on_a_port_it_has_its_own_speed_takes_the_rate_and_is_shut_when_it_is_switched_off()
    {
        var udp = Substitute.For<IUdpCommunicationService>();
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings());
        using var links = new SerialLinks(udp, settings, null, new HostSerialPorts(() => ["COM3"], _ => false, (_, b) => _q.Open(b)))
        { Retry = TimeSpan.FromMilliseconds(50), Implement = () => (8, 2.5, true) };
        links.Start();
        Assert.That(links.Set("terminal", "COM3", 0, true, "rauch-quantron-e2-asd"), Is.True);
        var pgn = new byte[16];
        (pgn[0], pgn[1], pgn[2], pgn[3], pgn[4], pgn[5]) = (0x80, 0x81, 0x7F, 229, 10, 0b110);
        bool Soon(Func<bool> it)
        {
            for (int i = 0; i < 400; i++)
            {
                udp.SentToModules += Raise.Event<Action<byte[]>>(pgn);
                if (it()) return true;
                Thread.Sleep(10);
            }
            return false;
        }
        Assert.That(Soon(() => _q.Sections.StartsWith("01100000", StringComparison.Ordinal)), Is.True, _q.Sections);
        Assert.That(_q.Baud, Is.EqualTo(19200));
        Assert.That(Soon(() => links.SetRate(260)), Is.True);
        Assert.That(Soon(() => links.ImplementTerminal.Status is { Rate: 260, RateOrdered: null }), Is.True);
        Assert.That(links.Set("terminal", "COM3", 0, false, "rauch-quantron-e2-asd"), Is.True);
        Assert.That(_q.Sections, Is.EqualTo("0000000000000000"));
        Assert.That(_q.OpenNow, Is.Zero);
    }

    // ---- what else it says ----

    [Test]
    public void It_says_what_comes_out_how_wide_how_fast_and_its_counters()
    {
        Working();
        Run(2000);
        Assert.That(_t.Status.More, Is.EqualTo(new TerminalReadings(Actual: 190, Width: 18, Speed: 11.5 / 3.6, Area: 8420, Way: 3200)).Using<TerminalReadings>(Near));
        _q.Actual = 0;
        _q.Width = 0;
        _q.Speed = 0;
        Run(2000);
        Assert.That(_t.Status.More, Is.EqualTo(new TerminalReadings(Actual: 0, Width: 0, Speed: 0, Area: 8420, Way: 3200)).Using<TerminalReadings>(Near), "a 0 is said too");
    }

    private static bool Near(TerminalReadings a, TerminalReadings b)
    {
        static double[] All(TerminalReadings r) => [r.Actual ?? -1, r.Width ?? -1, r.Speed ?? -1, r.Area ?? -1, r.Way ?? -1];
        return All(a).Zip(All(b)).All(p => Math.Abs(p.First - p.Second) < 0.001);
    }

    [Test]
    public void What_it_does_not_know_it_is_not_asked_for_ever()
    {
        _q.Unknown = [0x10, 0x30, 0x40];
        Working();
        Run(3000);
        int asked = _q.Heard.Count(h => h[1] == 2 && _q.Unknown.Contains(h[0]));
        Run(20_000);
        Assert.That(_q.Heard.Count(h => h[1] == 2 && _q.Unknown.Contains(h[0])), Is.EqualTo(asked), "given up");
        Assert.That(asked, Is.InRange(3, 9));
        Assert.That(_t.Status.More.Actual, Is.EqualTo(190));
        Assert.That(_t.Status.More.Width, Is.Null);
    }

    [Test]
    public void A_value_it_cannot_have_is_none()
    {
        Working();
        _q.Actual = float.NaN;
        _q.Width = -3;
        _q.Speed = 1e9f;
        Run(3000);
        Assert.That((_t.Status.More.Actual, _t.Status.More.Width, _t.Status.More.Speed), Is.EqualTo(((double?)null, (double?)null, (double?)null)));
    }

    [Test]
    public void Gone_it_says_nothing_any_more()
    {
        Working();
        Run(2000);
        _q.Mute = true;
        Run(6000);
        Assert.That(_t.Status.More, Is.EqualTo(new TerminalReadings()));
    }

    [Test]
    public void The_questions_never_hold_an_order_up()
    {
        Working();
        int worst = 0;
        for (int i = 0; i < 200; i++)
        {
            Run(350 + 50 * (i % 9));
            Want(i % 2 == 0 ? "00001111" : "11111111");
            int before = _q.Orders.Length, waited = 0;
            while (_q.Orders.Length == before) { Run(50); waited += 50; Assert.That(waited, Is.LessThan(500)); }
            worst = Math.Max(worst, waited);
        }
        Assert.That(worst, Is.LessThanOrEqualTo(100), "ms until the order is out");
        Assert.That(_most, Is.EqualTo(1), "one frame at a time");
    }

    // ---- how much it has spread ----

    [Test]
    public void The_amount_follows_the_ground_worked_and_the_rate_of_the_moment()
    {
        Working();
        Run(2000);
        _t.Worked(50_000);                                                  // (from yesterday: not of today's)
        for (int i = 1; i <= 100; i++) _t.Worked(50_000 + i * 100);         // 1 ha at 190 kg/ha
        Assert.That(_t.Status.Spread, Is.EqualTo(190).Within(0.1));
        _q.Actual = 300;
        Run(2000);
        for (int i = 1; i <= 50; i++) _t.Worked(60_000 + i * 100);          // half a hectare at 300
        Assert.That(_t.Status.Spread, Is.EqualTo(340).Within(0.1));
        _q.Actual = 0;
        Run(2000);
        for (int i = 1; i <= 50; i++) _t.Worked(65_000 + i * 100);          // just started, nothing measured yet: the rate that is set
        double all = 340 + 0.5 * _t.Status.Rate!.Value;
        Assert.That(_t.Status.Spread, Is.EqualTo(all).Within(0.1).And.GreaterThan(400));
        _q.Actual = 300;
        Run(2000);
        _t.Worked(20_000);                                                  // the ground was taken back
        Assert.That(_t.Status.Spread, Is.EqualTo(all).Within(0.1));
        _t.Worked(null);
        Assert.That(_t.Status.Spread, Is.Null, "no field is open");
        _t.Worked(0);
        _t.Worked(90_000);                                                  // the field's ground comes from the disk
        _t.Worked(90_100);
        Assert.That(_t.Status.Spread, Is.EqualTo(3).Within(0.01));
    }

    [Test]
    public void What_was_filled_goes_down_by_what_is_spread()
    {
        Working();
        Run(2000);
        Assert.That(_t.Status.Hopper, Is.Null, "nobody said what is in it");
        _t.Worked(0);
        _t.Fill(1000);
        for (int i = 1; i <= 100; i++) _t.Worked(i * 100);                  // 1 ha at 190 kg/ha
        Assert.That(_t.Status.Hopper!.Value.Kg, Is.EqualTo(810).Within(0.1));
        Assert.That((_t.Status.Hopper!.Value.Said, _t.Status.Hopper!.Value.Full, _t.Status.Hopper!.Value.Low), Is.EqualTo((false, 1000d, false)));
        _t.Worked(null);                                                    // on to the next field with what is left
        _t.Worked(0);
        for (int i = 1; i <= 400; i++) _t.Worked(i * 100);
        Assert.That(_t.Status.Hopper!.Value.Kg, Is.EqualTo(50).Within(0.1));
        Assert.That(_t.Status.Hopper!.Value.Low, Is.True);
        for (int i = 401; i <= 500; i++) _t.Worked(i * 100);
        Assert.That(_t.Status.Hopper!.Value.Kg, Is.Zero, "never less than nothing");
        _t.Fill(600, 2000);                                                 // the program started again
        Assert.That(_t.Status.Hopper, Is.EqualTo(new HopperContents(600, false, 2000)));
        _t.Fill(null);
        Assert.That(_t.Status.Hopper, Is.Null);
    }

    [Test]
    public void Without_a_word_of_what_comes_out_the_rate_that_is_set_counts()
    {
        _q.Unknown = [0x20];
        Working();
        Run(3000);
        for (int i = 0; i <= 100; i++) _t.Worked(i * 100);
        Assert.That(_t.Status.Spread, Is.EqualTo(200).Within(0.1));
    }

    [Test]
    public void One_that_says_no_rate_has_no_amount()
    {
        _q.NoRate = true;
        _q.Unknown = [0x20];
        Working();
        for (int i = 0; i <= 100; i++) _t.Worked(i * 100);
        Assert.That(_t.Status.Spread, Is.Null);
    }
}
