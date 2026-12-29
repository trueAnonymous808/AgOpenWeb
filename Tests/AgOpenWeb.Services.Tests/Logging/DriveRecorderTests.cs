// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Logging;

/// <summary>The drive recorder: a file per session while moving, the oldest files going over the limit.</summary>
[TestFixture]
public class DriveRecorderTests
{
    private string _folder = null!;

    [SetUp]
    public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), "aow-drive-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
        else if (File.Exists(_folder)) File.Delete(_folder);
    }

    private static GpsCycleResult Fix(double t, double kmh, bool simulator = false) => new()
    {
        FixQuality = 4,
        Altitude = 212.5 + t / 100,
        Steer = new SteerSample { T = t, Easting = t, Northing = 2 * t, SpeedKmh = kmh, WheelsDeg = 1.5, PitchDeg = -0.8, MotorPwm = 87, Engaged = true, GoodData = true, Simulator = simulator },
    };

    private DriveRecorder Recorder(IGpsPipelineService pipeline)
    {
        var recorder = new DriveRecorder(new ConfigurationStore(), pipeline, NullLogger<DriveRecorder>.Instance) { Folder = _folder };
        recorder.Start();
        return recorder;
    }

    [Test]
    public void Fixes_on_the_move_are_written_in_the_columns_of_the_header()
    {
        var pipeline = Substitute.For<IGpsPipelineService>();
        using (Recorder(pipeline))
        {
            for (int i = 0; i < 100; i++) pipeline.CycleCompleted += Raise.Event<Action<GpsCycleResult>>(Fix(i * 0.1, i < 40 ? 0 : 8));
            pipeline.CycleCompleted += Raise.Event<Action<GpsCycleResult>>(Fix(10, 8, simulator: true));
        }
        string file = Directory.GetFiles(_folder, "*.csv").Single();
        var lines = File.ReadAllLines(file);
        Assert.That(lines, Has.Length.EqualTo(61), "the header and the 60 fixes driven, none of the simulator's");
        Assert.That(lines[0], Is.EqualTo(DriveRecorder.Header));
        var cells = lines[1].Split(';');
        Assert.That(cells, Has.Length.EqualTo(DriveRecorder.Header.Split(';').Length));
        Assert.That((cells[0], cells[2], cells[3], cells[11], cells[15], cells[16]), Is.EqualTo(("4.000", "8.000", "4", "1.50", "1", "Pure pursuit")));
        // the height from the first fix on: how far above the sea it is would tell where the field lies
        Assert.That((cells[^3], cells[^2], cells[^1], lines[^1].Split(';')[^3]), Is.EqualTo(("0.000", "-0.80", "87", "0.059")));
    }

    [Test]
    public void Standing_still_makes_no_file()
    {
        var pipeline = Substitute.For<IGpsPipelineService>();
        using (Recorder(pipeline)) pipeline.CycleCompleted += Raise.Event<Action<GpsCycleResult>>(Fix(0, 0));
        Assert.That(Directory.Exists(_folder), Is.False);
    }

    [Test]
    public void A_folder_that_cannot_be_written_harms_nothing()
    {
        File.WriteAllText(_folder, "a file where the folder should be");
        var pipeline = Substitute.For<IGpsPipelineService>();
        using (Recorder(pipeline))
            for (int i = 0; i < 20; i++) Assert.DoesNotThrow(() => pipeline.CycleCompleted += Raise.Event<Action<GpsCycleResult>>(Fix(i, 8)));
    }

    [Test]
    public void The_oldest_files_go_over_the_limit()
    {
        Directory.CreateDirectory(_folder);
        for (int i = 0; i < 4; i++)
        {
            string path = Path.Combine(_folder, i + ".csv");
            File.WriteAllText(path, new string('x', 100));
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
        }
        DriveRecorder.TrimFolder(_folder, 250);
        Assert.That(Directory.GetFiles(_folder).Select(Path.GetFileName), Is.EquivalentTo(new[] { "2.csv", "3.csv" }));
    }
}
