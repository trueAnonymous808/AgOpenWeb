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
    private EmulatedAsd _asd = null!;
    private EmulatedHardi _hardi = null!;
    private EmulatedAgTronik _ag = null!;
    private EmulatedBogballe _bog = null!;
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
        _asd = new EmulatedAsd();
        _hardi = new EmulatedHardi();
        _ag = new EmulatedAgTronik();
        _bog = new EmulatedBogballe();
        _udp = Substitute.For<IUdpCommunicationService>();
        _set = new AppSettings();
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM3", "COM4"], _ => false, (p, b) => p == "COM5" ? _asd.Open(b) : (p == "COM3" ? _q : _other).Open(b)))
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
        _asd.In.Dispose();
        _hardi.In.Dispose();
        _ag.In.Dispose();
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
        Assert.That(_q.Heard.Select(h => (int)h.Function).Distinct(), Is.EquivalentTo(new[] { 0, 0x80, 5, 6, 0x81 }), "only what it understands: no PGN, no correction");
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
        Assert.That(all.Select(t => t.Name), Is.Ordered.And.Contains("Rauch QUANTRON-E2 (TUVR)").And.Contains("Rauch QUANTRON-E2 (GPS Control)"));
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

    // ---- which one it is, found by itself ----

    [Test]
    public void What_terminal_it_is_is_found_by_itself()
    {
        Assert.That(Row("terminal").Terminal, Is.EqualTo("auto"), "nothing to choose");
        Want(0xFF);
        Assert.That(_links.Set("terminal", "COM5", 0, true, "auto"), Is.True);
        Until(() => _asd.Sections == "1111111100000000", "the sections open");
        Assert.That(_asd.Baud, Is.EqualTo(19200));
        Assert.That(_links.ImplementTerminal.Name, Is.EqualTo("GPS Control"));
        Assert.That(Row("terminal") is { Terminal: "auto", Open: true, Hears: true, FoundBaud: 19200, FoundTerminal: "GPS Control" }, Is.True);
        Assert.That(_links.ImplementTerminal.Status.Sort, Is.EqualTo(ImplementSort.Unknown), "it does not say what it drives");
        Assert.That(_links.Set("terminal", "COM3", 0, true, "auto"), Is.True);
        Assert.That(_asd.Sections, Is.EqualTo("0000000000000000"), "the one left is shut");
        Until(() => _q.Sections == "11111111", "the other one's sections open");
        Assert.That(_links.ImplementTerminal.Name, Is.EqualTo("TUVR"));
        Assert.That(_set.SerialLinks.Single(s => s.Use == "terminal").Terminal, Is.EqualTo("auto"));
    }

    [Test]
    public void A_sprayers_controller_is_found_by_itself_too()
    {
        _links.Dispose();
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM6"], _ => false, (_, b) => _hardi.Open(b)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200), Implement = () => (8, 2.5, true),
        };
        _links.Start();
        Want(0xFF);
        Assert.That(_links.Set("terminal", "COM6", 0, true, "auto"), Is.True);
        Until(() => _hardi.Sections == "11111111", "the sections open");
        Assert.That((_hardi.Baud, _links.ImplementTerminal.Name, _links.ImplementTerminal.Status.Sort), Is.EqualTo((9600, "Hardi", ImplementSort.Sprayer)));
        Until(() => _links.ImplementTerminal.Status.Rate == 150, "the rate that is set there");
        Assert.That(_links.SetRate(180), Is.True);
        Until(() => Math.Abs(_hardi.Rate - 180) < 0.01 && _links.ImplementTerminal.Status.Rate == 180, "the rate");
        Assert.That(_links.Set("terminal", "COM6", 0, false, "auto"), Is.True);
        Assert.That(_hardi.Sections, Is.EqualTo("00000000"), "shut before the port is let go");
    }

    [Test]
    public void An_AG_Tronik_is_found_by_itself_too()
    {
        _links.Dispose();
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM6"], _ => false, (_, b) => _ag.Open(b)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200), Implement = () => (7, 2.5, true),
        };
        _links.Start();
        Want(0x7F);
        Assert.That(_links.Set("terminal", "COM6", 0, true, "auto"), Is.True);
        Until(() => _ag.Sections == "1111111" && _links.ImplementTerminal.Status.Open == 0x7F, "the sections open");
        Assert.That((_ag.Baud, _links.ImplementTerminal.Name, _links.ImplementTerminal.Status.Sections), Is.EqualTo((115200, "AG-Tronik", 7)));
        Assert.That(_links.Set("terminal", "COM6", 0, false, "auto"), Is.True);
        Assert.That(_ag.Sections, Is.EqualTo("0000000"), "shut before the port is let go");
    }

    [Test]
    public void A_Bogballe_is_found_by_itself_too()
    {
        _links.Dispose();
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM6"], _ => false, (_, b) => _bog.Open(b)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200), Implement = () => (4, 2.5, true),
        };
        _bog.Start(true);
        _links.Start();
        Want(0b1110);
        Assert.That(_links.Set("terminal", "COM6", 0, true, "auto"), Is.True);
        Until(() => _bog.Sections == "00111111" && _links.ImplementTerminal.Status.Open == 0b1110, "the sections open");
        Assert.That((_bog.Baud, _links.ImplementTerminal.Name, _bog.Spreads), Is.EqualTo((9600, "Bogballe CALIBRATOR", 18.0)));
        Assert.That(_bog.Heard.Where(h => h.Text.StartsWith("S:SOrl")).First().Text, Is.EqualTo("S:SOrlSE:0:"));
        Assert.That(_links.Set("terminal", "COM6", 0, false, "auto"), Is.True);
        Assert.That(_bog.Sections, Is.EqualTo("00000000"), "shut before the port is let go");
    }

    [Test]
    public void While_it_looks_for_it_it_only_asks()
    {
        _q.Mute = _asd.Mute = true;
        Want(0xFF);
        Assert.That(_links.Set("terminal", "COM3", 0, true, "auto"), Is.True);
        Until(() => _q.Opened >= 8, "every one tried more than once");
        Assert.That(_links.ImplementTerminal.Name, Is.Empty);
        Assert.That(_links.ImplementTerminal.Status is { On: true, Answers: false }, Is.True);
        string[] questions = TerminalKinds.Found.Select(k => { var t = k.Talk(); t.Begin(); return Convert.ToHexString(t.Alive()!); }).ToArray();
        Assert.That(_q.Noise.Select(Convert.ToHexString).Except(questions), Is.Empty);
        Assert.That(_q.Heard.Select(h => ((int)h.Function, h.Data.Length)).Distinct(), Is.EqualTo(new[] { (0, 1) }), "is anybody there");
        Assert.That(_other.Opened, Is.Zero);
    }

    [Test]
    public void Another_terminal_on_the_same_cable_is_found_too()
    {
        _links.Dispose();
        bool second = false;
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => ["COM3"], _ => false, (_, b) => second ? _asd.Open(b) : _q.Open(b)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200), Implement = () => (8, 2.5, true),
        };
        _links.Start();
        Want(0xFF);
        Assert.That(_links.Set("terminal", "COM3", 0, true, "auto"), Is.True);
        Until(() => _q.Sections == "11111111", "the first");
        second = true;
        _q.Unplugged = true;
        Until(() => _asd.Sections == "1111111100000000", "the second");
        Assert.That(_links.ImplementTerminal.Name, Is.EqualTo("GPS Control"));
    }

    // ---- and the port it is on ----

    private readonly List<string> _ports = new(), _openedPorts = new();

    private void Anew(Func<string, int, IHostSerialPort> open, params string[] ports)
    {
        _links.Dispose();
        lock (_ports) { _ports.Clear(); _ports.AddRange(ports); _openedPorts.Clear(); }
        _links = new SerialLinks(_udp, Settings(), null, new HostSerialPorts(() => { lock (_ports) return _ports.ToArray(); }, _ => false,
            (p, b) => { lock (_ports) { _openedPorts.Add(p); if (!_ports.Contains(p)) throw new IOException("not there"); } return open(p, b); }, p => !p.StartsWith("USB", StringComparison.Ordinal)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200), Implement = () => (8, 2.5, true),
        };
        _links.Start();
    }

    private string[] OpenedPorts { get { lock (_ports) return _openedPorts.ToArray(); } }

    [Test]
    public void The_port_it_is_on_is_found_by_itself()
    {
        _other.Mute = true;
        _set.SerialLinks = [new SerialLinkSetting { Use = "gps", Port = "COM1", On = false }, new SerialLinkSetting { Use = "steer", Port = "COM2", On = true }];
        _set.VtAdapter = "COM9";
        Anew((p, b) => p == "COM5" ? _q.Open(b) : p == "COM2" ? new EmulatedQuantron { Mute = true }.Open(b) : _other.Open(b), "COM1", "COM2", "COM4", "COM5", "COM9", "USB1");
        Assert.That(Row("terminal").Port, Is.EqualTo("auto"), "nothing to choose");
        Want(0xFF);
        Assert.That(_links.Set("terminal", "auto", 0, true, "auto"), Is.True);
        Until(() => _q.Sections == "11111111", "the sections open");
        Assert.That(Row("terminal") is { Port: "auto", FoundPort: "COM5", FoundTerminal: "TUVR", Hears: true }, Is.True);
        Assert.That(OpenedPorts.Where(p => p != "COM2").Distinct(), Is.EquivalentTo(new[] { "COM4", "COM5" }), "not the receiver's, the module's, the CAN adapter's nor what speaks USB itself");
        Assert.That(_other.Heard.Select(h => ((int)h.Function, h.Data.Length)).Distinct(), Is.EqualTo(new[] { (0, 1) }), "the others are only asked whether anybody is there");
        Assert.That(_links.Set("gps", "COM5", 0, true), Is.False, "it is the implement's now");
    }

    [Test]
    public void What_was_found_is_tried_first_the_next_time()
    {
        _other.Mute = true;
        IHostSerialPort Open(string p, int b) => p == "COM5" ? _q.Open(b) : _other.Open(b);
        Anew(Open, "COM4", "COM5");
        Want(0xFF);
        Assert.That(_links.Set("terminal", "auto", 0, true, "auto"), Is.True);
        Until(() => _q.Sections == "11111111", "found");
        Anew(Open, "COM4", "COM5");
        Until(() => _q.Opened >= 2 && _q.Sections == "11111111", "found again");
        Assert.That(OpenedPorts, Is.EqualTo(new[] { "COM5" }));
    }

    [Test]
    public void Plugged_in_somewhere_else_it_is_found_there()
    {
        Anew((p, b) => _q.Open(b), "COM5");
        Want(0xFF);
        Assert.That(_links.Set("terminal", "auto", 0, true, "rauch-quantron-e2"), Is.True, "its name may be known and the port not");
        Until(() => _q.Sections == "11111111", "found");
        lock (_ports) _ports.Clear();
        _q.Unplugged = true;
        Until(() => !_links.ImplementTerminal.Status.Answers, "gone");
        Thread.Sleep(200);
        _q.Unplugged = false;
        lock (_ports) _ports.Add("COM7");
        int before = _q.Orders.Length;
        Until(() => _q.Orders.Length > before && Row("terminal").FoundPort == "COM7", "found at the other socket");
        Assert.That(_q.Orders[before], Is.EqualTo("8:00000000"), "shut first");
    }

    [Test]
    public void Nobody_looks_on_a_port_that_is_lent()
    {
        _other.Mute = true;
        Anew((p, b) => _other.Open(b), "COM4", "COM6");
        _links.LendPort("COM6");
        Assert.That(_links.Set("terminal", "auto", 0, true, "auto"), Is.True);
        Until(() => OpenedPorts.Length >= 6, "looked for");
        Assert.That(OpenedPorts.Distinct(), Is.EqualTo(new[] { "COM4" }));
    }

    [TestCase("COM3", @"\Device\VCP0", true)]
    [TestCase("COM4", @"\Device\Silabser0", true)]
    [TestCase("COM1", @"\Device\Serial0", true)]
    [TestCase("COM5", null, true)]
    [TestCase("COM6", @"\Device\USBSER000", false)]
    [TestCase("COM7", @"\Device\BthModem0", false)]
    [TestCase("/dev/ttyUSB0", null, true)]
    [TestCase("/dev/ttyS0", null, true)]
    [TestCase("/dev/ttyACM0", null, false)]
    [TestCase("/dev/rfcomm0", null, false)]
    [TestCase("/dev/cu.usbserial-10", null, true)]
    [TestCase("/dev/cu.usbmodem101", null, false)]
    [TestCase("/dev/cu.Bluetooth-Incoming-Port", null, false)]
    [TestCase("/dev/tty.usbserial-10", null, false)]
    public void An_implement_is_looked_for_on_a_cable_not_on_what_speaks_usb_or_bluetooth_itself(string port, string? device, bool looked) =>
        Assert.That(HostSerialPorts.IsCable(port, device), Is.EqualTo(looked));
}
