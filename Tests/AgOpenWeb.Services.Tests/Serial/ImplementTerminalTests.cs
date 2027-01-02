// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Serial;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>The talk with an implement's terminal (TUVR): its frames, and what is said when.</summary>
[TestFixture]
public class ImplementTerminalTests
{
    private ImplementTerminal _t = null!;
#pragma warning disable NUnit1032   // (its port is never opened here; Down clears it up)
    private EmulatedQuantron _q = null!;
#pragma warning restore NUnit1032
    private long _now;
    private ImplementTerminal.Wish _wish;

    [SetUp]
    public void Up()
    {
        _now = 1_000_000;
        _q = new EmulatedQuantron();
        _t = new ImplementTerminal { Time = () => _now };
        _wish = new(0, 8, 0, true);
        _t.Wanted(TerminalKinds.Find("rauch-quantron-e2"));
        _t.Opened();
    }

    [TearDown] public void Down() => _q.In.Dispose();

    // The cable carries both ways at once; the program looks every 50 ms.
    private void Run(int ms)
    {
        for (int t = 0; t < ms; t += 50)
        {
            foreach (byte[] f in _t.Due(_wish)) _q.Write(f);
            Hear();
            _now += 50;
        }
    }

    private void Hear() { while (_q.In.TryTake(out byte[]? d)) _t.Take(d, d.Length); }

    private void Want(string sections) =>
        _wish = _wish with { Open = (ulong)sections.Select((c, i) => c == '1' ? 1L << i : 0).Sum(), Sections = sections.Length };

    private void Working(string sections = "11111111") { Want(sections); Run(1500); Assert.That(_q.Sections, Is.EqualTo(sections), "at work"); }

    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    // ---- the frames ----

    [Test]
    public void A_frame_is_what_was_seen_on_a_cable()
    {
        Assert.That(Hex(Tuvr.SectionsFrame(0b1, 8)), Is.EqualTo("108eaa068008000139011003"));
        Assert.That(Hex(Tuvr.SectionsFrame(0, 8)), Is.EqualTo("108eaa068008000038011003"));
    }

    [Test]
    public void A_0x10_within_a_frame_goes_twice_also_in_the_checksum()
    {
        // 4.112 m/s = 0x1010 mm/s
        Assert.That(Hex(Tuvr.SpeedFrame(4.112, true)), Is.EqualTo("108eaa8110101010000001" + "4c01" + "1003"));
        Assert.That(Hex(Tuvr.Frame(0x10, 0x56)), Is.EqualTo("108eaa101056" + "101001" + "1003"), "the sum is 0x0110");
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(7)]
    public void Answers_are_read_however_they_are_cut_up(int piece)
    {
        byte[] data = [0x80, 16, 0, 0x10, 0x03];   // 16 sections: 0x10 in the number and in the states, and an 0x03 behind one
        byte[] wire = [0x55, 0x10, .. EmulatedQuantron.Framed(0x8F, 6, data), .. EmulatedQuantron.Framed(0x8F, 0, [0x10, 0x10])];
        var answers = new Tuvr.Answers();
        var found = wire.Chunk(piece).SelectMany(c => answers.Take(c, c.Length)).ToList();
        Assert.That(found.Select(f => f.Function + ":" + Hex(f.Data)), Is.EqualTo(new[] { "6:8010001003", "0:1010" }));
    }

    [Test]
    public void A_damaged_or_torn_answer_is_dropped_and_the_next_one_is_read()
    {
        byte[] good = EmulatedQuantron.Framed(0x8F, 6, [0x80, 8, 0, 0xFF]);
        byte[] bad = (byte[])good.Clone(); bad[7] ^= 1;
        var answers = new Tuvr.Answers();
        Assert.That(answers.Take(bad, bad.Length), Is.Empty, "the checksum");
        Assert.That(answers.Take(good, good.Length), Has.Count.EqualTo(1));
        for (int cut = 1; cut < good.Length - 1; cut++)
        {
            answers.Take(good, cut);
            byte[] twice = [.. good, .. good];   // (one may go with a frame that ended in a single 0x10)
            Assert.That(answers.Take(twice, twice.Length), Is.Not.Empty.And.All.Matches<(byte, byte[])>(f => Hex(f.Item2) == "800800ff"), "cut after " + cut);
        }
    }

