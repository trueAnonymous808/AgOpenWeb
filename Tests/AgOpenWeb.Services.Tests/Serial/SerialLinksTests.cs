// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Configurator;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Serial;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>AgIO's serial ports: a receiver, modules and a radio on a cable instead of the network.</summary>
[TestFixture]
public class SerialLinksTests
{
    // A cable with a device on it that talks at one speed; another speed brings rubbish, as a real one does.
    private sealed class Cable : IHostSerialPort
    {
        public readonly BlockingCollection<byte[]> In = new();
        public readonly ConcurrentQueue<byte[]> Out = new();
        public int RightBaud = 115200, Opened, OpenNow;
        public volatile bool Unplugged;
        private int _baud;

        public IHostSerialPort Open(int baud)
        {
            if (Unplugged) throw new IOException("The port does not exist");
            if (Interlocked.Increment(ref OpenNow) > 1) { Interlocked.Decrement(ref OpenNow); throw new UnauthorizedAccessException("in use"); }
            Interlocked.Increment(ref Opened);
            _baud = baud;
            return this;
        }

        public int Read(byte[] buffer)
        {
            if (Unplugged) throw new IOException("gone");
            if (!In.TryTake(out byte[]? d, 20)) return 0;
            if (_baud != RightBaud) d = d.Select(b => (byte)(b ^ 0xA5)).ToArray();
            d.CopyTo(buffer, 0);
            return d.Length;
        }

        public void Write(byte[] data) { if (Unplugged) throw new IOException("gone"); Out.Enqueue(data); }
        public void Dispose() => Interlocked.Decrement(ref OpenNow);
    }

    private readonly Dictionary<string, Cable> _cables = new() { ["COM3"] = new(), ["COM4"] = new() };
    private readonly ConcurrentQueue<byte[]> _taken = new();
    private IUdpCommunicationService _udp = null!;
    private INtripClientService _ntrip = null!;
    private AppSettings _set = null!;
    private SerialLinks _links = null!;

    [SetUp]
    public void Up()
    {
        _cables["COM3"] = new(); _cables["COM4"] = new();
        _taken.Clear();
        _udp = Substitute.For<IUdpCommunicationService>();
        _udp.When(u => u.TakeFromSerial(Arg.Any<byte[]>(), Arg.Any<IPEndPoint>())).Do(c => _taken.Enqueue(c.Arg<byte[]>()));
        _ntrip = Substitute.For<INtripClientService>();
        _set = new AppSettings();
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(_set);
        _links = new SerialLinks(_udp, settings, _ntrip, new HostSerialPorts(() => _cables.Keys.ToList(), _ => false, (p, b) => _cables[p].Open(b)))
        {
            Retry = TimeSpan.FromMilliseconds(50), Listen = TimeSpan.FromMilliseconds(200),
        };
        _links.Start();
    }

    [TearDown] public void Down() => _links.Dispose();

    private static void Until(Func<bool> done, string what)
    {
        for (int i = 0; i < 400; i++) { if (done()) return; Thread.Sleep(10); }
        Assert.Fail("not in 4 s: " + what);
    }

    private static byte[] Pgn(byte source, byte number, params byte[] data)
    {
        var d = new byte[6 + data.Length];
        d[0] = 0x80; d[1] = 0x81; d[2] = source; d[3] = number; d[4] = (byte)data.Length;
        data.CopyTo(d, 5);
        d[^1] = (byte)d.Skip(2).Take(d.Length - 3).Sum(b => b);
        return d;
    }

    private static readonly byte[] Gga = Encoding.ASCII.GetBytes("$GPGGA,120000.00,0000.0000,N,00000.0000,E,4,12,0.6,100.0,M,,M,1.0,0*5B\r\n");
    private SerialLinks.Row Row(string use) => _links.Look().Links.First(r => r.Use == use);

