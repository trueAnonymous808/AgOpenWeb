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
/// The boundary being driven on the real services: kept with its field through a power cut or a field
/// closed under it, offered again on that field, and gone once the boundary is finished.
/// </summary>
[TestFixture]
[NonParallelizable] // the backend's state lease sets the statics
public class BoundaryDraftTests
{
    private string? _dataRootBefore;
    private string _dataRoot = null!;
    private ServiceProvider _sp = null!;
    private MainViewModel _vm = null!;
    private IBoundaryRecordingService _rec = null!;
    private DateTime _now;
    private string _home = null!;

    private T Get<T>() where T : notnull => _sp.GetRequiredService<T>();
    private string FieldsDir => Get<ISettingsService>().Settings.FieldsDirectory;
    private string Draft => BoundaryDraftFiles.PathOf(_home, BoundaryType.Outer);

    [SetUp]
    public void SetUp()
    {
        _dataRootBefore = Environment.GetEnvironmentVariable(AppDataRoot.EnvVar);
        _dataRoot = Path.Combine(Path.GetTempPath(), "aow-draft-" + Guid.NewGuid().ToString("N"));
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
        _rec = Get<IBoundaryRecordingService>();
        _now = new DateTime(2026, 12, 23, 8, 0, 0);
        var keeper = Get<BoundaryDraftKeeper>();
        keeper.Now = () => _now;
        keeper.Start();
        Fix();
        _home = MakeField("Home");
    }

    private string MakeField(string name)
    {
        string folder = Path.Combine(FieldsDir, name);
        Directory.CreateDirectory(folder);
        GeoJsonFieldService.Save(new Field { Name = name, DirectoryPath = folder, Origin = new Position { Latitude = 47.4127, Longitude = 8.5511 } }, tracks: null);
        return folder;
    }

    private void Drive(double from, double to)
    {
        for (double x = from; x <= to; x += 2, _now = _now.AddSeconds(1)) _rec.AddPoint(x, x % 20, 0.5);
    }

    private void Answer(bool yes)
    {
        Assert.That(_vm.ConfirmationDialogMessage, Does.StartWith("The recording of this boundary was cut off."));
        (yes ? _vm.ConfirmConfirmationDialogCommand : _vm.CancelConfirmationDialogCommand)!.Execute(null);
    }

    [TearDown]
    public void TearDown()
    {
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

    private async Task Close()
    {
        if (_vm.CloseFieldCommand is CommunityToolkit.Mvvm.Input.IAsyncRelayCommand close) await close.ExecuteAsync(null);
        else _vm.CloseFieldCommand!.Execute(null);
    }

    [Test]
    public async Task Cut_off_it_is_offered_again_and_gone_on_with()
    {
        await _vm.OpenFieldAsync(_home, "Home");
        _rec.StartRecording(BoundaryType.Outer);
        Drive(0, 60);
        // the power goes: what is on the disk is all there is
        int kept = BoundaryDraftFiles.Load(_home, BoundaryType.Outer).Count;
        Assert.That(kept, Is.InRange(20, 31), "ten seconds are lost at most");

        await Close();
        Assert.That(BoundaryDraftFiles.Load(_home, BoundaryType.Outer), Has.Count.EqualTo(31), "a field closed under it keeps it whole");
        await _vm.OpenFieldAsync(_home, "Home");
        _rec.StartRecording(BoundaryType.Outer);
        Answer(true);
        Drive(62, 80);
        Assert.That(_rec.RecordedPoints.Select(p => p.Easting), Is.EqualTo(Enumerable.Range(0, 41).Select(i => i * 2.0)).Within(0.001));
        _vm.StopBoundaryRecordingCommand!.Execute(null);
        Assert.That(File.Exists(Draft), Is.False, "finished");
        Assert.That(_vm.State.Field.CurrentBoundary?.OuterBoundary?.Points.Count, Is.GreaterThan(2));
    }

    [Test]
    public async Task Not_gone_on_with_it_stays_until_another_is_recorded()
    {
        BoundaryDraftFiles.Save(_home, BoundaryType.Outer, new[] { new BoundaryPoint(1, 2, 0), new BoundaryPoint(3, 4, 0), new BoundaryPoint(5, 9, 0) });
        await _vm.OpenFieldAsync(_home, "Home");
        _rec.StartRecording(BoundaryType.Outer);
        Answer(false);
        Assert.That(_rec.PointCount, Is.Zero);
        _vm.StopBoundaryRecordingCommand!.Execute(null);   // the window opened and closed again
        Assert.That(BoundaryDraftFiles.Load(_home, BoundaryType.Outer), Has.Count.EqualTo(3));

        _rec.StartRecording(BoundaryType.Outer);
        Answer(false);
        Drive(100, 140);
        Assert.That(BoundaryDraftFiles.Load(_home, BoundaryType.Outer)[0].Easting, Is.EqualTo(100));
    }

    [Test]
    public async Task Another_field_and_the_inner_boundary_have_nothing_of_it()
    {
        await _vm.OpenFieldAsync(_home, "Home");
        _rec.StartRecording(BoundaryType.Outer);
        Drive(0, 30);
        string far = MakeField("Far");
        await _vm.OpenFieldAsync(far, "Far");
        Assert.That(BoundaryDraftFiles.Load(_home, BoundaryType.Outer), Has.Count.EqualTo(16));
        string before = _vm.ConfirmationDialogMessage;
        _rec.StartRecording(BoundaryType.Outer);
        _rec.CancelRecording();
        await _vm.OpenFieldAsync(_home, "Home");
        _rec.StartRecording(BoundaryType.Inner);
        Assert.That(_vm.ConfirmationDialogMessage, Is.EqualTo(before), "nothing asked");
    }
}