    [Test]
    public void Noise_never_makes_an_answer_or_a_fault()
    {
        var random = new Random(5);
        var answers = new Tuvr.Answers();
        var noise = new byte[400_000];
        random.NextBytes(noise);
        for (int i = 0; i < noise.Length; i += 3) if (random.Next(3) == 0) noise[i] = 0x10;
        Assert.That(answers.Take(noise, noise.Length), Has.Count.LessThan(2));   // (16 bits of checksum)
    }

    [Test]
    public void Our_own_questions_heard_back_are_no_terminal()
    {
        for (int i = 0; i < 40; i++)
        {
            foreach (byte[] f in _t.Due(_wish)) _t.Take(f, f.Length);
            _now += 50;
        }
        Assert.That(_t.Status.Answers, Is.False);
    }

    // ---- the talk ----

    [Test]
    public void Until_it_answers_it_is_only_asked_whether_it_is_there()
    {
        _q.Mute = true;
        Want("11111111");
        Run(4000);
        Assert.That(_q.Heard.Select(h => (int)h.Function).Distinct(), Is.EqualTo(new[] { 0 }));
        Assert.That(_q.Heard, Has.Count.EqualTo(4), "once a second");
        Assert.That(_t.Status, Is.EqualTo(new AgOpenWeb.Services.Interfaces.TerminalStatus(true, false, false, 0, 0, 0, Sort: AgOpenWeb.Services.Interfaces.ImplementSort.Spreader)));
    }

    [Test]
    public void The_first_it_hears_is_who_we_are_and_all_sections_off_then_what_is_wanted()
    {
        Want("11110000");
        Run(1500);
        Assert.That(_q.Heard.Take(3).Select(h => (int)h.Function), Is.EqualTo(new[] { 0, 0x80, 6 }));
        Assert.That(_q.Orders, Is.EqualTo(new[] { "8:00000000", "8:11110000", "8:11110000" }).Or.EqualTo(new[] { "8:00000000", "8:11110000" }));
        Assert.That(_q.Sections, Is.EqualTo("11110000"));
        Assert.That(_t.Status, Is.EqualTo(new AgOpenWeb.Services.Interfaces.TerminalStatus(true, true, false, 8, 0b1111, 0b1111, 200, Sort: AgOpenWeb.Services.Interfaces.ImplementSort.Spreader)));
    }

    [Test]
    public void The_sections_are_sent_when_they_change_and_not_again_and_again()
    {
        Working("11110000");
        int before = _q.Orders.Length;
        Run(10_000);
        Assert.That(_q.Orders, Has.Length.EqualTo(before));
        Want("11100000");
        Run(50);
        Assert.That(_q.Orders[before..], Is.EqualTo(new[] { "8:11100000" }));
        Assert.That(_q.Heard.Count(h => h.Function == 6 && h.Data.Length == 0), Is.InRange(8, 12), "asked for once a second");
    }

    [Test]
    public void An_order_that_got_lost_is_sent_again()
    {
        Working();
        _q.LoseOrders = 2;
        Want("00000000");
        Run(1600);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
    }

    [Test]
    public void An_order_to_shut_is_sent_until_it_is_shut()
    {
        Working();
        _q.LoseOrders = 10;
        Want("00000000");
        Run(9000);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
    }

    [Test]
    public void An_order_it_does_not_take_is_not_repeated_for_ever()
    {
        _q.Switch(false);
        Want("11111111");
        Run(20_000);
        Assert.That(_q.Orders.Count(o => o == "8:11111111"), Is.EqualTo(3));
        Assert.That(_t.Status.Open, Is.Zero);
    }

