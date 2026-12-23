// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Navigation;

namespace AgOpenWeb.WebClientScenarios.Tests;

/// <summary>
/// N: road navigation the operator's way (js/road-nav.js), no field open, on a stored road map of two
/// made-up roads: no map server is asked. The destination typed as a position, the next turn on the
/// bar, then AutoSteer allowed for the trip, switched on by its own button and round the corner.
/// </summary>
public static class NavigationFlows
{
    public const string Group = "N: road navigation";
    private const int Slot = 11;

    public static Task RunAsync(Run run) => run.ScenarioAsync(Group, "N1", "By road, with AutoSteer on the route",
        "No field open; a stored road map with a road 200 m north and one 200 m east. Field Operations > Road navigation: the destination typed as a position; AutoSteer allowed for the trip and switched on; driven at 10 km/h.",
        async s =>
        {
            await using var op = await FlowOp.OpenAsync(run, s);
            if (op == null) return;
            if (await op.Rig.ReadAsync(() => op.Rig.State.Field.ActiveField != null) && !await FlowFields.CloseFieldAsync(op)) return;
            WriteRoads(op);
            await op.PlaceAsync(FlowFields.At(Slot, 0, 5), 0);
            await DriveAsync(op);
            await op.StopAsync();
            await op.Rig.SendAsync("nav.stop");
            await op.Rig.RunAsync(() => { if (op.Rig.Vm.IsAutoSteerEngaged) op.Rig.Vm.ToggleAutoSteerCommand?.Execute("scenario end"); });
            await op.CloseAllAsync();
        }, onTheRunsLine: false);

