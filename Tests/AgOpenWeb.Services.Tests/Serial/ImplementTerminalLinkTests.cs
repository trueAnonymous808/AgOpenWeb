// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Services.Configurator;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Serial;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>An implement's terminal on a serial port of the computer: the port the operator picked, and no other.</summary>
[TestFixture]
public class ImplementTerminalLinkTests
{
#pragma warning disable NUnit1032   // (Down clears them up)
    private EmulatedQuantron _q = null!, _other = null!;
#pragma warning restore NUnit1032
    private IUdpCommunicationService _udp = null!;
    private AppSettings _set = null!;
    private SerialLinks _links = null!;
    private CancellationTokenSource _stop = null!;
    private Task _tick = null!;
    private long _sections;
    private volatile bool _ticking;

    [SetUp]
    public void Up()
    {
        _q = new EmulatedQuantron();
        _other = new EmulatedQuantron();
        _udp = Substitute.For<IUdpCommunicationService>();
        _set = new AppSettings();
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM3", "COM4"], _ => false, (p, b) => (p == "COM3" ? _q : _other).Open(b)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200), Implement = () => (8, 2.5, true),
        };
        _links.Start();
        // The control tick: the 64 sections with every one, as long as a field is open
        _sections = 0;
        _ticking = true;
        _stop = new CancellationTokenSource();
        var stop = _stop.Token;
        _tick = Task.Run(async () =>
        {
            var pgn = new byte[16];
            while (!stop.IsCancellationRequested)
            {
                if (_ticking)
                {
                    (pgn[0], pgn[1], pgn[2], pgn[3], pgn[4]) = (0x80, 0x81, 0x7F, 229, 10);
                    BitConverter.TryWriteBytes(pgn.AsSpan(5), Interlocked.Read(ref _sections));
                    _udp.SentToModules += Raise.Event<Action<byte[]>>(pgn);
                }
                await Task.Delay(10);
            }
        });
    }

    [TearDown]
    public void Down()
    {
        _stop.Cancel();
        _tick.Wait();
        _stop.Dispose();
        _links.Dispose();
        _q.In.Dispose();
        _other.In.Dispose();
    }

    private ISettingsService Settings()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(_set);
        return settings;
    }

    private static void Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 800; i++) { if (done()) return; Thread.Sleep(10); }
        Assert.Fail("not in 8 s: " + what);
    }

    private const string Kind = "rauch-quantron-e2";
    private void Want(byte sections) => Interlocked.Exchange(ref _sections, sections);
    private SerialLinks.Row Row(string use) => _links.Look().Links.First(r => r.Use == use);

    private void AtWork()
    {
        Want(0xFF);
        Assert.That(_links.Set("terminal", "COM3", 0, true, Kind), Is.True);
        Until(() => _q.Sections == "11111111", "the sections open");
    }

    [Test]
    public void It_is_told_the_sections_and_the_speed_on_the_port_that_was_picked_and_on_no_other()
    {
        Assert.That(_links.ImplementTerminal.Status.On, Is.False);
        AtWork();
        Until(() => _q.Speeds.Length > 2, "the speed");
        Assert.That(_q.Baud, Is.EqualTo(38400));
        Assert.That(_q.Speeds[^1], Is.EqualTo((2500u, (byte)1)));
        Assert.That(_q.Heard.Select(h => (int)h.Function).Distinct(), Is.EquivalentTo(new[] { 0, 0x80, 6, 0x81 }), "only what it understands: no PGN, no correction");
        Want(0x0F);
        Until(() => _q.Sections == "11110000", "the change");
        Assert.That(_links.ImplementTerminal.Status is { On: true, Answers: true, Sections: 8 }, Is.True);
        Assert.That(Row("terminal") is { Open: true, Hears: true, Baud: 38400 }, Is.True);
        Assert.That(_other.Opened, Is.Zero);
        Assert.That(_set.SerialLinks.Single(s => s.Use == "terminal") is { Port: "COM3", Baud: 38400, On: true }, Is.True);
    }

    [TestCase("")]
    [TestCase("one of next year")]
    public void Without_knowing_which_terminal_it_is_no_port_is_opened(string kind)
    {
        Assert.That(_links.Set("terminal", "COM3", 0, true, kind), Is.False);
        // such a setting, from a newer version
        _set.SerialLinks = [new SerialLinkSetting { Use = "terminal", Port = "COM3", On = true, Terminal = kind }];
        using var links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM3"], _ => false, (_, b) => _q.Open(b)));
        links.Start();
        Thread.Sleep(300);
        Assert.That(_q.Opened, Is.Zero);
        Assert.That(links.ImplementTerminal.Status.On, Is.False);
    }

    [Test]
    public void The_operator_picks_it_by_its_maker_and_name()
    {
        var all = _links.Look().Terminals;
        Assert.That(all.Select(t => t.Id), Is.Unique);
        Assert.That(all.Select(t => t.Name), Is.Ordered.And.Contains("Rauch QUANTRON-E2 (TUVR)").And.Contains("Rauch QUANTRON-E2 (GPS Control VRA)"));
        AtWork();
        Assert.That(_links.ImplementTerminal.Name, Is.EqualTo("Rauch QUANTRON-E2 (TUVR)"));
        Assert.That(Row("terminal").Terminal, Is.EqualTo(Kind));
    }

    [Test]
    public void Its_port_is_nobody_elses()
    {
        AtWork();
        Assert.That(_links.Set("gps", "COM3", 0, true), Is.False);
        Assert.That(_q.Opened, Is.EqualTo(1));
        _set.VtAdapter = "COM4";
        Assert.That(_links.Set("terminal", "COM4", 0, true, Kind), Is.False, "the CAN adapter's");
        Assert.That(_other.Opened, Is.Zero);
        Assert.That(_q.Sections, Is.EqualTo("11111111"), "and it works on");
    }

    [Test]
    public void Pulled_out_and_plugged_in_again_it_works_on_by_itself()
    {
        _links.Retry = TimeSpan.FromSeconds(2);
        AtWork();
        var pulled = System.Diagnostics.Stopwatch.StartNew();
        _q.Unplugged = true;
        Until(() => !_links.ImplementTerminal.Status.Answers, "gone");
        Assert.That(pulled.ElapsedMilliseconds, Is.LessThan(1000), "known at once, not when it is tried again");
        Assert.That(_links.ImplementTerminal.Status.On, Is.True);
        int before = _q.Orders.Length;
        _q.Unplugged = false;
        Until(() => _q.Orders.Length >= before + 2, "told again");
        Assert.That(_q.Orders[before..(before + 2)], Is.EqualTo(new[] { "8:00000000", "8:11111111" }));
        Until(() => _links.ImplementTerminal.Status.Open == 0xFF, "it says so");
    }

    [Test]
    public void Switched_off_the_implement_shuts_first()
    {
        AtWork();
        Assert.That(_links.Set("terminal", "COM3", 0, false, Kind), Is.True);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
        Assert.That(_q.Orders[^1], Is.EqualTo("8:00000000"));
        Assert.That(_q.OpenNow, Is.Zero);
        Assert.That(_links.ImplementTerminal.Status.On, Is.False);
    }

    [Test]
    public void With_the_end_of_the_program_the_implement_shuts_also_when_the_first_word_gets_lost()
    {
        AtWork();
        _q.LoseOrders = 1;
        _links.Dispose();
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
        Assert.That(_q.OpenNow, Is.Zero);
        Assert.That(_q.Orders[^1], Is.EqualTo("8:00000000"));
    }

    [Test]
    public void Without_a_word_from_the_control_tick_all_sections_are_off()
    {
        AtWork();
        _ticking = false;   // the field is closed, or the program hangs
        Until(() => _q.Sections == "00000000", "shut");
        _ticking = true;
        Until(() => _q.Sections == "11111111", "open again");
    }

    [Test]
    public void A_port_lent_out_is_left_with_the_sections_off()
    {
        AtWork();
        _links.LendPort("COM3");
        Assert.That(_q.OpenNow, Is.Zero);
        Assert.That(_q.Sections, Is.EqualTo("00000000"));
    }
}
