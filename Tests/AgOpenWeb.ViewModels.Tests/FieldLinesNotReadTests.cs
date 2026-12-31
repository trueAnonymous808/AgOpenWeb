// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// A field whose lines and flags could not be read as it opened (its file held by another program, on Windows) was
/// open with none, and the close then saved none over them: every line of the field was gone from its file. Now
/// they are not saved over, the operator is told, and the next open has them again.
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class FieldLinesNotReadTests
{
    private string _dir = null!;
    private FieldService _fields = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _dir = Path.Combine(Path.GetTempPath(), "aow-linesnotread-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        GeoJsonFieldService.Save(new Field
        {
            Name = "F", DirectoryPath = _dir, Origin = new Position { Latitude = 52, Longitude = 5 },
        }, new[]
        {
            new Track
            {
                Name = "AB1", Type = TrackType.ABLine, IsVisible = true,
                Points = new() { new Vec3(0, -100, 0), new Vec3(0, 100, 0) },
            },
        });
        GeoJsonFieldService.SaveFlags(_dir, new[] { new Flag(new Wgs84(52, 5), new GeoCoord(2, 1), new GeoDir(0), FlagColor.Red, 1, "stone") });
        _fields = new FieldService();
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_dir, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    /// <summary>Held from before it was opened, the field opened with no origin and no boundary, and its close wrote the field
    /// back at 0, 0. Tried on the packed program, with a field of 6.9 ha.</summary>
    [Test]
    public async Task A_field_whose_file_is_held_is_not_opened_and_stays_as_it_is()
    {
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var told = new List<string>();
        vm.FailureReported += told.Add;
        var file = Path.Combine(_dir, "field.geojson");
        var before = File.ReadAllBytes(file);

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await vm.OpenFieldStartingNewJobAsync(_dir, "F", "Spraying", "");
        Assert.Multiple(() =>
        {
            Assert.That(vm.IsFieldOpen, Is.False);
            Assert.That(vm.State.Field.ActiveField, Is.Null);
            Assert.That(told, Has.Some.Contains("may be in use by another program"));
        });

        await vm.CloseFieldAsync();
        Assert.That(_fields.FlushWrites(TimeSpan.FromSeconds(10)), Is.True);
        Assert.That(File.ReadAllBytes(file), Is.EqualTo(before), "nothing was written");

        // Let go, it opens as ever.
        await vm.OpenFieldAsync(_dir, "F");
        Assert.Multiple(() =>
        {
            Assert.That(vm.IsFieldOpen, Is.True);
            Assert.That(vm.State.Field.OriginLatitude, Is.EqualTo(52));
            Assert.That(vm.SavedTracks.Select(t => t.Name), Is.EqualTo(new[] { "AB1" }));
        });
        await vm.CloseFieldAsync();
    }

    /// <summary>Damaged, with no copy of it and no field.origin beside it, it opened empty without a word where the field before it
    /// was (or at 0, 0), and its close wrote that place down.</summary>
    [Test]
    public async Task A_damaged_field_with_no_copy_is_not_opened_somewhere_else()
    {
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var told = new List<string>();
        vm.FailureReported += told.Add;
        foreach (var other in Directory.GetFiles(_dir)) File.Delete(other);
        File.WriteAllText(Path.Combine(_dir, "field.geojson"), "{\"type\":\"FeatureColl");

        for (int time = 1; time <= 2; time++)
        {
            told.Clear();
            await vm.OpenFieldAsync(_dir, "F");
            Assert.Multiple(() =>
            {
                Assert.That(vm.IsFieldOpen, Is.False, $"opened, time {time}");
                Assert.That(told, Has.Some.Contains("was damaged and there is no copy"), $"told, time {time}");
            });
            await vm.CloseFieldAsync();
            Assert.That(_fields.FlushWrites(TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(Directory.GetFiles(_dir).Select(Path.GetFileName), Has.One.Items.And.All.StartsWith("field.geojson.corrupt."), $"files, time {time}");
        }
    }

    /// <summary>An AgOpenGPS file beside it that cannot be taken over: the field itself is whole, and its origin was lost the
    /// same way.</summary>
    [Test]
    public async Task A_field_with_an_AgOpenGPS_file_that_cannot_be_read_beside_it_keeps_its_place()
    {
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var flags = Path.Combine(_dir, "Flags.txt");
        File.WriteAllText(flags, "$Flags\n1\n");

        using (new FileStream(flags, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await vm.OpenFieldAsync(_dir, "F");
        Assert.That(vm.IsFieldOpen, Is.True);
        await vm.CloseFieldAsync();

        Assert.That(GeoJsonFieldService.Load(_dir).field.Origin.Latitude, Is.EqualTo(52));
    }

    [Test]
    public async Task Lines_that_could_not_be_read_are_not_deleted_by_the_close()
    {
        var vm = new MainViewModelBuilder { FieldService = _fields }.Build();
        var told = new List<string>();
        vm.FailureReported += told.Add;

        // Another program takes the file once the field itself is read, before its lines are.
        FileStream? held = null;
        _fields.ActiveFieldChanged += (_, f) =>
        {
            if (f != null) held ??= new FileStream(Path.Combine(_dir, "field.geojson"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        };
        await vm.OpenFieldAsync(_dir, "F");
        held!.Dispose();

        Assert.That(vm.IsFieldOpen, Is.True);
        Assert.That(vm.SavedTracks, Is.Empty, "the test's own premise: the lines were not read");

        vm.PlaceFlagAtWorldPosition(5, 5);
        await vm.CloseFieldAsync();
        Assert.That(_fields.FlushWrites(TimeSpan.FromSeconds(10)), Is.True);
        Assert.Multiple(() =>
        {
            Assert.That(GeoJsonFieldService.LoadTracks(_dir).Select(t => t.Name), Is.EqualTo(new[] { "AB1" }), "the lines in the file");
            Assert.That(GeoJsonFieldService.LoadFlags(_dir).Select(f => Math.Round(f.Easting)), Is.EqualTo(new[] { 1.0 }), "the flags in the file");
            Assert.That(told, Has.Some.Contains("lines could not be read"));
            Assert.That(told, Has.Some.Contains("flags could not be read"));
        });

        // Opened again, they are there and are saved as ever.
        await vm.OpenFieldAsync(_dir, "F");
        Assert.That(vm.SavedTracks.Select(t => t.Name), Is.EqualTo(new[] { "AB1" }));
        vm.SavedTracks[0].Name = "AB2";
        await vm.CloseFieldAsync();
        _fields.FlushWrites(TimeSpan.FromSeconds(10));
        Assert.That(GeoJsonFieldService.LoadTracks(_dir).Select(t => t.Name), Is.EqualTo(new[] { "AB2" }));
    }
}
