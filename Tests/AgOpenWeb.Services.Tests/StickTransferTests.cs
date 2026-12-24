// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Profile;
using AgOpenWeb.Services.Storage;
using static AgOpenWeb.Services.Storage.StickTransfer;

namespace AgOpenWeb.Services.Tests;

/// <summary>Fields, vehicles and tools from one screen to another on a USB stick (here: a folder).</summary>
[TestFixture]
public class StickTransferTests
{
    private const string Fields = StickTransfer.Fields; // (AgOpenWeb.Services.Fields is a namespace)
    private string _root = null!, _stick = null!;
    private static readonly DateTime Now = new(2026, 12, 24, 14, 5, 6);

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "aow-stick-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_stick = Path.Combine(_root, "stick"));
    }

    [TearDown]
    public void TearDown() { try { Directory.Delete(_root, true); } catch { } }

    private string At(string screen, params string[] rest) => Path.Combine(new[] { _root, screen }.Concat(rest).ToArray());
    private StickTransfer Screen(string name) => new(At(name, Fields), At(name, Vehicles), At(name, Tools), () => new[] { _stick });

    private void Fill(string screen, double wheelbase = 2.9)
    {
        var store = new ConfigurationStore();
        store.Vehicle.Wheelbase = wheelbase;
        store.Vehicle.Look = "fendt";
        foreach (var kind in Kinds) Directory.CreateDirectory(At(screen, kind));
        VehicleProfileJsonService.Save(At(screen, Vehicles), "Fendt 724", store);
        ToolProfileJsonService.Save(At(screen, Tools), "Plough", store);
        foreach (var suffix in VehicleProfileService.CompanionSuffixes) File.WriteAllText(At(screen, Vehicles, "Fendt 724" + suffix), screen + suffix);
        Write("a field", screen, Fields, "Home", "field.geojson");
        Write("a job", screen, Fields, "Home", "Jobs", "1", "job.json");
    }

    private void Write(string text, params string[] path)
    {
        string file = At(path[0], path[1..]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static readonly (string, string)[] All = { (Fields, "Home"), (Vehicles, "Fendt 724"), (Tools, "Plough") };

    private string Exported(string screen)
    {
        var r = Screen(screen).Export(_stick, All, Now);
        Assert.That((r.Problem, r.Done.Count), Is.EqualTo(((string?)null, 3)));
        return Screen(screen).Sources(_stick)[0].Id;
    }

    [Test]
    public void What_one_screen_has_the_other_gets_whole()
    {
        Fill("a");
        string source = Exported("a");
        Assert.That(source, Is.EqualTo(Path.Combine("AgOpenWeb", "export_2026-12-24_14-05-06")));
        var b = Screen("b");
        Assert.That(b.Sources(_stick)[0].Items.Select(i => (i.Kind, i.Name, i.Here)), Is.EqualTo(All.Select(i => (i.Item1, i.Item2, false))));

        var r = b.Import(_stick, source, All);

        Assert.That(r.Done, Is.EquivalentTo(new[] { "Home", "Fendt 724", "Plough" }));
        Assert.That((r.Here.Count, r.Bad.Count, r.Problem), Is.EqualTo((0, 0, (string?)null)));
        foreach (var file in Directory.EnumerateFiles(At("a"), "*", SearchOption.AllDirectories))
            Assert.That(File.ReadAllText(At("b", Path.GetRelativePath(At("a"), file))), Is.EqualTo(File.ReadAllText(file)), file);
        Assert.That(Directory.EnumerateFileSystemEntries(At("b")).Select(Path.GetFileName), Is.EquivalentTo(Kinds), "nothing half-done is left");
        Assert.That(b.Import(_stick, source, All).Here, Is.EquivalentTo(new[] { "Home", "Fendt 724", "Plough" }), "a second time it is there already");
    }

    [Test]
    public void Nothing_that_is_here_is_written_over()
    {
        Fill("a"); Fill("b", wheelbase: 3.3);
        File.WriteAllText(At("b", Fields, "Home", "field.geojson"), "worked on here");
        string source = Exported("a");

        var r = Screen("b").Import(_stick, source, All);

        Assert.That(r.Here, Is.EquivalentTo(new[] { "Home", "Plough" }));
        Assert.That(r.Done, Is.EqualTo(new[] { "Fendt 724 (2)" }));
        Assert.That(File.ReadAllText(At("b", Fields, "Home", "field.geojson")), Is.EqualTo("worked on here"));
        Assert.That(File.ReadAllText(At("b", Vehicles, "Fendt 724.AutoSteer.json")), Is.EqualTo("b.AutoSteer.json"));
        Assert.That(File.ReadAllText(At("b", Vehicles, "Fendt 724 (2).AutoSteer.json")), Is.EqualTo("a.AutoSteer.json"));
        var store = new ConfigurationStore();
        Assert.That(VehicleProfileJsonService.Load(At("b", Vehicles), "Fendt 724 (2)", store), Is.True);
        Assert.That((store.Vehicle.Wheelbase, store.Vehicle.Look), Is.EqualTo((2.9, "fendt")));
    }

    [Test]
    public void The_same_stick_loaded_twice_brings_nothing_new()
    {
        Fill("a"); Fill("b", wheelbase: 3.3);
        string source = Exported("a");
        var b = Screen("b");
        Assert.That(b.Import(_stick, source, All).Done, Is.EqualTo(new[] { "Fendt 724 (2)" }));

        Assert.That(b.Sources(_stick)[0].Items.All(i => i.Here), Is.True);
        Assert.That(b.Import(_stick, source, All).Done, Is.Empty, "it is here as (2)");
    }

    [Test]
    public void Only_other_AutoSteer_settings_are_other_settings_too()
    {
        Fill("a"); Fill("b");      // the vehicle's own file is the same
        Assert.That(Screen("b").Import(_stick, Exported("a"), All).Done, Is.EqualTo(new[] { "Fendt 724 (2)" }));
        Assert.That(File.ReadAllText(At("b", Vehicles, "Fendt 724 (2).AutoSteer.json")), Is.EqualTo("a.AutoSteer.json"));
    }

    [Test]
    public void What_the_stick_says_is_not_trusted()
    {
        Fill("a");
        string source = Exported("a");
        File.WriteAllText(Path.Combine(_stick, source, Vehicles, "Broken.json"), "{ \"formatVersion\": 2, \"vehicle\": ");
        File.WriteAllText(Path.Combine(_stick, source, Tools, "CON.json"), "{}");
        Write("secret", "outside", "secret.json");
        var b = Screen("b");

        var r = b.Import(_stick, source, new[] { (Vehicles, "Broken"), (Tools, "CON"), (Tools, "../../../outside/secret"), (Fields, "../../..") });

        Assert.That((r.Done.Count, string.Join(",", r.Bad)), Is.EqualTo((0, "Broken")));
        Assert.That(b.Import(_stick, Path.Combine("..", "outside"), All).Problem, Is.EqualTo("no-stick"));
        Assert.That(b.Sources(At("a")), Is.Empty, "not a stick");
        Assert.That(b.Export(At("a"), All, Now).Problem, Is.EqualTo("no-stick"));
        Assert.That(Directory.Exists(At("b", Vehicles)) && Directory.EnumerateFiles(At("b", Vehicles)).Any(), Is.False);
    }

    [Test]
    public void AgOpenGps_and_AgOpenOS_sticks_are_read_too()
    {
        const string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><configuration><userSettings><AgOpenGPS.Properties.Settings>{0}</AgOpenGPS.Properties.Settings></userSettings></configuration>";
        static string Set(string name, string value) => $"<setting name=\"{name}\" serializeAs=\"String\"><value>{value}</value></setting>";
        Write(string.Format(xml, Set("setVehicle_wheelbase", "3.1") + Set("setBrand_TBrand", "Valtra")), "stick", "AgOpenGPS", "VehicleProfiles", "Valtra T.XML");
        Write(string.Format(xml, Set("setVehicle_toolWidth", "6")), "stick", "AgOpenGPS", "ToolProfiles", "Drill.xml");
        Write("$FieldDir", "stick", "AgOpenGPS", Fields, "Old field", "Field.txt");
        Write("a field", "stick", "AgOpenOS", "auto", Fields, "Kept", "field.geojson");
        var b = Screen("b");

        Assert.That(b.Sources(_stick).Select(s => (s.Id, string.Join(",", s.Items.Select(i => i.Name)))),
            Is.EqualTo(new[] { (Path.Combine("AgOpenOS", "auto"), "Kept"), ("AgOpenGPS", "Old field,Valtra T,Drill") }));
        var r = b.Import(_stick, "AgOpenGPS", new[] { (Vehicles, "Valtra T"), (Fields, "Old field") });

        Assert.That((r.Done.Count, r.Bad.Count), Is.EqualTo((2, 0)));
        var store = new ConfigurationStore();
        Assert.That(VehicleProfileJsonService.Load(At("b", Vehicles), "Valtra T", store), Is.True);
        Assert.That((store.Vehicle.Wheelbase, store.Vehicle.Look), Is.EqualTo((3.1, "valtra")));
        Assert.That(File.Exists(At("b", Vehicles, "Valtra T.AutoSteer.json")), Is.True);
        Assert.That(File.Exists(At("stick", "AgOpenGPS", "VehicleProfiles", "Valtra T.XML")), Is.True, "the stick stays as it is");
        Assert.That(Directory.Exists(At("b", Tools)) && Directory.EnumerateFiles(At("b", Tools)).Any(), Is.False, "only what was asked for");
    }
}
