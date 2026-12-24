// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using AgOpenWeb.Services.Configurator;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Configurator;

// Receiver commands (the configurator) and corrections share the module's port 2233: a command must never land
// between two datagrams of one correction frame.
[TestFixture]
public class CorrectionCommandGateTests
{
    private double _now;
    private CorrectionCommandGate _gate;
    private List<string> _out;

    [SetUp]
    public void SetUp()
    {
        _now = 1000;
        _gate = new CorrectionCommandGate(() => _now);
        _out = new List<string>();
    }

    // an RTCM 3 frame: preamble, 10 bit length, payload, CRC (not checked by the gate)
    private static byte[] Frame(int payload)
    {
        var f = new byte[payload + 6];
        f[0] = 0xD3;
        f[1] = (byte)((payload >> 8) & 0x03);
        f[2] = (byte)payload;
        for (int i = 0; i < payload + 3; i++) f[3 + i] = (byte)(i * 7 + 1);
        return f;
    }

    private void Corrections(byte[] data, string name) => _gate.Corrections(data, d => _out.Add(name));

    private bool Command(string name) => _gate.Command(() => { _out.Add(name); return true; });

    [Test]
    public void BetweenFrames_TheCommandGoesAtOnce()
    {
        Corrections(Frame(100), "frame");
        Assert.That(Command("cmd"), Is.True);
        Assert.That(_out, Is.EqualTo(new[] { "frame", "cmd" }));
    }

    [Test]
    public void InsideASplitFrame_TheCommandWaitsForItsEnd()
    {
        byte[] f = Frame(600);
        Corrections(f.Take(256).ToArray(), "part1");
        Assert.That(_gate.BetweenFrames, Is.False);
        Assert.That(Command("cmd"), Is.True);   // taken: it goes later
        Assert.That(_out, Is.EqualTo(new[] { "part1" }));
        Corrections(f.Skip(256).Take(256).ToArray(), "part2");
        Assert.That(_out, Is.EqualTo(new[] { "part1", "part2" }));
        Corrections(f.Skip(512).ToArray(), "part3");
        Assert.That(_out, Is.EqualTo(new[] { "part1", "part2", "part3", "cmd" }));
        Assert.That(_gate.BetweenFrames, Is.True);
    }

    [Test]
    public void ADatagramEndingInsideTheNextFrame_HoldsTheCommand()
    {
        byte[] a = Frame(100), b = Frame(300);
        byte[] chunk = a.Concat(b.Take(50)).ToArray();
        Corrections(chunk, "chunk");
        Command("cmd");
        Assert.That(_out, Is.EqualTo(new[] { "chunk" }));
        Corrections(b.Skip(50).ToArray(), "rest");
        Assert.That(_out, Is.EqualTo(new[] { "chunk", "rest", "cmd" }));
    }

    [Test]
    public void CommandsKeepTheirOrder()
    {
        byte[] f = Frame(400);
        Corrections(f.Take(100).ToArray(), "part1");
        Command("cmd1");
        Command("cmd2");
        Corrections(f.Skip(100).ToArray(), "part2");
        Command("cmd3");
        Assert.That(_out, Is.EqualTo(new[] { "part1", "part2", "cmd1", "cmd2", "cmd3" }));
    }

    [Test]
    public void TheStreamStopsInsideAFrame_TheCommandGoesAfterAWhile()
    {
        Corrections(Frame(600).Take(256).ToArray(), "part1");
        Command("cmd");
        _now += CorrectionCommandGate.MaxHoldMs - 1;
        _gate.Poll();
        Assert.That(_out, Is.EqualTo(new[] { "part1" }));
        _now += 2;
        _gate.Poll();
        Assert.That(_out, Is.EqualTo(new[] { "part1", "cmd" }));
        Assert.That(Command("cmd2"), Is.True);
        Assert.That(_out.Last(), Is.EqualTo("cmd2"));
    }

    [Test]
    public void MaxHold_IsWellInsideTheConfiguratorsAnswerWait()
    {
        // the configurator waits 1500 ms for an answer, counted from the moment the command was taken
        Assert.That(CorrectionCommandGate.MaxHoldMs, Is.LessThanOrEqualTo(300));
    }

    [Test]
    public void Reset_TheStreamWasCut_HeldCommandsGoAtOnce()
    {
        Corrections(Frame(600).Take(256).ToArray(), "part1");
        Command("cmd");
        Assert.That(_out, Is.EqualTo(new[] { "part1" }));
        _gate.Reset();   // the queue with the rest of the frame was cleared
        Assert.That(_out, Is.EqualTo(new[] { "part1", "cmd" }));
        Assert.That(_gate.BetweenFrames, Is.True);
        Command("cmd2");
        Assert.That(_out.Last(), Is.EqualTo("cmd2"));
        _gate.Reset();   // nothing held: nothing happens
        Assert.That(_out.Count, Is.EqualTo(3));
    }

    [Test]
    public void NotRtcm_CommandsPass()
    {
        Corrections(System.Text.Encoding.ASCII.GetBytes("$GNGGA,1,2,3*00\r\n"), "text");
        Command("cmd");
        Assert.That(_out, Is.EqualTo(new[] { "text", "cmd" }));
    }

    [Test]
    public void APreambleWithReservedBitsSet_IsNoFrame()
    {
        Corrections(new byte[] { 0xD3, 0xFF, 0x10, 0x01 }, "noise");
        Command("cmd");
        Assert.That(_out, Is.EqualTo(new[] { "noise", "cmd" }));
    }
}