    [Test]
    public void The_receivers_speed_is_found_and_its_sentences_come_in_whole()
    {
        var c = _cables["COM3"];
        c.RightBaud = 460800;   // the second one tried
        using var stop = new CancellationTokenSource();
        var talk = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested) { c.In.Add(Gga[..30]); c.In.Add(Gga[30..]); await Task.Delay(30); }
        });
        Assert.That(_links.Set("gps", "COM3", 0, true), Is.True);
        Until(() => Row("gps") is { Hears: true, FoundBaud: 460800 }, "the speed found");
        Until(() => _taken.Any(d => d.SequenceEqual(Gga)), "a whole sentence");
        stop.Cancel();
        talk.Wait();
        Assert.That(_set.SerialLinks.Single(s => s.Use == "gps").Baud, Is.Zero, "it stays on auto");
    }

    [Test]
    public void A_module_on_a_cable_is_heard_and_gets_the_newest_of_each_message()
    {
        var c = _cables["COM3"];
        c.RightBaud = 38400;
        _links.Set("steer", "COM3", 38400, true);
        Until(() => Row("steer").Open, "open");
        byte[] hello = { 0x80, 0x81, 126, 126, 5, 1, 2, 3, 4, 5, 71 }, data = Pgn(126, 253, 1, 2, 3, 4, 5, 6, 7, 8);
        byte[] bad = Pgn(126, 253, 9, 9, 9); bad[^1] ^= 1;
        c.In.Add(new byte[] { 1, 0x80, 2 }.Concat(hello).Concat(bad).Concat(data.Take(5)).ToArray());
        c.In.Add(data.Skip(5).ToArray());
        Until(() => _taken.Count >= 2, "both messages");
        Assert.That(_taken.ToArray(), Is.EqualTo(new[] { hello, data }));

        var buffer = Pgn(127, 254, 0, 0, 0, 0, 0, 0, 0, 0);
        for (byte i = 0; i < 200; i++) { buffer[5] = i; _udp.SentToModules += Raise.Event<Action<byte[]>>(buffer); }
        _udp.SentToModules += Raise.Event<Action<byte[]>>(Pgn(127, 229, 1));   // the zones are the machine's
        _udp.SentToModules += Raise.Event<Action<byte[]>>(Pgn(127, 201, 1));   // the network's own
        Until(() => c.Out.LastOrDefault() is { } d && d[5] == 199, "the newest");
        Assert.That(c.Out, Has.Count.LessThan(40));
        Assert.That(c.Out.Select(d => d[3]).Distinct(), Is.EqualTo(new byte[] { 254 }));
    }

    [Test]
    public void An_unplugged_port_comes_back_by_itself()
    {
        var c = _cables["COM3"];
        _links.Set("machine", "COM3", 115200, true);
        Until(() => Row("machine").Open, "open");
        c.Unplugged = true;
        Until(() => Row("machine") is { Open: false, Error.Length: > 0 }, "seen as gone");
        c.Unplugged = false;
        Until(() => Row("machine") is { Open: true, Error: "" }, "open again");
        _links.Set("machine", "COM3", 115200, false);
        Assert.That(c.OpenNow, Is.Zero);
    }

    [Test]
    public void Corrections_go_to_the_receivers_port_and_the_radios_only_without_the_internets()
    {
        _links.Set("gps", "COM3", 115200, true);
        _links.Set("radio", "COM4", 115200, true);
        Assert.That(_links.Set("imu", "COM4", 38400, true), Is.False, "one port, one use");
        Until(() => Row("gps").Open && Row("radio").Open, "both open");
        _ntrip.CorrectionsForwarded += Raise.Event<Action<byte[]>>(new byte[] { 0xD3, 1 });
        Until(() => _cables["COM3"].Out.Count == 1, "the internet's");
        _cables["COM4"].In.Add(new byte[] { 0xD3, 2 });
        Until(() => _cables["COM3"].Out.Count == 2, "the radio's");
        _ntrip.IsConnected.Returns(true);
        _cables["COM4"].In.Add(new byte[] { 0xD3, 3 });
        Until(() => Row("radio").BytesIn == 4, "read");
        Thread.Sleep(50);
        Assert.That(_cables["COM3"].Out, Has.Count.EqualTo(2));
        Assert.That(_links.SetFrequency("441,5"), Is.True);
        Until(() => _cables["COM4"].Out.Any(d => Encoding.ASCII.GetString(d) == "SL&F=441.500\n"), "the channel");
        Assert.That(_links.SetFrequency("5;x"), Is.False);
    }

    [Test]
    public void The_monitor_opens_a_port_or_listens_to_one_that_is_open()
    {
        _links.Watch(0, "COM4", 115200);
        Until(() => _cables["COM4"].OpenNow == 1, "opened for it");
        _cables["COM4"].In.Add(Encoding.ASCII.GetBytes("hello\r\nthere\r\n"));
        Until(() => _links.Watch(0, "COM4", 115200).Log.Count == 2, "two lines");
        _links.Set("gps", "COM3", 115200, true);
        Until(() => Row("gps").Open, "open");
        int next = _links.Watch(0, "COM3", 115200).Next;
        Assert.That(_cables["COM4"].OpenNow, Is.Zero, "the other is let go");
        _cables["COM3"].In.Add(Gga);
        Until(() => _links.Watch(next, "COM3", 115200).Log.Any(l => l.StartsWith("$GPGGA")), "the receiver's line");
        Assert.That(_cables["COM3"].Opened, Is.EqualTo(1));
    }

    [Test]
    public void A_port_lent_for_writing_a_firmware_is_closed()
    {
        _links.Set("steer", "COM3", 115200, true);
        Until(() => Row("steer").Open, "open");
        _links.LendPort("COM3");
        Assert.That(_cables["COM3"].OpenNow, Is.Zero);
        Thread.Sleep(200);
        Assert.That(_cables["COM3"].OpenNow, Is.Zero);
    }
}
