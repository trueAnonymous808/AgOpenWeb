// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.IO;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace AgOpenWeb.Services.Tests;

/// <summary>
/// Phase 6 of #346: Rename / Delete on the profile services and the
/// active-profile policy applied in ConfigurationService.
/// </summary>
[TestFixture]
[NonParallelizable]
public class ProfileRenameDeleteTests
{
    private string _tempRoot = null!;
    private string _vehiclesDir = null!;
    private string _toolsDir = null!;
    private TestVehicleProfileService _vehicleService = null!;
    private TestToolProfileService _toolService = null!;
    private ISettingsService _settingsService = null!;
    private AppSettings _settings = null!;
    private ConfigurationService _configService = null!;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "AgOpenWeb-RenameDelete-" + Guid.NewGuid().ToString("N"));
        _vehiclesDir = Path.Combine(_tempRoot, "Vehicles");
        _toolsDir = Path.Combine(_tempRoot, "Tools");
        Directory.CreateDirectory(_vehiclesDir);
        Directory.CreateDirectory(_toolsDir);

        _vehicleService = new TestVehicleProfileService(_vehiclesDir);
        _toolService = new TestToolProfileService(_toolsDir);

        _settings = new AppSettings();
        _settingsService = Substitute.For<ISettingsService>();
        _settingsService.Settings.Returns(_settings);

        _configService = new ConfigurationService(_vehicleService, _toolService, _settingsService, ConfigurationStore.Instance);
        ConfigurationStore.SetInstance(new ConfigurationStore());
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(_tempRoot, recursive: true); } catch { }
    }

    /// <summary>"New From Defaults" after a damaged vehicle put the whole tool back to the defaults as well, and wrote a
    /// default tool over the one that has the vehicle's name.</summary>
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(true, true)]
    public void Only_the_damaged_profile_goes_back_to_the_defaults(bool vehicleDamaged, bool toolDamaged)
    {
        var config = new ConfigurationService(_vehicleService, _toolService, _settingsService, ConfigurationStore.Instance);
        var store = config.Store;
        double defaultWheelbase = 2.5, defaultHitch = new ToolConfig().TrailingHitchLength;
        store.Tool.TrailingHitchLength = 7.5;
        _toolService.Save("Deere", store);           // another tool, by the vehicle's name
        store.Vehicle.Wheelbase = 3.3;
        store.Tool.TrailingHitchLength = 4.4;
        config.SaveProfilesAs("Deere", "Drill");
        config.SaveProfilesAs("Deere", "Drill");     // (there is a copy of each)
        if (vehicleDamaged) File.WriteAllText(Path.Combine(_vehiclesDir, "Deere.json"), "{ \"half");
        if (toolDamaged) File.WriteAllText(Path.Combine(_toolsDir, "Drill.json"), "{ \"half");
        Assert.That(config.LoadProfiles("Deere", "Drill"), Is.True);
        Assert.That(config.LastRecovery?.Damaged.Count(), Is.EqualTo((vehicleDamaged ? 1 : 0) + (toolDamaged ? 1 : 0)));

        config.ResetDamagedToDefaults(config.LastRecovery!);

        for (int time = 0; time < 2; time++, config.LoadProfiles("Deere", "Drill"))
            Assert.Multiple(() =>
            {
                Assert.That(store.Vehicle.Wheelbase, Is.EqualTo(vehicleDamaged ? defaultWheelbase : 3.3), "vehicle");
                Assert.That(store.Tool.TrailingHitchLength, Is.EqualTo(toolDamaged ? defaultHitch : 4.4), "tool");
                Assert.That(store.ActiveVehicleProfileName, Is.EqualTo("Deere"));
                Assert.That(store.ActiveToolProfileName, Is.EqualTo("Drill"));
                Assert.That(config.LastRecovery, Is.Null);
            });
        config.LoadProfiles("Deere", "Deere");
        Assert.That(store.Tool.TrailingHitchLength, Is.EqualTo(7.5), "the other tool");
    }

    // ── Vehicle service direct tests ───────────────────────────────────

    [Test]
    public void Rename_RoundTrips()
    {
        WriteVehicleFile("Old");
        Assert.That(_vehicleService.Rename("Old", "New"), Is.True);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "Old.json")), Is.False);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "New.json")), Is.True);
    }

    [Test]
    public void Rename_CaseOnlyAllowed()
    {
        WriteVehicleFile("MyTractor");
        Assert.That(_vehicleService.Rename("MyTractor", "mytractor"), Is.True);
        // On case-insensitive filesystems both names refer to the same
        // file; assert the *content* survived (the file exists).
        var path = Directory.GetFiles(_vehiclesDir, "*.json")[0];
        Assert.That(File.Exists(path), Is.True);
    }

    [Test]
    public void Rename_CollisionBlocked()
    {
        WriteVehicleFile("A");
        WriteVehicleFile("B");
        Assert.That(_vehicleService.Rename("A", "B"), Is.False);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "A.json")), Is.True,
            "Source must be preserved when target exists");
    }

    [Test]
    public void Rename_MissingSourceReturnsFalse()
    {
        Assert.That(_vehicleService.Rename("DoesNotExist", "Whatever"), Is.False);
    }

    [Test]
    public void Delete_FileGoneAndReturnsTrue()
    {
        WriteVehicleFile("ToDelete");
        Assert.That(_vehicleService.Delete("ToDelete"), Is.True);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "ToDelete.json")), Is.False);
    }

    [Test]
    public void Delete_MissingFileReturnsFalse()
    {
        Assert.That(_vehicleService.Delete("DoesNotExist"), Is.False);
    }

    // ── Tool service mirrors the vehicle service ───────────────────────

    [Test]
    public void Tool_Rename_RoundTrips()
    {
        WriteToolFile("Old");
        Assert.That(_toolService.Rename("Old", "New"), Is.True);
        Assert.That(File.Exists(Path.Combine(_toolsDir, "New.json")), Is.True);
    }

    [Test]
    public void Tool_Delete_FileGone()
    {
        WriteToolFile("ToDelete");
        Assert.That(_toolService.Delete("ToDelete"), Is.True);
        Assert.That(File.Exists(Path.Combine(_toolsDir, "ToDelete.json")), Is.False);
    }

    private string[] Named(string name) => new[] { _vehiclesDir, _toolsDir }.SelectMany(d => Directory.GetFiles(d, name + "*")).ToArray();

    private void SaveTwice(string name, double wheelbase)
    {
        ConfigurationStore.Instance.Vehicle.Wheelbase = wheelbase;
        _configService.SaveProfiles(name, name);
        _configService.SaveProfiles(name, name);
        Assert.That(Named(name).Count(f => f.EndsWith(".bak")), Is.GreaterThanOrEqualTo(3), "vehicle, its AutoSteer and tool each keep one");
    }

    [Test]
    public void ADeletedMachinesBackups_GoWithIt()
    {
        SaveTwice("Blue", 3.1);
        Assert.That(_vehicleService.Delete("Blue") && _toolService.Delete("Blue"), Is.True);
        Assert.That(Named("Blue"), Is.Empty);
        SaveTwice("Red", 3.2);
        Assert.That(_configService.DeleteProfile("Red"), Is.True);
        Assert.That(Named("Red"), Is.Empty);
    }

    [Test]
    public void ARenamedMachinesBackups_GoAlong()
    {
        SaveTwice("Blue", 3.1);
        Assert.That(_vehicleService.Rename("Blue", "Green") && _toolService.Rename("Blue", "Green"), Is.True);
        Assert.That(Named("Blue"), Is.Empty);
        Assert.That(Named("Green").Count(f => f.EndsWith(".bak")), Is.GreaterThanOrEqualTo(3));
    }

    [Test]
    public void ABackupLeftByADeletedMachine_IsNeverTheNewOnes()
    {
        SaveTwice("Blue", 3.1);
        File.Delete(Path.Combine(_vehiclesDir, "Blue.json"));      // as a version before this one deleted it
        ConfigurationStore.Instance.Vehicle.Wheelbase = 2.2;
        _configService.SaveProfiles("Blue", "Blue");
        File.WriteAllText(Path.Combine(_vehiclesDir, "Blue.json"), "{ cut");
        _configService.LoadProfiles("Blue", "Blue");
        Assert.That(ConfigurationStore.Instance.Vehicle.Wheelbase, Is.EqualTo(2.2));
    }

    // The AutoSteer settings and what the steering learnt are files beside the vehicle's: they were left under the old name.
    [Test]
    public void Vehicle_Rename_TakesItsAutoSteerSettingsAlong_AndDeleteLeavesNothing()
    {
        WriteVehicleFile("Old");
        foreach (var suffix in VehicleProfileService.CompanionSuffixes)
            File.WriteAllText(Path.Combine(_vehiclesDir, "Old" + suffix), "mine");
        File.WriteAllText(Path.Combine(_vehiclesDir, "New.AutoSteer.json"), "of a vehicle deleted before");

        Assert.That(_vehicleService.Rename("Old", "New"), Is.True);
        foreach (var suffix in VehicleProfileService.CompanionSuffixes)
        {
            Assert.That(File.ReadAllText(Path.Combine(_vehiclesDir, "New" + suffix)), Is.EqualTo("mine"));
            Assert.That(File.Exists(Path.Combine(_vehiclesDir, "Old" + suffix)), Is.False);
        }

        Assert.That(_vehicleService.Delete("New"), Is.True);
        Assert.That(Directory.GetFiles(_vehiclesDir, "New*"), Is.Empty);
    }

    // ── ConfigurationService policy: active profile ────────────────────

    [Test]
    public void DeleteVehicleProfile_BlockedWhenActive()
    {
        WriteVehicleFile("ActiveOne");
        _configService.Store.ActiveVehicleProfileName = "ActiveOne";

        Assert.That(_configService.DeleteVehicleProfile("ActiveOne"), Is.False);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "ActiveOne.json")), Is.True);
    }

    [Test]
    public void DeleteVehicleProfile_AllowedWhenNotActive()
    {
        WriteVehicleFile("ActiveOne");
        WriteVehicleFile("OtherOne");
        _configService.Store.ActiveVehicleProfileName = "ActiveOne";

        Assert.That(_configService.DeleteVehicleProfile("OtherOne"), Is.True);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "OtherOne.json")), Is.False);
    }

    [Test]
    public void DeleteToolProfile_BlockedWhenActive()
    {
        WriteToolFile("ActiveTool");
        _configService.Store.ActiveToolProfileName = "ActiveTool";

        Assert.That(_configService.DeleteToolProfile("ActiveTool"), Is.False);
        Assert.That(File.Exists(Path.Combine(_toolsDir, "ActiveTool.json")), Is.True);
    }

    [Test]
    public void RenameVehicleProfile_UpdatesActivePointerWhenActive()
    {
        WriteVehicleFile("OldName");
        _configService.Store.ActiveVehicleProfileName = "OldName";
        _settings.LastUsedVehicleProfile = "OldName";

        Assert.That(_configService.RenameVehicleProfile("OldName", "NewName"), Is.True);
        Assert.That(_configService.Store.ActiveVehicleProfileName, Is.EqualTo("NewName"));
        Assert.That(_settings.LastUsedVehicleProfile, Is.EqualTo("NewName"),
            "LastUsedVehicleProfile must follow the rename of the active profile");
    }

    [Test]
    public void RenameVehicleProfile_LeavesActiveAloneWhenRenamingNonActive()
    {
        WriteVehicleFile("Other");
        _configService.Store.ActiveVehicleProfileName = "Active";
        _settings.LastUsedVehicleProfile = "Active";

        Assert.That(_configService.RenameVehicleProfile("Other", "Renamed"), Is.True);
        Assert.That(_configService.Store.ActiveVehicleProfileName, Is.EqualTo("Active"));
        Assert.That(_settings.LastUsedVehicleProfile, Is.EqualTo("Active"));
    }

    [Test]
    public void RenameVehicleProfile_TakesItsAutoSteerSettingsWithIt()
    {
        // The AutoSteer file stayed under the old name, and the renamed vehicle loaded the
        // defaults: gains, Minimum To Move, the WAS zero and counts per degree.
        var store = _configService.Store;
        store.ActiveVehicleProfileName = "Tractor";
        store.AutoSteer.ProportionalGain = 77;
        store.AutoSteer.MinPwm = 31;
        store.AutoSteer.WasOffset = 321;
        store.AutoSteer.CountsPerDegree = 98.5;
        _configService.SaveProfiles("Tractor", "Tool");

        Assert.That(_configService.RenameVehicleProfile("Tractor", "Puma 7"), Is.True);
        store.AutoSteer.ResetToDefaults();
        Assert.That(_configService.LoadProfiles("Puma 7", "Tool"), Is.True);

        Assert.That((store.AutoSteer.ProportionalGain, store.AutoSteer.MinPwm, store.AutoSteer.WasOffset, store.AutoSteer.CountsPerDegree),
            Is.EqualTo((77, 31, 321, 98.5)));
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "Tractor.AutoSteer.json")), Is.False, "moved, not copied");
    }

    [Test]
    public void RenameVehicleProfile_OntoADeletedVehiclesName_DoesNotTakeItsAutoSteerSettings()
    {
        // A deleted vehicle's AutoSteer file goes with it; one left by an earlier version is put back here.
        var store = _configService.Store;
        store.ActiveVehicleProfileName = "Old Puma";
        store.AutoSteer.WasOffset = 999;
        _configService.SaveProfiles("Old Puma", "Tool");
        store.ActiveVehicleProfileName = "Tractor";
        store.AutoSteer.ResetToDefaults();
        _configService.SaveProfiles("Tractor", "Tool");
        Assert.That(_configService.DeleteVehicleProfile("Old Puma"), Is.True);
        Assert.That(File.Exists(Path.Combine(_vehiclesDir, "Old Puma.AutoSteer.json")), Is.False, "deleted with it");
        File.Copy(Path.Combine(_vehiclesDir, "Tractor.AutoSteer.json"), Path.Combine(_vehiclesDir, "Old Puma.AutoSteer.json"));

        // The renamed vehicle's own file takes the place of the stray one.
        store.AutoSteer.WasOffset = 12;
        _configService.SaveProfiles("Tractor", "Tool");
        Assert.That(_configService.RenameVehicleProfile("Tractor", "Old Puma"), Is.True);
        store.AutoSteer.ResetToDefaults();
        Assert.That(_configService.LoadProfiles("Old Puma", "Tool"), Is.True);
        Assert.That(store.AutoSteer.WasOffset, Is.EqualTo(12));

        // A vehicle with no AutoSteer file of its own loads the defaults after the rename, as before it.
        store.ActiveVehicleProfileName = "Spare";
        _configService.SaveProfiles("Spare", "Tool");
        File.Delete(Path.Combine(_vehiclesDir, "Spare.AutoSteer.json"));
        store.ActiveVehicleProfileName = "Other";
        Assert.That(_configService.DeleteVehicleProfile("Old Puma"), Is.True);
        Assert.That(_configService.RenameVehicleProfile("Spare", "Old Puma"), Is.True);
        store.AutoSteer.WasOffset = 55;
        Assert.That(_configService.LoadProfiles("Old Puma", "Tool"), Is.True);
        Assert.That(store.AutoSteer.WasOffset, Is.EqualTo(new AutoSteerConfig().WasOffset), "the defaults, not the deleted vehicle's 12");
    }

    [Test]
    public void RenameToolProfile_UpdatesActivePointerWhenActive()
    {
        WriteToolFile("OldTool");
        _configService.Store.ActiveToolProfileName = "OldTool";
        _settings.LastUsedToolProfile = "OldTool";

        Assert.That(_configService.RenameToolProfile("OldTool", "NewTool"), Is.True);
        Assert.That(_configService.Store.ActiveToolProfileName, Is.EqualTo("NewTool"));
        Assert.That(_settings.LastUsedToolProfile, Is.EqualTo("NewTool"));
    }

    private void WriteVehicleFile(string name)
        => File.WriteAllText(Path.Combine(_vehiclesDir, $"{name}.json"), "{\"formatVersion\":2}");

    private void WriteToolFile(string name)
        => File.WriteAllText(Path.Combine(_toolsDir, $"{name}.json"), "{\"formatVersion\":2}");

    private sealed class TestVehicleProfileService : VehicleProfileService
    {
        public TestVehicleProfileService(string dir)
            : base(NullLogger<VehicleProfileService>.Instance, dir) { }
    }

    private sealed class TestToolProfileService : ToolProfileService
    {
        public TestToolProfileService(string dir)
            : base(NullLogger<ToolProfileService>.Instance, dir) { }
    }
}
