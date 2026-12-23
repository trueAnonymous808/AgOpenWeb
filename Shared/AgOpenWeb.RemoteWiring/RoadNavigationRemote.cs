// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.IO;
using AgOpenWeb.RemoteServer;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Navigation;
using AgOpenWeb.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AgOpenWeb.RemoteWiring;

/// <summary>Road navigation (js/road-nav.js) on the page: its commands (<c>nav.…</c>), its frames, and AutoSteer on the route.</summary>
internal static class RoadNavigationRemote
{
    public static void Start(RemoteServerHost server, RoadNavigationService nav, MainViewModel vm)
    {
        server.RoadNavProvider = () => (nav.StateJson, nav.RouteJson);
        nav.Told += vm.ReportFailure;
        nav.SteeringAllowed += allowed =>
        {
            bool other = vm.SelectedTrack != null || vm.IsContourModeOn;
            if (!allowed && !other && vm.IsAutoSteerEngaged) vm.ToggleAutoSteerCommand?.Execute("road navigation ended");
            vm.IsAutoSteerAvailable = allowed || other;
        };
    }

    /// <summary>Runs a road navigation command, on the host loop; false when it is not one.</summary>
    public static bool Command(IServiceProvider services, string cmd, string arg)
    {
        if (!cmd.StartsWith("nav.", StringComparison.Ordinal)) return false;
        if (services.GetService<RoadNavigationService>() is not { } nav) return true;
        switch (cmd)
        {
            case "nav.open": nav.Open(); break;
            case "nav.stop": nav.StopNavigation(); break;
            case "nav.getMap": nav.DownloadForTrip(); break;        // the page asked: the area goes to the map server
            case "nav.getMapHere": nav.DownloadHere(); break;
            case "nav.steer": nav.Allow(arg == "1"); break;         // the page asked and warned
            case "nav.map": nav.SetMap(arg); break;
            case "nav.roadOffset" when RemoteServerWiring.FiniteNumber(arg, out var road): nav.SetOffset(track: false, road); break;
            case "nav.trackOffset" when RemoteServerWiring.FiniteNumber(arg, out var track): nav.SetOffset(track: true, track); break;
            case "nav.search":   // arg = "language|text"
            {
                int bar = arg.IndexOf('|');
                if (bar > 0) _ = nav.SearchAsync(arg[(bar + 1)..], arg[..bar]);
                break;
            }
            case "nav.go":       // arg = "lat,lon,name"
            case "nav.goMap":    // arg = "easting,northing,name"
            {
                var p = arg.Split(',', 3);
                if (p.Length < 2 || !RemoteServerWiring.FiniteNumber(p[0], out var a) || !RemoteServerWiring.FiniteNumber(p[1], out var b)) break;
                string name = p.Length == 3 ? p[2] : "";
                if (cmd == "nav.go") nav.Go(new Destination { Name = name, Lat = a, Lon = b });
                else nav.GoTo(a, b, name);
                break;
            }
            case "nav.field":    // arg = a field's name
                if (FieldPlace(services, arg) is { } field) nav.Go(field);
                break;
        }
        return true;
    }

    private static Destination? FieldPlace(IServiceProvider services, string name)
    {
        var root = services.GetRequiredService<ISettingsService>().Settings.FieldsDirectory;
        var fields = services.GetRequiredService<IFieldService>();
        if (string.IsNullOrEmpty(root) || !fields.GetAvailableFields(root).Contains(name)) return null;
        try
        {
            var at = fields.PeekField(Path.Combine(root, name)).Origin;
            return at is { } o && (o.Latitude != 0 || o.Longitude != 0) ? new Destination { Name = name, Lat = o.Latitude, Lon = o.Longitude } : null;
        }
        catch (Exception) { return null; }   // a damaged field is just not a destination
    }
}
