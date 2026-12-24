// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using AgOpenWeb.Services.Configurator;
using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;

namespace AgOpenWeb.Services.Tests.Configurator;

// The network update against a simulated module (the AogNetUpdate protocol): the module refusing while it
// steers (Busy), the protocol version, the board check, and which firmware the module runs after an update.
public class NetFirmwareUpdaterTests
{
    private static readonly IPAddress ModuleIp = IPAddress.Parse("192.168.5.126");

    // a module answering on its own thread, as the real one answers over the network
    private sealed class FakeModule
    {
        public NetFirmwareUpdater Updater;
        public byte Version = 1;
        public string Name = "AIO v4 (OTA & RawGNSS), Dec 18 2026 10:11:12";
        public byte BeginStatus, EndStatus;
        public int Begins, Pieces, Ends;
        public IPAddress LastTarget;

        public bool Send(byte[] m, IPAddress to)
        {
            LastTarget = to;
            char cmd = (char)m[5];
            byte[] body;
            switch (cmd)
            {
                case 'Q':
                    body = new byte[] { (byte)'q', 0, Version, 0x40 }.Concat(Encoding.ASCII.GetBytes(Name)).ToArray();
                    break;
                case 'B':
                    Begins++;
                    body = new byte[] { (byte)'b', BeginStatus };
                    break;
                case 'D':
                    Pieces++;
                    body = new byte[] { (byte)'d', 0, m[6], m[7], m[8], m[9] };
                    break;
                case 'E':
                    Ends++;
                    body = new byte[] { (byte)'e', EndStatus };
                    break;
                default:
                    return true;
            }
            ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(5); Updater.Answer(body, ModuleIp); });
            return true;
        }
    }

    private static FakeModule Module()
    {
        var m = new FakeModule();
        m.Updater = new NetFirmwareUpdater(m.Send);
        return m;
    }

    // a small Teensy 4 image: FCFB at 0, the boot data tag at 0x1000, the firmware's name in it
    private static IntelHex Hex(string name)
    {
        var image = new byte[0x3000];
        Encoding.ASCII.GetBytes("FCFB").CopyTo(image, 0);
        image[0x1000] = 0xD1;
        Encoding.ASCII.GetBytes("GPS1 serial port\0").CopyTo(image, 0x1800);
        Encoding.ASCII.GetBytes(name + "\0").CopyTo(image, 0x2000);
        var sb = new StringBuilder();
        sb.Append(":0200000460009A\n");   // the upper address: 0x6000xxxx
        for (int a = 0; a < image.Length; a += 16)
        {
            var rec = new byte[4 + 16];
            rec[0] = 16;
            rec[1] = (byte)(a >> 8);
            rec[2] = (byte)a;
            rec[3] = 0;
            Array.Copy(image, a, rec, 4, 16);
            sb.Append(':').Append(string.Concat(rec.Select(b => b.ToString("X2")))).Append(Checksum(rec).ToString("X2")).Append('\n');
        }
        sb.Append(":00000001FF\n");
        return IntelHex.Parse(new StringReader(sb.ToString()));
    }

    private static byte Checksum(byte[] rec)
    {
        int sum = rec.Sum(b => b);
        return (byte)(-sum & 0xFF);
    }

    [Test]
    public void Status_BusyHasItsOwnText()
    {
        string busy = NetFirmwareUpdater.Status(7);
        Assert.That(busy, Does.Contain("autosteer").IgnoreCase);
        Assert.That(busy, Does.Not.StartWith("error"));
    }

    [Test]
    public void Update_RefusedWhileSteering_SaysSoAndSendsNoPiece()
    {
        FakeModule m = Module();
        m.BeginStatus = 7;
        Assert.That(m.Updater.Query(2000), Is.EqualTo(m.Name));
        var ex = Assert.Throws<IOException>(() => m.Updater.Update(Hex(m.Name), null, CancellationToken.None));
        Assert.That(ex.Message, Does.Contain(NetFirmwareUpdater.Status(7)));
        Assert.That(m.Pieces, Is.EqualTo(0));
    }

    [Test]
    public void Update_EndRefusedWhileSteering_SaysSo()
    {
        FakeModule m = Module();
        m.EndStatus = 7;
        m.Updater.Query(2000);
        var ex = Assert.Throws<IOException>(() => m.Updater.Update(Hex(m.Name), null, CancellationToken.None));
        Assert.That(ex.Message, Does.Contain(NetFirmwareUpdater.Status(7)));
        Assert.That(m.Ends, Is.EqualTo(1));
    }

    [Test]
    public void Query_AnotherProtocolVersion_NoUpdate()
    {
        FakeModule m = Module();
        m.Version = 2;
        Assert.That(m.Updater.Query(2000), Is.EqualTo(m.Name));
        Assert.That(m.Updater.ModuleProtocol, Is.EqualTo(2));
        Assert.Throws<IOException>(() => m.Updater.Update(Hex(m.Name), null, CancellationToken.None));
        Assert.That(m.Begins, Is.EqualTo(0));
    }

    [Test]
    public void Query_OfOneModule_GoesToItOnly()
    {
        FakeModule m = Module();
        Assert.That(m.Updater.Query(2000, ModuleIp), Is.EqualTo(m.Name));
        Assert.That(m.LastTarget, Is.EqualTo(ModuleIp));
        m.Updater.Query(2000);
        Assert.That(m.LastTarget, Is.Null);   // the whole subnet
    }

    [Test]
    public void EmbeddedName_FoundInTheImage()
    {
        string name = "CANBUS CommonRail (OTA & RawGNSS), Dec 18 2026 10:11:12";
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex(name)), Is.EqualTo(name));
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex("Keya (OTA & RawGNSS), Dec  3 2026")), Is.EqualTo("Keya (OTA & RawGNSS), Dec  3 2026"));
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex("some other firmware")), Is.Null);
    }

    [Test]
    public void RunsTheSentFirmware_ComparesTheWholeName()
    {
        string sent = "AIO v4 (OTA & RawGNSS), Dec 18 2026 10:11:12";
        Assert.That(NetFirmwareUpdater.RunsSentFirmware(sent, sent), Is.True);
        Assert.That(NetFirmwareUpdater.RunsSentFirmware("AIO v4 (OTA & RawGNSS), Dec 18 2026 09:00:00", sent), Is.False);
        Assert.That(NetFirmwareUpdater.RunsSentFirmware(null, sent), Is.False);
    }

    [Test]
    public void EmbeddedName_OtaOnlyImageIsFoundToo()
    {
        // the OTA-only firmwares (the original code plus the network update) name themselves "<board> (OTA), <date>"
        string name = "CANBUS CommonRail (OTA), Dec 18 2026 10:11:12";
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex(name)), Is.EqualTo(name));
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex("AIO v4 (OTA), Dec 18 2026")), Is.EqualTo("AIO v4 (OTA), Dec 18 2026"));
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex("AIO v4 (OTA), ")), Is.Null);   // nothing after the marker: not a name
        Assert.That(NetFirmwareUpdater.EmbeddedName(Hex("AIO v4 (OTA) without comma")), Is.Null);
    }

    [TestCase("AIO v4 (OTA), Dec 18 2026 10:11:12", "AIO v4 (OTA & RawGNSS), Nov 26 2026", true)]
    [TestCase("AIO v4 (OTA & RawGNSS), Dec 18 2026", "AIO v4 (OTA), Nov 26 2026", true)]
    [TestCase("CANBUS All-In-One (OTA), Dec 18 2026", "CANBUS All-In-One (OTA & RawGNSS), Nov 26 2026", true)]
    [TestCase("CANBUS All-In-One (OTA), Dec 18 2026", "CANBUS CommonRail (OTA), Nov 26 2026", false)]
    [TestCase("AIO v4 (OTA), Dec 18 2026", "AIO v2.5 (OTA), Dec 18 2026", false)]
    [TestCase("Keya (OTA), Dec 18 2026", "AIO v4 (OTA), Dec 18 2026", false)]
    public void SameBoard_OtaOnlyAndRawGnssFirmwaresOfOneBoardAreTheSame(string running, string firmware, bool same)
    {
        Assert.That(NetFirmwareUpdater.SameBoard(running, firmware), Is.EqualTo(same));
    }

    [TestCase("AIO v4 (OTA & RawGNSS), Dec 18 2026 10:11:12", "AIO v4 (OTA & RawGNSS), Nov 26 2026", true)]
    [TestCase("AIO v4 (OTA & RawGNSS), Dec 18 2026", "CANBUS All-In-One (OTA & RawGNSS), Dec 18 2026", false)]
    [TestCase("Keya (OTA & RawGNSS), Dec 18 2026", "AIO v2.5 (OTA & RawGNSS), Dec 18 2026", false)]
    public void SameBoard(string running, string firmware, bool same)
    {
        Assert.That(NetFirmwareUpdater.SameBoard(running, firmware), Is.EqualTo(same));
    }
}
