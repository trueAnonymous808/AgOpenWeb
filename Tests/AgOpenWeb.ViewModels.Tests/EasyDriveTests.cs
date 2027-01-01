// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.RemoteWiring;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Pipeline;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.ViewModels.Tests;

/// <summary>
/// Easy Drive on the real services: guidance with a width and a distance, and nothing of it left
/// among the operator's fields or in the vehicle and implement profiles, however it ends.
/// </summary>
[TestFixture]
[NonParallelizable] // the backend's state lease sets the statics
public class EasyDriveTests
{
    private string? _dataRootBefore;
    private string _dataRoot = null!;
    private ServiceProvider _sp = null!;
    private MainViewModel _vm = null!;
    private EasyDriveSession _easy = null!;
    private readonly List<string> _told = new();

    private T Get<T>() where T : notnull => _sp.GetRequiredService<T>();
    private ConfigurationStore Store => Get<ConfigurationStore>();
    private string FieldsDir => Get<ISettingsService>().Settings.FieldsDirectory;
    private string ToolFile => Path.Combine(Get<IConfigurationService>().ToolsDirectory, "Sprayer.json");
    private string VehicleFile => Path.Combine(Get<IConfigurationService>().ProfilesDirectory, "Puma.json");

    [SetUp]
    public void SetUp()
    {
        _dataRootBefore = Environment.GetEnvironmentVariable(AppDataRoot.EnvVar);
        _dataRoot = Path.Combine(Path.GetTempPath(), "aow-easy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataRoot);
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _dataRoot);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBackendServices();
        services.AddSingleton<ILocalNetworkInfoProvider, SystemLocalNetworkInfoProvider>();
        services.AddSingleton<AgOpenWeb.Services.Network.INetworkWatcher, AgOpenWeb.Services.Network.NetworkWatcher>();
        services.AddSingleton<IBatteryService, AgOpenWeb.Services.Battery.NullBatteryService>();
        services.AddSingleton<IUiDispatcher>(new AgOpenWeb.Services.Threading.InlineUiDispatcher());
        services.AddSingleton<IUiTimerFactory>(new RecordingTimerFactory(new List<AgOpenWeb.Services.Threading.ManualUiTimer>()));
        _sp = services.BuildServiceProvider();
        Get<ISettingsService>().Load();
        Get<IConfigurationService>().LoadAppSettings();
        Get<IPersistentStateService>().Load();
        WebBackend.WireCrossServices(_sp);
        if (Get<IGpsPipelineService>() is GpsPipelineService pipeline) pipeline.SynchronousMode = true;
        Get<IAutoSteerService>().Start();
        Get<IGpsPipelineService>().Start();
        _vm = Get<MainViewModel>();
        _vm.Start(Task.CompletedTask);
        _easy = Get<EasyDriveSession>();
        _told.Clear();
        _vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.StatusMessage)) _told.Add(_vm.StatusMessage); };

        // The operator's rig: a trailed sprayer of four sections on a tractor of their own.
        Store.Tool.SetToolType("trailing");
        Store.NumSections = 4;
        Store.Tool.SetAllSectionWidths(600);
        Store.Tool.Overlap = 0.2;
        Store.Vehicle.ThreePointHitchLength = 1.35;
        Get<IConfigurationService>().SaveProfilesAs("Puma", "Sprayer");
        Get<IPersistentStateService>().State.LastOpenedField = "Home";
        Fix();
    }

    [TearDown]
    public void TearDown()
    {
        Get<ISettingsService>().FlushWrites(TimeSpan.FromSeconds(5)); // (saved off the host loop: its file is in the folder deleted here)
        _sp.Dispose();
        Environment.SetEnvironmentVariable(AppDataRoot.EnvVar, _dataRootBefore);
        ConfigurationStore.SetInstance(new ConfigurationStore());
        Directory.Delete(_dataRoot, recursive: true);
    }

    private void Fix() => Get<IGpsService>().UpdateGpsData(new GpsData
    {
        CurrentPosition = new Position { Latitude = 47.4127, Longitude = 8.5511, Heading = 0, Speed = 2 },
        FixQuality = 4, SatellitesInUse = 14, Hdop = 0.7, IsValid = true,
    });

    private void AssertOwnRig()
    {
        Assert.That(Store.Tool.IsToolTrailing, Is.True);
        Assert.That(Store.NumSections, Is.EqualTo(4));
        Assert.That(Store.ActualToolWidth, Is.EqualTo(24).Within(1e-6));
        Assert.That(Store.Tool.Overlap, Is.EqualTo(0.2).Within(1e-6));
        Assert.That(Store.Vehicle.ThreePointHitchLength, Is.EqualTo(1.35).Within(1e-6));
        Assert.That(Store.ProfilesHeld, Is.False);
    }

    private async Task Close()
    {
        if (_vm.CloseFieldCommand is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand close) await close.ExecuteAsync(null);
        else _vm.CloseFieldCommand!.Execute(null);
    }

    [Test]
    public async Task It_opens_with_the_width_and_distance_asked_and_closes_back_to_the_operators_rig()
    {
        string tool = File.ReadAllText(ToolFile), vehicle = File.ReadAllText(VehicleFile);
        await _easy.StartAsync(3, 0.8);

        Assert.That(_vm.IsFieldOpen, Is.True, string.Join("; ", _told));
        Assert.That(_vm.CurrentFieldName, Is.EqualTo(EasyDriveField.Name));
        Assert.That(Store.ActualToolWidth, Is.EqualTo(3).Within(1e-6));
        Assert.That(Store.Tool.IsToolRearFixed, Is.True);
        Assert.That(Store.Vehicle.ThreePointHitchLength, Is.EqualTo(0.8));
        string folder = _vm.ActiveField!.DirectoryPath;
        Assert.That(folder, Does.Not.StartWith(FieldsDir));

        // Every save there is while it lasts: a settings window's, the tuner's, the exit's.
        Get<IConfigurationService>().SaveProfiles("Puma", "Sprayer");
        _vm.SaveOpenFieldForExit(TimeSpan.FromSeconds(1));
        await Close();

        Assert.That(_vm.IsFieldOpen, Is.False);
        Assert.That(_easy.Active, Is.False);
        AssertOwnRig();
        Assert.That(Directory.Exists(folder), Is.False, () => "its folder is deleted; left in it: "
            + string.Join(", ", Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f))));
        Assert.That(Directory.Exists(FieldsDir) ? Directory.GetDirectories(FieldsDir) : [], Is.Empty);
        Assert.That(File.ReadAllText(ToolFile), Is.EqualTo(tool));
        Assert.That(File.ReadAllText(VehicleFile), Is.EqualTo(vehicle));
        Assert.That(Get<IPersistentStateService>().State.LastOpenedField, Is.EqualTo("Home"), "Resume Last opens the field before it");
    }

    // the page asks from the rear axle: an articulated tractor is guided at its joint, half a wheelbase ahead of it
    [Test]
    public async Task The_implement_of_an_articulated_tractor_is_that_far_behind_its_rear_axle()
    {
        Store.Vehicle.Type = VehicleType.FourWD;
        Store.Vehicle.Wheelbase = 3.6;
        await _easy.StartAsync(3, 0.8);

        Assert.That(AgOpenWeb.Models.Tool.RigGeometry.AttachX(Store.Vehicle, Store.Tool), Is.EqualTo(-(1.8 + 0.8)).Within(1e-9));
        await Close();
    }

    [Test]
    public async Task What_was_set_and_not_saved_before_it_is_kept()
    {
        Store.Tool.Overlap = 0.35;
        await _easy.StartAsync(3, 0.8);
        await Close();
        Assert.That(Store.Tool.Overlap, Is.EqualTo(0.35).Within(1e-6));
    }

    [Test]
    public async Task Another_field_opened_ends_it_and_is_worked_with_the_operators_rig()
    {
        string home = Path.Combine(FieldsDir, "Home");
        Directory.CreateDirectory(home);
        GeoJsonFieldService.Save(new Field { Name = "Home", DirectoryPath = home, Origin = new Position { Latitude = 47.41, Longitude = 8.55 } }, tracks: null);

        await _easy.StartAsync(3, 0.8);
        await _vm.OpenFieldAsync(home, "Home");

        Assert.That(_vm.CurrentFieldName, Is.EqualTo("Home"));
        Assert.That(_easy.Active, Is.False);
        AssertOwnRig();

        Store.Tool.Overlap = 0.5; // and the profiles are written again
        Get<IConfigurationService>().SaveProfiles("Puma", "Sprayer");
        Store.Tool.Overlap = 0;
        Get<IConfigurationService>().LoadProfiles("Puma", "Sprayer");
        Assert.That(Store.Tool.Overlap, Is.EqualTo(0.5).Within(1e-6));
    }

    [Test]
    public async Task It_does_not_start_over_an_open_field_or_with_a_width_that_makes_no_sense()
    {
        await _easy.StartAsync(0.1, 1);
        await _easy.StartAsync(double.NaN, 1);
        await _easy.StartAsync(3, -1);
        Assert.That(_vm.IsFieldOpen, Is.False);
        AssertOwnRig();

        await _easy.StartAsync(3, 1);
        await _easy.StartAsync(5, 1);
        Assert.That(Store.ActualToolWidth, Is.EqualTo(3).Within(1e-6));
    }

    [Test]
    public async Task What_needs_a_field_of_its_own_is_refused_while_it_is_on()
    {
        Assert.That(_easy.Refusal("boundary.driveAround", ""), Is.Null);
        await _easy.StartAsync(3, 1);
        Assert.That(_easy.Refusal("boundary.driveAround", ""), Is.Not.Null);
        Assert.That(_easy.Refusal("headland.wholeBoundary", "12"), Is.Not.Null);
        Assert.That(_easy.Refusal("tram.add", ""), Is.Not.Null);
        Assert.That(_easy.Refusal("profile.load", "Puma"), Is.Not.Null);
        Assert.That(_easy.Refusal("config.set", "tool.overlap:1"), Is.Not.Null);
        Assert.That(_easy.Refusal("config.set", "display.gridVisible:1"), Is.Null);
        Assert.That(_easy.Refusal("track.driveAB", ""), Is.Null);
        Assert.That(_easy.Refusal("field.close", ""), Is.Null);
        await Close();
        Assert.That(_easy.Refusal("tram.add", ""), Is.Null);
    }
}
