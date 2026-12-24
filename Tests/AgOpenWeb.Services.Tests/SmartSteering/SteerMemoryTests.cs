// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Gps.Tdcp;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

/// <summary>What the steering learnt in its files, the implements' own values, and the receiver's binary data.</summary>
public class SteerMemoryTests
{
    private string _dir = null!;

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(_dir = Path.Combine(Path.GetTempPath(), "agow-memory-" + Guid.NewGuid().ToString("N")));

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, true);

    private static LocalPlane Plane() => new(new Wgs84(47, 19), new SharedFieldProperties());

    [Test]
    public void A_fields_places_are_saved_with_it_and_come_back()
    {
        var store = new ConfigurationStore();
        var memory = new SteerMemory();
        var pipeline = Substitute.For<IGpsPipelineService>();
        pipeline.Memory.Returns(memory);
        var keeper = new SteerMemoryKeeper(store, pipeline, Substitute.For<IUiTimerFactory>(), NullLogger<SteerMemoryKeeper>.Instance);
        string a = Path.Combine(_dir, "A"), b = Path.Combine(_dir, "B");
        Directory.CreateDirectory(a);
        Directory.CreateDirectory(b);
        (string?, LocalPlane?) open = (a, Plane());
        keeper.OpenField = () => open;
        keeper.Start();
        keeper.Look();
        for (int i = 0; i < 50; i++) memory.Field!.Learning.Learn(10, 20, 0, 0.1);
        keeper.Look();
        Assert.That(store.SmartSteering.FieldPlaces, Is.EqualTo(1));
        double learnt = memory.Field!.Learning.ShiftAt(10, 20, 0);

        open = (b, Plane());   // another field: the first is saved, the second knows nothing
        keeper.Look();
        keeper.Written();
        Assert.That(File.Exists(Path.Combine(a, SteerMemoryKeeper.FieldFileName)), Is.True);
        Assert.That(store.SmartSteering.FieldPlaces, Is.Zero);
        open = (a, Plane());
        keeper.Look();
        Assert.That(memory.Field!.Learning.ShiftAt(10, 20, 0), Is.EqualTo(learnt).Within(1e-4));

        store.SmartSteering.ForgetField();
        keeper.Look();
        Assert.That(memory.Field!.Learning.Count, Is.Zero);
        keeper.Written();
        Assert.That(File.ReadAllLines(Path.Combine(a, SteerMemoryKeeper.FieldFileName)).Length, Is.EqualTo(1));
        open = (null, null);
        keeper.Look();
        Assert.That(memory.Field, Is.Null);
    }

    [Test]
    public void The_implements_own_values_come_back_and_the_sensors_stay()
    {
        var store = new ConfigurationStore();
        store.AutoSteer.ProportionalGain = 40;
        store.AutoSteer.WasOffset = 100;
        store.ActiveToolProfileName = "Plough";
        ToolTunes.SetOn(store, true);
        Assert.That(ToolTunes.AfterLoad(store, "Plough"), Is.False);

        Assert.That(ToolTunes.AfterLoad(store, "Drill"), Is.True);   // new: it starts with the values in use
        Assert.That(store.AutoSteer.ProportionalGain, Is.EqualTo(40));
        store.AutoSteer.ProportionalGain = 60;
        store.AutoSteer.WasOffset = 150;   // the sensor set anew meanwhile
        Assert.That(ToolTunes.AfterLoad(store, "Plough"), Is.True);
        Assert.That((store.AutoSteer.ProportionalGain, store.AutoSteer.WasOffset), Is.EqualTo((40, 150)));
        ToolTunes.AfterLoad(store, "Drill");
        Assert.That(store.AutoSteer.ProportionalGain, Is.EqualTo(60));
        Assert.That(ToolTunes.Count(store.SmartSteering.ToolTunes), Is.EqualTo(2));

        ToolTunes.SetOn(store, false);
        Assert.That(ToolTunes.AfterLoad(store, "Plough"), Is.False);
        Assert.That(store.AutoSteer.ProportionalGain, Is.EqualTo(60));
    }

    [Test]
    public void Binary_frames_come_out_of_the_datagrams_and_the_sentences_go_on()
    {
        var stream = new RawGnssStream();
        byte[] sentence = Encoding.ASCII.GetBytes("$GNGGA,1,2,3*7A\r\n"), raw = Rtcm3Frames.WrapUbx(0x02, 0x15, new byte[3000]);
        Assert.That(stream.Take(sentence, out _, out _), Is.False);
        Assert.That(stream.Take(new byte[] { 0x80, 0x81, 0x7E, 0xFE, 1, 0, 0 }, out _, out _), Is.False);

        // a frame in two parts, sentences before and after it, a module's message between
        byte[] all = sentence.Concat(raw).Concat(sentence).ToArray();
        Assert.That(stream.Take(all[..2048], out var frames, out var lines), Is.True);
        Assert.That((frames.Count, lines.Length), Is.EqualTo((0, 1)));
        Assert.That(stream.Take(new byte[] { 0x80, 0x81, 0x7E, 0xFE, 1, 0, 0 }, out _, out _), Is.False);
        Assert.That(stream.Take(all[2048..], out frames, out lines), Is.True);
        Assert.That(frames.Single(), Is.EqualTo(raw));
        Assert.That(lines, Is.EqualTo(new[] { "$GNGGA,1,2,3*7A" }));
        Assert.That(stream.Take(sentence, out _, out _), Is.False);
    }
}