    private static void WriteRoads(FlowOp op)
    {
        (double E, double N)[] at = { (0, 0), (0, 200), (0, 260), (200, 200) };
        var nodes = at.Select((p, i) => { var w = FlowFields.At(Slot, p.E, p.N); return (object)new { type = "node", id = i + 1, lat = w.Lat, lon = w.Lon }; });
        var ways = new object[]
        {
            new { type = "way", id = 1, nodes = new[] { 1, 2, 3 }, tags = new { highway = "residential", name = "Long Road" } },
            new { type = "way", id = 2, nodes = new[] { 2, 4 }, tags = new { highway = "residential", name = "Mill Lane" } },
        };
        string path = Path.Combine(op.Rig.DataRoot, "AgOpenWeb", "Navigation", "roads.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var mid = FlowFields.At(Slot, 0, 0);
        OverpassParser.Parse(JsonSerializer.Serialize(new { elements = ways.Concat(nodes) }), mid.Lat, mid.Lon, 10).Save(path);
    }

    /// <summary>A tap as fast as a hand: two within about 0.3 s are a double tap, one click for both.</summary>
    private static async Task<bool> TapAsync(FlowOp op, string selector, string what)
    {
        await Task.Delay(700);
        return await op.TapAsync(selector, what);
    }

    private static async Task DriveAsync(FlowOp op)
    {
        if (!await op.OpenMenuAsync("ln-fieldops", "fieldops", "Field Operations")) return;
        if (!await op.TapAsync("#fo-roadnav", "Road navigation") || !await op.WaitOpenAsync("roadnav")) { op.S.Harness("the panel did not open"); return; }
        if (!await TapAsync(op, "#nv-map [data-map=none]", "no map under the route")) return;
        var to = FlowFields.At(Slot, 200, 200);
        if (!await op.TypeAsync("#nv-text", FlowOp.F($"{to.Lat:F6}, {to.Lon:F6}"), "the destination")) return;
        if (!await TapAsync(op, "#nv-find", "Search")) return;
        if (!await op.SeeAsync("!!document.querySelector('#nv-list .nv-row')")) { op.S.Problem(Severity.Bug, "NAV-NO-FIND", "a typed position is not offered as a destination: " + await op.PageAsync<string>("() => JSON.stringify([roadNav, iHoldControl, document.getElementById('nv-list').outerHTML])")); return; }
        if (!await TapAsync(op, "#nv-list .nv-row", "the position found")) return;
        if (!await op.SeeAsync("roadNav.phase === 'drive' && roadLine.length > 2 && document.getElementById('roadbar').classList.contains('show')", 8000))
        {
            op.S.Problem(Severity.Bug, "NAV-NO-ROUTE", "no route on the screen: " + await op.PageAsync<string>("() => JSON.stringify(roadNav)"));
            return;
        }
        string bar = await op.PageAsync<string>("() => document.getElementById('rb-1').textContent");
        if (bar.Contains("Turn right") && bar.Contains("Mill Lane")) op.S.Ok("the bar says \"" + bar + "\"");
        else op.S.Problem(Severity.Bug, "NAV-WRONG-TURN", "the bar says \"" + bar + "\"");

        // AutoSteer is only to be had once the operator allowed it for this trip.
        if (await op.Rig.ReadAsync(() => op.Rig.Vm.IsAutoSteerAvailable)) op.S.Problem(Severity.Bug, "NAV-STEER-UNASKED", "AutoSteer could be switched on before it was allowed");
        if (!await TapAsync(op, "#roadbar", "the bar") || !await op.WaitOpenAsync("roadnav")) return;
        if (!await TapAsync(op, "#nv-steering", "Allow for this trip") || !await op.ConfirmAsync(true, "AutoSteer on the route")) return;
        if (!await op.HostAsync(() => op.Rig.Vm.IsAutoSteerAvailable)) { op.S.Problem(Severity.Bug, "NAV-STEER-NOT-ALLOWED", "AutoSteer is still not to be had"); return; }
        await op.CloseAllAsync();
        await op.Rig.SetSpeedAsync(10);
        await Task.Delay(1500);
        if (!await op.TapAsync("#rn-steer", "AutoSteer")) return;
        if (!await op.HostAsync(() => op.Rig.Vm.IsAutoSteerEngaged)) { op.S.Problem(Severity.Bug, "NAV-STEER-OFF", "AutoSteer did not switch on: " + string.Join("; ", await op.ToldAsync())); return; }

        await op.Run.ShotAsync(op.S, op.Screen, "N1-on-the-road.png");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double worst = 0;
        bool came = false;
        while (clock.ElapsedMilliseconds < 140_000 && await op.Rig.ReadAsync(() => op.Rig.Vm.IsAutoSteerEngaged))
        {
            var (e, n) = await op.Rig.ReadAsync(() =>
            {
                var g = op.Rig.State.Field.LocalPlane!.ConvertGeoCoordToWgs84(new GeoCoord(op.Rig.State.Vehicle.Northing, op.Rig.State.Vehicle.Easting));
                var o = FlowFields.At(Slot, 0, 0);
                return ((g.Longitude - o.Lon) * 111320 * Math.Cos(o.Lat * Math.PI / 180), (g.Latitude - o.Lat) * 111132);
            });
            if (n is > 100 and < 160) worst = Math.Max(worst, Math.Abs(e - 1.75));
            if (e is > 60 and < 140) { worst = Math.Max(worst, Math.Abs(n - 198.25)); came = true; }
            await Task.Delay(200);
        }
        op.S.Step(FlowOp.F($"farthest from the middle of the right-hand lane: {worst * 100:0} cm"));
        if (!came) op.S.Problem(Severity.Bug, "NAV-NOT-ROUND", "it did not come round the corner: " + string.Join("; ", await op.ToldAsync()));
        else if (worst > 0.5) op.S.Problem(Severity.Bug, "NAV-OFF-LANE", FlowOp.F($"{worst:0.00} m from the middle of its lane"));
        else op.S.Ok("AutoSteer drove in the right-hand lane and round the corner");
        await op.StopAsync();
        var told = await op.ToldAsync();
        if (told.Any(t => t.Contains("almost at the destination"))) op.S.Ok("AutoSteer let go before the destination and said why");
        else op.S.Problem(Severity.Bug, "NAV-NO-REASON", "AutoSteer went off without its reason on the screen: " + string.Join("; ", told));
    }
}
