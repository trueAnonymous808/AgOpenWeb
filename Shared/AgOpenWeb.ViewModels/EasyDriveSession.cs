// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Fields;
using AgOpenWeb.Services.GeoJson;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.ViewModels;

/// <summary>
/// Easy Drive (AgOpenGPS FormEasyDrive): guidance at once, with a working width and a distance
/// behind the rear axle, and no field made. The implement is a mounted one with one section, for
/// as long as it lasts. Nothing is kept: the field is a throwaway (<see cref="EasyDriveField"/>),
/// the profiles are not written (<see cref="ConfigurationStore.ProfilesHeld"/>), and closing it
/// reads them back. Used on the host loop.
/// </summary>
public sealed class EasyDriveSession
{
    public const double MinWidthM = 0.5, MaxWidthM = 100, MaxDistanceM = 20;

    private readonly MainViewModel _vm;
    private readonly IFieldService _fields;
    private readonly IConfigurationService _config;
    private readonly ILogger<EasyDriveSession> _logger;
    private string? _folder;

    public EasyDriveSession(MainViewModel vm, IFieldService fields, IConfigurationService config, ILogger<EasyDriveSession> logger)
    {
        _vm = vm;
        _fields = fields;
        _config = config;
        _logger = logger;
    }

    /// <summary>An Easy Drive is on.</summary>
    public bool Active => _folder != null;

    /// <summary>Why a web command is not taken while Easy Drive is on, or null when it is. AgOpenGPS
    /// closes the same windows: the configuration, the profiles, and what needs a field of its own.</summary>
    public string? Refusal(string cmd, string arg)
    {
        if (!Active) return null;
        if (cmd == "profile.save") return "Easy Drive: these settings last until it is closed.";
        bool refused = cmd is not ("boundary.refresh" or "boundary.select")
            && (cmd.StartsWith("boundary.", StringComparison.Ordinal) || cmd.StartsWith("headland.", StringComparison.Ordinal)
                || cmd.StartsWith("tram.", StringComparison.Ordinal) || cmd.StartsWith("profile.", StringComparison.Ordinal)
                || cmd.StartsWith("smartwas.", StringComparison.Ordinal) || cmd == "wizard.open"
                || (cmd == "config.set" && (arg.StartsWith("vehicle.", StringComparison.Ordinal) || arg.StartsWith("tool.", StringComparison.Ordinal)
                    || arg.StartsWith("machine.", StringComparison.Ordinal))));
        return refused ? "Not in Easy Drive: nothing of it is kept. Close it first." : null;
    }

    /// <summary>Starts with this working width and distance from the rear axle to the implement (m).</summary>
    public async Task StartAsync(double widthM, double distanceM)
    {
        if (!(widthM >= MinWidthM && widthM <= MaxWidthM) || !(distanceM >= 0 && distanceM <= MaxDistanceM))
        {
            _vm.ReportFailure("Easy Drive: check the working width and the distance.");
            return;
        }
        if (Active || _vm.IsFieldOpen)
        {
            _vm.ReportFailure("Close the field first.");
            return;
        }
        if (_vm.Latitude == 0 && _vm.Longitude == 0)
        {
            _vm.ReportFailure("Easy Drive needs a GPS position.");
            return;
        }
        var store = _config.Store;
        if (string.IsNullOrEmpty(store.ActiveVehicleProfileName) || string.IsNullOrEmpty(store.ActiveToolProfileName))
        {
            _vm.ReportFailure("Load a vehicle and an implement first.");
            return;
        }

        try
        {
            // what was set and tuned so far goes to the profiles while they are still written
            _config.SaveProfiles(store.ActiveVehicleProfileName, store.ActiveToolProfileName);
            _folder = EasyDriveField.CreateFolder();
            GeoJsonFieldService.Save(new Field
            {
                Name = EasyDriveField.Name,
                DirectoryPath = _folder,
                Origin = new Position { Latitude = _vm.Latitude, Longitude = _vm.Longitude },
                CreatedDate = DateTime.Now,
                LastModifiedDate = DateTime.Now,
            }, tracks: null);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "[EasyDrive] Not started");
            Forget();
            _vm.ReportFailure("Easy Drive could not start: " + ex.Message);
            return;
        }

        store.ProfilesHeld = true;
        SetImplement(store, widthM, distanceM);
        _fields.ActiveFieldChanged += OnActiveFieldChanged;
        await _vm.OpenFieldOnlyAsync(_folder, EasyDriveField.Name);
        if (Active && !EasyDriveField.Is(_fields.ActiveField?.DirectoryPath)) End(); // it did not open (told by the open)
    }

    private static void SetImplement(ConfigurationStore store, double widthM, double distanceM)
    {
        var tool = store.Tool;
        tool.SetToolType("rear");
        tool.IsSectionsNotZones = true;
        store.NumSections = 1;
        tool.SetSectionWidth(0, widthM * 100);
        tool.Width = widthM;
        tool.Offset = 0;
        tool.Overlap = 0;
        tool.Length = 0;
        tool.WorkingPointFromHitch = 0;
        // asked for from the rear axle; the vehicle's hitches are from where it is guided
        store.Vehicle.ThreePointHitchLength = distanceM + Models.Tool.RigGeometry.GuidedAheadOfRearAxle(store.Vehicle.Type, store.Vehicle.Wheelbase);
    }

    // However the field was closed (Close, or another one opened): the last step of a close.
    private void OnActiveFieldChanged(object? sender, Field? field)
    {
        if (!EasyDriveField.Is(field?.DirectoryPath)) End();
    }

    private void End()
    {
        _fields.ActiveFieldChanged -= OnActiveFieldChanged;
        var store = _config.Store;
        // Not read back, they stay held: the one-section implement must not be written over the operator's own.
        if (!_config.LoadProfiles(store.ActiveVehicleProfileName, store.ActiveToolProfileName))
            _vm.ReportFailure("The vehicle and the implement could not be read back after Easy Drive. Load them again.");
        Forget();
    }

    private void Forget()
    {
        string? folder = _folder;
        _folder = null;
        _fields.FlushWrites(TimeSpan.FromSeconds(5));   // one still on its way would hold the folder, or make it again
        try { EasyDriveField.Delete(folder); }
        catch (Exception ex) { _logger.LogWarning(ex, "[EasyDrive] Its folder was not deleted"); }
    }
}
