// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using AgOpenWeb.Services.Gps.Tdcp;
using AgOpenWeb.Services.Configurator;
using NUnit.Framework;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace AgOpenWeb.Services.Tests.Configurator;

public class ReceiverRepliesTests
{
    private static List<byte[]> Run(ReceiverReplies r, IEnumerable<byte[]> frames, string text)
    {
        var found = new List<byte[]>();
        r.Take(frames.ToList(), Encoding.ASCII.GetBytes(text ?? "").ToList(), found);
        return found;
    }

    [Test]
    public void MonVerAnswer_IsAReply_AndDetectedAsF9P()
    {
        var payload = new byte[40 + 30];
        Encoding.ASCII.GetBytes("1.00 (abcdef)").CopyTo(payload, 0);
        Encoding.ASCII.GetBytes("00190000").CopyTo(payload, 30);
        Encoding.ASCII.GetBytes("MOD=ZED-F9P").CopyTo(payload, 40);
        byte[] monVer = Rtcm3Frames.WrapUbx(0x0A, 0x04, payload);

        var found = Run(new ReceiverReplies(), new[] { monVer }, "");

        Assert.That(found.Count, Is.EqualTo(1));
        Assert.That(ReceiverConfig.KindFromAnswer(found[0]), Is.EqualTo(ReceiverKind.UbloxF9P));
    }

    [Test]
    public void AckFrame_IsAReply()
    {
        byte[] ack = Rtcm3Frames.WrapUbx(0x05, 0x01, new byte[] { 0x06, 0x8A });
        var found = Run(new ReceiverReplies(), new[] { ack }, "");
        Assert.That(found.Count, Is.EqualTo(1));
        Assert.That(ReceiverConfig.TryParseAck(found[0], out bool a, out byte c, out byte i) && a && c == 0x06 && i == 0x8A, Is.True);
    }

    [Test]
    public void RawMeasurementsAndRtcm_AreNotReplies()
    {
        byte[] rawx = Rtcm3Frames.WrapUbx(0x02, 0x15, new byte[16]);
        byte[] rtcm = Rtcm3Frames.Wrap(new byte[] { 0x3E, 0xD0, 0x00 });
        Assert.That(Run(new ReceiverReplies(), new[] { rawx, rtcm }, "").Count, Is.EqualTo(0));
    }

    [Test]
    public void NmeaText_IsNotAReply()
    {
        Assert.That(Run(new ReceiverReplies(), new byte[0][], "$GNGGA,1,2,3*00\r\n$GNVTG,4*00\r\n").Count, Is.EqualTo(0));
    }

    [Test]
    public void UnicoreAnswerLines_AreReplies_EvenWhenSplitAcrossReads()
    {
        var r = new ReceiverReplies();
        var found = Run(r, new byte[0][], "$GNGGA,1*00\r\n$command,VERSI");
        Assert.That(found.Count, Is.EqualTo(0));

        found = Run(r, new byte[0][], "ONA,response: OK*45\r\n#VERSIONA,97,GPS,UM982*00\r\n");
        Assert.That(found.Select(f => Encoding.ASCII.GetString(f)).ToArray(),
            Is.EqualTo(new[] { "$command,VERSIONA,response: OK*45", "#VERSIONA,97,GPS,UM982*00" }));
        Assert.That(ReceiverConfig.KindFromAnswer(found[1]), Is.EqualTo(ReceiverKind.Um982));
    }

    [Test]
    public void EndlessTextWithoutLineEnd_DoesNotGrowForever()
    {
        var r = new ReceiverReplies();
        Run(r, new byte[0][], "$command," + new string('x', 5000));
        var found = Run(r, new byte[0][], "\r\n$command,SAVECONFIG,response: OK*00\r\n");
        Assert.That(found.Count, Is.EqualTo(1));
        Assert.That(Encoding.ASCII.GetString(found[0]), Does.StartWith("$command,SAVECONFIG"));
    }
}
