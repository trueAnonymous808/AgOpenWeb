// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Reflection.Emit;
using System.Xml.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services;
using AgOpenWeb.Services.GeoJson;
using NSubstitute;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// Closing a field exports it as ISO-XML (AgOpenGPS ExportFieldAs_ISOXMLv4, #110) with its
/// boundary and its tracks. The export is a close step that reads the field's tracks, and the
/// field session drops the tracks with the field (Plans/Completed/MAINVIEWMODEL_REFACTOR_PLAN.md, item 6):
/// it must run before they go. The characterization of the field's files leaves the export out
/// (it is written in the background), so it is held here. The file names the program that wrote it with the app's
/// version, not the view models' 1.0.0 (#1217).
/// </summary>
[TestFixture]
[NonParallelizable] // ConfigurationStore is a singleton
public class CloseFieldIsoXmlExportTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        ConfigurationStore.SetInstance(new ConfigurationStore());
        _root = Path.Combine(Path.GetTempPath(), "aow-isoxml-close-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_root, true); } catch { }
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    [Test]
    public async Task The_export_on_close_has_the_fields_tracks()
    {
        var xml = await ExportOnClose();

        Assert.Multiple(() =>
        {
            Assert.That(xml, Does.Contain("Line West"), "the AB line is missing from the export");
            Assert.That(xml, Does.Contain("Curve East"), "the curve is missing from the export");
        });
    }

    [Test]
    public async Task The_export_names_the_apps_version_in_32_characters()
    {
        // A stand-in for the Android head, loaded as the app has its head loaded: its whole commit, as the .NET build
        // writes it on Android and iOS.
        var head = Head("AgOpenWeb.Android", "26.8.1+6a1810de44ede0119fded21dc3145b537006dc72");

        var xml = await ExportOnClose();
        GC.KeepAlive(head);

        var version = XDocument.Parse(xml).Root!.Attribute("ManagementSoftwareVersion")?.Value;
        Assert.Multiple(() =>
        {
            Assert.That(version, Is.EqualTo("26.8.1+6a1810d"), "the app's version and its commit as About shows it");
            Assert.That(version!.Length, Is.LessThanOrEqualTo(32), "ISO 11783-10 holds it to 32 characters");
        });
    }

    [Test]
    public async Task A_field_deleted_right_after_it_is_closed_stays_deleted()
    {
        for (int i = 0; i < 5; i++)
        {
            var (fields, dir) = await Closed();
            fields.DeleteField(dir);
            await Task.Delay(100);
            Assert.That(Directory.Exists(dir), Is.False);
        }
    }

    /// <summary>Opens a field with an AB line and a curve, closes it, and gives the TASKDATA.XML the close wrote.</summary>
    private async Task<string> ExportOnClose()
    {
        var (fields, dir) = await Closed();
        Assert.That(fields.FlushWrites(TimeSpan.FromSeconds(10)), Is.True);
        var file = Path.Combine(dir, "zISOXML", "v4", "TASKDATA.XML");
        Assert.That(file, Does.Exist, "no ISO-XML export on close");
        return File.ReadAllText(file);
    }

    private async Task<(FieldService Fields, string Dir)> Closed()
    {
        var dir = Path.Combine(_root, "Export");
        Directory.CreateDirectory(dir);
        var outer = new BoundaryPolygon();
        foreach (var (e, n) in new[] { (-50.0, -50.0), (50.0, -50.0), (50.0, 50.0), (-50.0, 50.0) })
            outer.Points.Add(new BoundaryPoint(e, n, 0));
        outer.UpdateBounds();
        GeoJsonFieldService.Save(new Field
        {
            Name = "Export", DirectoryPath = dir, Origin = new Position { Latitude = 47.61, Longitude = 8.41 },
            Boundary = new Boundary { OuterBoundary = outer },
        }, new[]
        {
            Track.FromABLine("Line West", new Vec3(-20, -40, 0), new Vec3(-20, 40, 0)),
            Track.FromCurve("Curve East", Enumerable.Range(0, 81).Select(i => new Vec3(20 + 2 * Math.Sin(i / 10.0), -40 + i, 0)).ToList()),
        });

        var b = new MainViewModelBuilder { FieldService = new FieldService() };
        b.SettingsService.Settings.Returns(new AppSettings { FieldsDirectory = _root });
        var vm = b.Build();
        await vm.OpenFieldAsync(dir, "Export");
        Assume.That(vm.SavedTracks, Has.Count.EqualTo(2), "the field's tracks were not loaded");

        await vm.CloseFieldAsync();
        return ((FieldService)b.FieldService, dir);
    }

    /// <summary>An assembly named <paramref name="name"/> carrying <paramref name="informationalVersion"/>, loaded in
    /// this process as the app's head is in the app's.</summary>
    private static Assembly Head(string name, string informationalVersion)
    {
        var attribute = new CustomAttributeBuilder(
            typeof(AssemblyInformationalVersionAttribute).GetConstructor(new[] { typeof(string) })!,
            new object[] { informationalVersion });
        return AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.RunAndCollect, new[] { attribute });
    }
}
