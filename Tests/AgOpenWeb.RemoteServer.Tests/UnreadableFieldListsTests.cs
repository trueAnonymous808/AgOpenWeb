// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Track;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The page's lists read every field's file. One field that could not be read, held by another program or damaged with no copy,
/// ended the link of every page as it connected: it came back and lost it again every 1.5 s, with no control. A held file did it
/// for as long as it was held, a damaged one for good. Found on the packed program with a held file.
/// </summary>
[TestFixture]
public class UnreadableFieldListsTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "aow-unreadable-" + Guid.NewGuid().ToString("N"));
        foreach (var name in new[] { "Bad", "Good" })
        {
            var dir = Path.Combine(_root, name);
            Directory.CreateDirectory(dir);
            GeoJsonFieldService.Save(new Field { Name = name, DirectoryPath = dir, Origin = new Position { Latitude = 52, Longitude = 5 } },
                new[] { new Track { Name = "AB1", Type = TrackType.ABLine, Points = new() { new Vec3(0, -100, 0), new Vec3(0, 100, 0) } } });
        }
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private SceneProjector Projector(IJobService jobs)
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = _root });
        var state = new ApplicationState();
        state.Vehicle.Latitude = 52;
        state.Vehicle.Longitude = 5;
        var config = new ConfigurationStore();
        var persistent = Substitute.For<IPersistentStateService>();
        persistent.State.Returns(new PersistentAppState());
        return new SceneProjector(state, Substitute.For<ISectionControlService>(),
            Substitute.For<IToolPositionService>(), config, Substitute.For<ICoverageMapService>(),
            jobs, Substitute.For<IConfigurationService>(), Substitute.For<IAutoSteerService>(),
            new AgOpenWeb.Services.AutoSteer.SmartWasCalibrationService(Substitute.For<IAutoSteerService>(), config), Substitute.For<IUdpCommunicationService>(),
            Substitute.For<INtripProfileService>(), new FieldService(), settings,
            Substitute.For<IVehicleProfileService>(), persistent);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void A_field_that_cannot_be_read_is_left_out_of_the_lists(bool held)
    {
        var projector = Projector(new JobService(() => _root));
        var file = Path.Combine(_root, "Bad", "field.geojson");
        using var hold = held ? new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null;
        if (!held)
        {
            File.WriteAllText(file, "{\"type\":\"FeatureColl");
            File.Delete(file + ".bak");
        }

        Assert.Multiple(() =>
        {
            Assert.That(projector.BuildFieldTools().ImportFields, Is.EqualTo(new[] { "Good" }), "fields to take lines from");
            Assert.That(projector.BuildFieldOps().Fields.Select(f => f.Name), Is.EquivalentTo(new[] { "Good", "Bad" }), "fields to open");
            Assert.That(projector.BuildAgShare().LocalFields.Select(f => f.Name), Is.EqualTo(new[] { "Good" }), "fields to send");
        });
    }

    [Test]
    public void A_list_that_cannot_be_made_does_not_end_the_link_of_a_page_that_connects()
    {
        var jobs = Substitute.For<IJobService>();
        jobs.ListAllJobs().Returns(_ => throw new IOException("held"));
        var authority = new ControlAuthority();
        var hub = new WebSocketHub(authority);
        var log = new List<string>();
        hub.Log = log.Add;
        var coverage = Substitute.For<ICoverageMapService>();
        _ = new MapBroadcaster(hub, Projector(jobs), coverage, new CoverageProjector(coverage), authority);

        IReadOnlyList<byte[]>? seed = null;
        Assert.DoesNotThrow(() => seed = hub.SeedProvider!());
        Assert.Multiple(() =>
        {
            Assert.That(seed!.Select(f => f[0]), Has.None.EqualTo(WireCodec.FieldOps).And.Some.EqualTo(WireCodec.FieldTools).And.Some.EqualTo(WireCodec.ControlState));
            Assert.That(log, Has.Some.Contains("held"));
        });
    }
}