    [Test]
    public void What_it_says_by_itself_of_its_sections_counts_at_once()
    {
        _q.SaysChangesItself = true;
        Working();
        int before = _q.Orders.Length;
        foreach (string s in new[] { "11100000", "11110000", "00000000", "01111111" })
        {
            Want(s);
            Run(50);
            Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open), s);
            Run(3000);
            Assert.That(_t.Status.Open, Is.EqualTo(_wish.Open), s + ", later");
        }
        Assert.That(_q.Orders, Has.Length.EqualTo(before + 4), "each was sent once");
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)), "nobody's hand");
    }

    [Test]
    public void The_real_ones_word_of_its_sections_is_read()
    {
        var talk = new TuvrProtocol();
        talk.Order(0b1111, 4);
        byte[] said = Convert.FromHexString("108FAA068004000034011003" + "108FAA55010605000F0000809A011003");
        Assert.That(talk.Take(said, said.Length).Select(a => a.Sections), Is.EqualTo(new (int, ulong)?[] { (4, 0), (4, 0b1111) }));
    }

    [Test]
    public void Started_at_the_terminal_it_is_told_the_sections_anew()
    {
        _q.Switch(false);
        Want("11111111");
        Run(5000);
        _q.Switch(true);
        Run(1500);
        Assert.That(_q.Sections, Is.EqualTo("11111111"));
    }

    [Test]
    public void A_section_shut_at_the_terminal_stays_shut_whatever_is_ordered_next()
    {
        Working();
        _q.Hand(3, false);
        Run(100);
        Assert.That(_t.Status.Open, Is.EqualTo(0b11111011));
        Want("11111110");   // the last one leaves the field before the program has looked
        Run(1000);
        Assert.That(_q.Sections, Is.EqualTo("11011110"), "section 3 is the driver's");
        Assert.That(_t.TakeByHand(), Is.EqualTo((0b100UL, 0UL)));
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)), "told once");
        Want("11011110");   // the program has switched it off too
        Run(200);
        Want("11111110");   // and on again by its button
        Run(200);
        Assert.That(_q.Sections, Is.EqualTo("11111110"));
    }

    [Test]
    public void A_section_opened_again_at_the_terminal_is_given_back()
    {
        Working();
        _q.Hand(3, false);
        Run(100);
        _t.TakeByHand();
        Want("11011111");
        Run(3000);
        _q.Hand(3, true);
        Run(100);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0b100UL)));
        Assert.That(_t.Status.Open, Is.EqualTo(0xFF));
        Assert.That(_q.Orders[^1], Is.EqualTo("8:11011111"), "nothing was ordered against the driver");
    }

    [TestCase(false, Description = "on at the terminal first, then by its button here")]
    [TestCase(true, Description = "by its button here first")]
    public void A_terminal_whose_keys_only_shut_gets_its_section_back_by_the_button_here(bool buttonFirst)
    {
        _q.KeysOnlyShut = true;
        Working();
        _q.Hand(3, false);
        Run(100);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0b100UL, 0UL)));
        Want("11011111");
        Run(3000);
        if (buttonFirst) { Want("11111111"); Run(3000); Assert.That(_t.Status.Open, Is.EqualTo(0b11111011), "its key is still off"); }
        _q.Hand(3, true);
        Run(3000);
        if (!buttonFirst) { Assert.That(_q.Sections, Is.EqualTo("11011111"), "not ordered yet"); Want("11111111"); Run(300); }
        Assert.That(_q.Sections, Is.EqualTo("11111111"));
        Assert.That(_t.Status.Open, Is.EqualTo(0xFF));
    }

    [Test]
    public void A_section_opened_at_the_terminal_that_was_not_shut_there_is_only_reported()
    {
        Working("11110000");
        _q.Hand(8, true);
        Run(3000);
        Assert.That(_t.Status.Open, Is.EqualTo(0b10001111));
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
        Assert.That(_q.Sections, Is.EqualTo("11110001"), "and left alone");
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Stopped_at_the_terminal_all_are_shut_by_hand_and_started_again_they_come_back(bool quietly)
    {
        Working("11110000");
        if (quietly) _q.SwitchQuietly(false); else _q.Switch(false);
        Run(1100);
        Assert.That(_t.Status.Open, Is.Zero, "whatever it says of its sections");
        Assert.That(_t.TakeByHand(), Is.EqualTo((0b1111UL, 0UL)));
        Want("00000000");
        Run(2000);
        _q.Switch(true);
        Run(1100);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0b1111UL)));
        Want("11110000");
        Run(200);
        Assert.That(_q.Sections, Is.EqualTo("11110000"));
    }

    [Test]
    public void One_shut_by_hand_before_the_stop_does_not_come_back_with_the_start()
    {
        Working("11110000");
        _q.Hand(2, false);
        Run(100);
        _t.TakeByHand();
        Want("10110000");
        Run(1000);
        _q.Switch(false);
        Run(1100);
        _t.TakeByHand();
        Want("00000000");
        Run(1000);
        _q.Switch(true);
        Run(1100);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0b1101UL)));
    }

    [Test]
    public void The_program_switching_off_and_on_quickly_is_nobodys_hand()
    {
        Working();
        foreach (string w in new[] { "00000000", "11111111", "00001111", "11111111" }) { Want(w); Run(50); }
        Run(2000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)));
        Assert.That(_q.Sections, Is.EqualTo("11111111"));
    }

    // ---- a spreader shuts from the outside in ----

    private void Spreader(string sections)
    {
        _q = new EmulatedQuantron(4) { InnerFirst = true, SaysChangesItself = true };
        _wish = new(0, 4, 0, true);
        Want(sections);
        Run(1500);
        Assert.That(_q.Sections, Is.EqualTo(sections), "at work");
    }

    [TestCase("1011", "0011", 0b1100UL)]
    [TestCase("1101", "1100", 0b0011UL)]
    [TestCase("1001", "0000", 0UL)]
    public void An_outer_one_that_goes_with_the_one_inside_of_it_was_not_shut_by_hand(string wanted, string open, ulong can)
    {
        Spreader("1111");
        int before = _q.Orders.Length;
        Want(wanted);
        Run(5000);
        Assert.That(_q.Sections, Is.EqualTo(open));
        Assert.That(_t.TakeByHand(), Is.EqualTo((0UL, 0UL)), "nobody shut it there");
        Assert.That((_t.Status.Open, _t.Status.Ordered), Is.EqualTo((can, can)), "no fault to tell of");
        Assert.That(_q.Orders.Length - before, Is.LessThanOrEqualTo(3), "not ordered for ever");
        Want("1111");
        Run(500);
        Assert.That(_q.Sections, Is.EqualTo("1111"), "it works on with the one inside of it");
    }

    [Test]
    public void An_outer_one_shut_by_hand_while_the_inner_one_works_is()
    {
        Spreader("1111");
        _q.Hand(1, false);
        Run(1000);
        Assert.That(_t.TakeByHand(), Is.EqualTo((1UL, 0UL)));
        Assert.That(_q.Sections, Is.EqualTo("0111"));
    }

    // ---- the speed ----

    [TestCase(8.0, 2223u)]   // 2222 mm/s are 7.9992 km/h: a terminal that cuts off showed 7.9
    [TestCase(60.0, 16667u)]
    [TestCase(18.0, 5000u)]
    [TestCase(0.0, 0u)]
    public void The_speed_is_never_shown_a_tenth_too_low(double kmh, uint mm)
    {
        _wish = _wish with { Speed = kmh / 3.6 };
        Run(1000);
        Assert.That(_q.Speeds[^1], Is.EqualTo((mm, (byte)1)));
    }

    [Test]
    public void The_speed_goes_five_times_a_second_and_is_not_rounded()
    {
        _wish = _wish with { Speed = 12.34 / 3.6 };   // 12.34 km/h: 12.3 in tenths
        Run(3000);
        int before = _q.Speeds.Length;
        Run(2000);
        Assert.That(_q.Speeds.Length - before, Is.EqualTo(10));
        Assert.That(_q.Speeds[^1], Is.EqualTo((3428u, (byte)1)));
        _wish = _wish with { Speed = -1.5 };
        Run(200);
        Assert.That(_q.Speeds[^1], Is.EqualTo((1500u, (byte)1)), "backwards");
    }

    [TestCase(3.0, false)]
    [TestCase(double.NaN, true)]
    public void A_speed_nobody_knows_goes_as_standing_and_not_valid(double speed, bool known)
    {
        _wish = _wish with { Speed = speed, SpeedKnown = known };
        Run(1000);
        Assert.That(_q.Speeds, Is.Not.Empty.And.All.EqualTo((0u, (byte)0)));
    }

    // ---- gone and back ----

    [Test]
    public void Silent_it_is_soon_uncertain_then_gone_and_greeted_anew_when_it_is_back()
    {
        Working();
        _q.Mute = true;
        Run(2000);
        Assert.That(_t.Status.Quiet, Is.False, "one answer missed");
        Run(1500);
        Assert.That(_t.Status is { Answers: true, Quiet: true }, Is.True);
        Run(2500);
        Assert.That(_t.Status is { Answers: false, Open: 0 }, Is.True);
        int before = _q.Heard.Count;
        Run(3000);
        Assert.That(_q.Heard.Skip(before).Select(h => (int)h.Function).Distinct(), Is.EqualTo(new[] { 0 }), "only asked");
        before = _q.Orders.Length;
        _q.Mute = false;
        Run(2500);
        Assert.That(_q.Orders[before..(before + 2)], Is.EqualTo(new[] { "8:00000000", "8:11111111" }));
        Assert.That(_q.Sections, Is.EqualTo("11111111"));
    }

    [Test]
    public void Back_by_itself_after_it_was_gone_it_is_greeted_too()
    {
        Working();
        _q.Mute = true;
        _now += 6000;   // the program did not look meanwhile
        _q.Mute = false;
        _q.Hand(1, true);
        Hear();
        int before = _q.Orders.Length;
        Run(500);
        Assert.That(_q.Orders[before], Is.EqualTo("8:00000000"));
    }

    [Test]
    public void The_last_word_is_all_sections_off_and_nothing_comes_after_it()
    {
        Working();
        foreach (byte[] f in _t.Farewell()) _q.Write(f);
        Hear();
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
        Assert.That(_t.AllShut, Is.True);
        Assert.That(_t.Due(_wish), Is.Empty);
        _t.Closed();
        _t.Opened();
        Assert.That(_t.Farewell(), Is.Empty, "nobody has answered");
    }

    // ---- other terminals ----

    [Test]
    public void The_number_of_its_sections_is_its_own()
    {
        _q = new EmulatedQuantron(6);
        Want("11111111");
        Run(2000);
        Assert.That(_t.Status is { Sections: 6, Open: 0b111111, Ordered: 0xFF }, Is.True);
        Assert.That(_q.Orders.Count(o => o == "8:11111111"), Is.LessThanOrEqualTo(4));
    }

    [Test]
    public void Another_number_of_sections_here_is_sent_at_once()
    {
        Working("11110000");
        Want("1111");
        Run(50);
        Assert.That(_q.Orders[^1], Is.EqualTo("4:1111"));
    }

    [Test]
    public void Sections_said_without_their_number_are_as_many_as_before()
    {
        Working("11110000");
        _q.Say(6, [0x80, 0xFF, 0xFF, 0b1011]);
        Hear();
        Assert.That(_t.Status is { Sections: 8, Open: 0b1011 }, Is.True);
        _q.Say(6, [0x80, 16, 0, 0xFF]);   // less than it says
        Hear();
        Assert.That(_t.Status is { Sections: 8, Open: 0b1011 }, Is.True);
    }

    [Test]
    public void Sixty_four_sections_are_all_told()
    {
        _q = new EmulatedQuantron(64);
        _wish = _wish with { Open = ulong.MaxValue ^ 1, Sections = 64 };
        Run(1500);
        Assert.That(_t.Status.Open, Is.EqualTo(ulong.MaxValue ^ 1));
        Assert.That(_q.Sections, Is.EqualTo("0" + new string('1', 63)));
    }

    // ---- the rate ----

    [Test]
    public void The_real_ones_words_for_the_rate_and_for_what_it_does_not_know()
    {
        var p = new TuvrProtocol();
        p.Begin();
        Assert.That(Convert.ToHexString(p.AskRate()), Is.EqualTo("108EAA05AF001003"));
        byte[] said = Convert.FromHexString("108FAA05D0390000B8011003");   // (a QUANTRON-E2 with 1480 kg/ha set, 2027-01-01)
        Assert.That(p.Take(said, said.Length), Is.EqualTo(new[] { new TerminalAnswer(Rate: 1480) }));
        byte[] no = Convert.FromHexString("108FAAE00310108EAA09B300010395031003"), unasked = Convert.FromHexString("108FAA5501060500000000808B011003");
        Assert.That(p.Take(no, no.Length), Is.EqualTo(new[] { new TerminalAnswer() }), "a refusal");
        Assert.That(p.Take(unasked, unasked.Length), Is.EqualTo(new[] { new TerminalAnswer() }), "a word of the other language");
    }

    [Test]
    public void The_rate_set_at_the_terminal_is_shown_and_never_written_unasked()
    {
        Working();
        Run(1500);
        Assert.That(_t.Status.Rate, Is.EqualTo(200));
        _q.Rate = 239.5;
        Run(1500);
        Assert.That(_t.Status.Rate, Is.EqualTo(239.5));
        Assert.That(_q.Rates, Is.Empty);
        int asked = _q.Heard.Count(h => h.Function == 5);
        Run(10_000);
        Assert.That(_q.Heard.Count(h => h.Function == 5) - asked, Is.InRange(8, 12), "once a second");
    }

    [Test]
    public void A_rate_set_here_counts_when_the_terminal_says_it()
    {
        Working();
        Run(1500);
        Assert.That(_t.SetRate(250), Is.True);
        Run(1000);
        Assert.That(_q.Rate, Is.EqualTo(250));
        Assert.That((_t.Status.Rate, _t.Status.RateOrdered), Is.EqualTo(((double?)250, (double?)null)));
        Run(10_000);
        Assert.That(_q.Rates, Is.EqualTo(new[] { 250.0 }), "once");
        Assert.That(_t.TakeRefusedRate(), Is.Null);
    }

    [Test]
    public void A_rate_set_at_the_terminal_meanwhile_wins_over_the_one_on_its_way()
    {
        Working();
        Run(1500);
        _q.KeepsRate = true;
        _t.SetRate(250);
        Run(3000);
        _q.Rate = 320;   // typed in there
        _q.KeepsRate = false;
        Run(10_000);
        Assert.That((_q.Rate, _t.Status.Rate), Is.EqualTo((320.0, (double?)320)));
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new AgOpenWeb.Services.Interfaces.RateRefused(250, 320)), "told at the screen here");
    }

    [Test]
    public void A_rate_it_takes_only_after_some_seconds_gets_there()
    {
        Working();
        Run(1500);
        _q.KeepsRate = true;
        _t.SetRate(250);
        Run(6000);
        Assert.That(_t.Status.RateOrdered, Is.EqualTo(250));
        _q.KeepsRate = false;
        Run(2500);
        Assert.That((_q.Rate, _t.Status.Rate, _t.Status.RateOrdered, _t.TakeRefusedRate()), Is.EqualTo((250.0, (double?)250, (double?)null, (AgOpenWeb.Services.Interfaces.RateRefused?)null)));
    }

    [Test]
    public void What_comes_out_is_read_while_it_is_started()
    {
        _q.Flow = 7435;
        Working();
        Run(1000);
        Assert.That(_t.Status.More.Actual, Is.EqualTo(743.5));
        _q.Flow = 0;
        Run(1500);
        Assert.That(_t.Status.More.Actual, Is.Null, "nothing said");
        _q.Flow = 7435;
        _q.Switch(false);
        Run(1500);
        Assert.That(_t.Status.More.Actual, Is.Null, "the last one, and nothing comes out");
    }

    [Test]
    public void A_rate_it_does_not_take_is_told_and_not_tried_for_ever()
    {
        Working();
        Run(1500);
        _q.KeepsRate = true;
        _t.SetRate(250);
        Run(12_000);
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new AgOpenWeb.Services.Interfaces.RateRefused(250, 200)));
        Assert.That(_q.Rates, Has.Length.EqualTo(5));
        _q.KeepsRate = false;
        _q.Takes = r => r / 10;
        _t.SetRate(300);
        Run(12_000);
        Assert.That(_t.TakeRefusedRate(), Is.EqualTo(new AgOpenWeb.Services.Interfaces.RateRefused(300, 30)), "never taken for set");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void One_that_does_not_know_the_rate_is_not_asked_for_it_for_ever(bool refuses)
    {
        _q.RefusesRate = refuses;
        _q.NoRate = !refuses;
        Working();
        Run(20_000);
        Assert.That(_q.Heard.Count(h => h.Function == 5), Is.EqualTo(3));
        Assert.That(_t.Status.Rate, Is.Null);
        Assert.That(_t.SetRate(250), Is.False);
        Assert.That(_t.Status.Answers, Is.True);
    }
}
