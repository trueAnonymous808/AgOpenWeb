// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Coverage;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// The worked area is saved in the background for as long as the disk takes, and a field may be closed meanwhile. What the
/// save was asked for is what lands on the disk: not the emptied grid, which deletes the job's tiles, and not the area of
/// the job opened after it.
/// </summary>
[TestFixture]
public class CoverageClearedWhileSavedTests
{
    private const string Job = "First job";
    private string _dir = null!;

    [SetUp]
    public void SetUp() => Directory.CreateDirectory(_dir = Path.Combine(Path.GetTempPath(), $"agopenweb_covclear_{Guid.NewGuid():N}"));

    [TearDown]
    public void TearDown() => Directory.Delete(_dir, recursive: true);

    private static CoverageMapService NewMap()
    {
        var map = new CoverageMapService(ConfigurationStore.Instance);
        map.SetFieldBounds(-400, 400, -400, 400);
        return map;
    }

    /// <summary>A strip 780 m long and 20 m wide about <paramref name="e"/>.</summary>
    private static void Paint(CoverageMapService map, double e)
    {
        map.StartMapping(0, new Vec2(e - 10, -390), new Vec2(e + 10, -390));
        for (int n = -380; n <= 390; n += 10) map.AddCoveragePoint(0, new Vec2(e - 10, n), new Vec2(e + 10, n));
        map.StopMapping(0);
    }

    private CoverageMapService OnDisk()
    {
        var map = NewMap();
        map.LoadFromFile(_dir, Job);
        return map;
    }

    /// <summary>How much of the strip about <paramref name="e"/> is there, 0 to 1.</summary>
    private static double Strip(CoverageMapService map, double e)
    {
        int covered = 0;
        for (double n = -385; n < 385; n += 1) if (map.IsPointCovered(e, n)) covered++;
        return covered / 770.0;
    }

    private static readonly int[] Strips = { -380, -300, -220, -140, -60, 20, 100, 180, 260, 340 };

    [Test]
    public void The_area_cleared_while_it_is_being_saved_lands_on_the_disk_whole()
    {
        var map = NewMap();
        foreach (int e in Strips) Paint(map, e);
        string tiles = Path.Combine(_dir, "jobs", Job, "coverage");

        var save = Task.Run(() => map.SaveToFile(_dir, Job));
        // the save has its hands full with the first tiles
        Assert.That(SpinWait.SpinUntil(() => Directory.Exists(tiles) && Directory.EnumerateFiles(tiles, "*", SearchOption.AllDirectories).Any(), 10_000), Is.True);
        map.ClearAll();
        Assert.That(map.IsPointCovered(20, 0), Is.False, "cleared for who looks at it now");
        Assert.That(save.Wait(60_000), Is.True);

        var saved = OnDisk();
        Assert.Multiple(() =>
        {
            foreach (int e in Strips) Assert.That(Strip(saved, e), Is.EqualTo(1), $"the strip at {e} m");
        });
    }

    [Test]
    public void A_save_that_runs_after_the_job_was_closed_does_not_write_the_next_one_over_it()
    {
        var map = NewMap();
        Paint(map, -200);
        map.SaveToFile(_dir, Job);
        int asked = map.TimesCleared; // the autosave asks, and waits for the save of the closing

        map.ClearAll();               // closed, and another job opened and worked in
        Paint(map, 300);
        map.SaveToFile(_dir, Job, asked);

        var saved = OnDisk();
        Assert.That(Strip(saved, -200), Is.EqualTo(1), "the first job's work");
        Assert.That(Strip(saved, 300), Is.Zero, "the next one's");
    }

    [Test]
    public void A_save_asked_for_the_area_still_in_memory_is_written()
    {
        var map = NewMap();
        Paint(map, -200);
        map.SaveToFile(_dir, Job, map.TimesCleared);

        Assert.That(Strip(OnDisk(), -200), Is.EqualTo(1));
    }
}
