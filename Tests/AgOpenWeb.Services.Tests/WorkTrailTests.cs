// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>The way the implement went (WorkTrail): few pairs on a straight pass, close to the line in a bend, kept with the job.</summary>
[TestFixture, NonParallelizable]
public class WorkTrailTests
{
    private string _job = null!;
    private ConfigurationStore _store = null!;

    [SetUp]
    public void SetUp()
    {
        _job = Path.Combine(Path.GetTempPath(), $"agopenweb_trail_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_job);
        _store = new ConfigurationStore();
        ConfigurationStore.SetInstance(_store);
        _store.NumSections = 2;
        _store.Tool.SetSectionWidth(0, 300);
        _store.Tool.SetSectionWidth(1, 300);
    }

    [TearDown]
    public void TearDown() { if (Directory.Exists(_job)) Directory.Delete(_job, true); }

    private static List<(float Left, float[] Pairs)> Read(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes));
        var all = new List<(float, float[])>();
        for (int n = r.ReadInt32(); n > 0; n--)
        {
            float left = r.ReadSingle();
            var pairs = new float[r.ReadInt32() * 4];
            for (int i = 0; i < pairs.Length; i++) pairs[i] = r.ReadSingle();
            all.Add((left, pairs));
        }
        Assert.That(r.BaseStream.Position, Is.EqualTo(bytes.Length));
        return all;
    }

    // Two sections of 3 m, driven north for 100 m and then round a quarter of a circle of 12 m to the right.
    private static void Drive(CoverageMapService map, Func<double, bool> second)
    {
        bool on = false;
        for (double s = 0; s < 100 + 12 * Math.PI / 2; s += 0.2)
        {
            double a = Math.Max(0, s - 100) / 12, e = 12 - 12 * Math.Cos(a), n = Math.Min(s, 100) + 12 * Math.Sin(a);
            Vec2 At(double x) => new(e + x * Math.Cos(a), n - x * Math.Sin(a));
            if (s == 0) map.StartMapping(0, At(-3), At(0));
            else map.AddCoveragePoint(0, At(-3), At(0));
            if (second(s) != on)
            {
                on = !on;
                if (on) map.StartMapping(1, At(0), At(3)); else map.StopMapping(1);
            }
            else if (on) map.AddCoveragePoint(1, At(0), At(3));
            map.FlushCoverageUpdate();
        }
        map.StopMapping(0);
        map.StopMapping(1);
        map.FlushCoverageUpdate();
    }

    [Test]
    public void A_pass_is_one_strip_that_keeps_to_the_way_driven()
    {
        var map = new CoverageMapService(_store);
        map.SetFieldBounds(-100, 100, -100, 200);
        Drive(map, _ => true);
        var strips = Read(map.GetWorkTrail(0)).Where(s => s.Pairs.Length > 8).ToList();
        Assert.That(strips, Has.Count.EqualTo(1), "both sections side by side are one strip");
        var (left, p) = strips[0];
        Assert.That(left, Is.EqualTo(-3).Within(1e-4));
        Assert.That(p.Length / 4, Is.InRange(8, 60), "few pairs");
        // The middle of each piece lies on the way driven: the straight line, then the circle about (12, 100).
        for (int i = 0; i + 7 < p.Length; i += 4)
        {
            double e = (p[i] + p[i + 2] + p[i + 4] + p[i + 6]) / 4, n = (p[i + 1] + p[i + 3] + p[i + 5] + p[i + 7]) / 4;
            double off = n < 100 ? Math.Abs(e) : Math.Abs(Math.Sqrt((e - 12) * (e - 12) + (n - 100) * (n - 100)) - 12);
            Assert.That(off, Is.LessThan(0.1), $"piece {i / 4} at {e:F1}, {n:F1}");
        }
        Assert.That(p[^4], Is.EqualTo(12).Within(0.4), "up to the end");
    }

    [Test]
    public void Sections_that_switch_are_strips_of_their_own_in_their_place()
    {
        var map = new CoverageMapService(_store);
        map.SetFieldBounds(-100, 100, -100, 200);
        Drive(map, s => s is > 20 and < 60);
        var strips = Read(map.GetWorkTrail(0)).Where(s => s.Pairs.Length >= 8).ToList();
        double Width((float Left, float[] P) s) => Math.Sqrt(Math.Pow(s.P[2] - s.P[0], 2) + Math.Pow(s.P[3] - s.P[1], 2));
        Assert.That(strips.Select(s => Math.Round(Width(s))), Is.EqualTo(new[] { 3.0, 6.0, 3.0 }));
        foreach (var s in strips) Assert.That(s.Left, Is.EqualTo(-3).Within(1e-4));
    }

    /// <summary>The direction markers: 15 m into a strip, then every 60 m, in its middle, along the way it was driven, as wide as it is.</summary>
    [Test]
    public void The_direction_markers_stand_along_the_way_driven_and_come_back_with_the_job()
    {
        var map = new CoverageMapService(_store);
        map.SetFieldBounds(-100, 100, -100, 200);
        Drive(map, _ => true);
        var marks = map.GetDirectionMarks();
        Assert.That(marks, Is.EqualTo(new[] { 0f, 15, 0, 6, 0, 75, 0, 6 }).Within(0.3f), "north, on the line, 6 m wide");
        map.SaveToFile(_job);

        var again = new CoverageMapService(_store);
        again.SetFieldBounds(-100, 100, -100, 200);
        again.LoadFromFile(_job);
        Assert.That(again.GetDirectionMarks(), Is.EqualTo(marks).Within(0.01f));

        map.ClearAll();
        Assert.That(map.GetDirectionMarks(), Is.Empty);
    }

    [Test]
    public void In_a_bend_a_direction_marker_points_the_way_it_goes_there()
    {
        var map = new CoverageMapService(_store);
        map.SetFieldBounds(-100, 100, -100, 200);
        for (double a = 0; a < 3; a += 0.005)   // round a circle of 40 m about (40, 0), 120 m
        {
            Vec2 At(double x) => new(40 - (40 - x) * Math.Cos(a), (40 - x) * Math.Sin(a));
            if (a == 0) map.StartMapping(0, At(-3), At(0)); else map.AddCoveragePoint(0, At(-3), At(0));
            map.FlushCoverageUpdate();
        }
        map.StopMapping(0);
        map.FlushCoverageUpdate();
        var marks = map.GetDirectionMarks();
        Assert.That(marks.Length, Is.EqualTo(2 * 4));
        for (int i = 0; i < 8; i += 4)
        {
            double a = Math.Atan2(marks[i + 1], 40 - marks[i]), off = Math.Sqrt(Math.Pow(marks[i] - 40, 2) + Math.Pow(marks[i + 1], 2));
            Assert.That(a * 41.5, Is.EqualTo(15 + 15 * i).Within(0.5), "so far along the strip's middle");
            Assert.That(off, Is.EqualTo(41.5).Within(0.1), "in the strip's middle");
            Assert.That(marks[i + 2], Is.EqualTo(a).Within(0.05), "along the way");
            Assert.That(marks[i + 3], Is.EqualTo(3).Within(0.05), "its width");
        }
    }

    [Test]
    public void It_is_there_again_when_the_job_is_opened_and_gone_with_the_coverage()
    {
        var map = new CoverageMapService(_store);
        map.SetFieldBounds(-100, 100, -100, 200);
        Drive(map, _ => true);
        var before = map.GetWorkTrail(0);
        map.SaveToFile(_job);

        var again = new CoverageMapService(_store);
        again.SetFieldBounds(-100, 100, -100, 200);
        again.LoadFromFile(_job);
        Assert.That(again.GetWorkTrail(0), Is.EqualTo(before));

        // A damaged file costs the rows' direction, never the coverage.
        string file = Path.Combine(_job, "coverage", "work-trail.bin");
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..50]);
        again.LoadFromFile(_job);
        Assert.That(Read(again.GetWorkTrail(0)), Is.Empty);
        Assert.That(again.GetTotalCellCount(), Is.GreaterThan(1000));

        map.ClearAll();
        Assert.That(Read(map.GetWorkTrail(0)), Is.Empty);
    }
}
