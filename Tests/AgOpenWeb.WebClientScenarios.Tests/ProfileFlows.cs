// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text.Json;

namespace AgOpenWeb.WebClientScenarios.Tests;

/// <summary>
/// V: the vehicle profile's settings reach the disk when the settings panel closes, as AgOpenGPS
/// saves when its settings form closes. Before, they were written only at Save Profile, a profile
/// switch or the exit save, and a key-off lost them (the update harness's
/// POWERCUT-UNSAVED-PROFILE-EDIT-LOST). The value is typed and the panel left at once, with no
/// Enter or Tab: the box sends its value only as it loses focus.
/// </summary>
public static class ProfileFlows
{
    public const string Group = "V: vehicle settings";

    public static async Task RunAsync(Run run)
    {
        await Flow(run, "V1", "A setting typed, the panel closed with ✕",
            "Settings › Configuration › Vehicle › Antenna: antenna height typed, then ✕ at once (no Enter, no Save Profile).", op => TypeThenAsync(op, 3.37, ".ln-closex", "✕"));
        await Flow(run, "V2", "A setting typed, back to the vehicle list",
            "AgOpenWeb's own look, Vehicle › Configure Vehicle…: antenna height typed, then ← back to the vehicle and tool list.", op => TypeThenAsync(op, 3.21, ".ln-back", "←", "aow"));
        await Flow(run, "V3", "The vehicle to a USB stick and back under a new name",
            "File menu › USB stick: all vehicles copied to the stick; the vehicle's settings then change here; the one on the stick is copied back and comes beside it.", StickAsync);
    }

    private static async Task StickAsync(FlowOp op)
    {
        string stick = Path.Combine(op.Rig.DataRoot, "stick"), vehicles = Path.Combine(op.Rig.DataRoot, "AgOpenWeb", "Vehicles");
        Directory.CreateDirectory(stick);
        Environment.SetEnvironmentVariable(AgOpenWeb.Services.Storage.StickTransfer.EnvVar, stick);
        try
        {
            string name = await op.Rig.ReadAsync(() => op.Rig.Store.ActiveVehicleProfileName ?? ""), file = Path.Combine(vehicles, name + ".json");
            const string column = "#stk-lists > div:nth-child(2) .stk-all";
            if (!await op.OpenMenuAsync("ln-filemenu", "filemenu", "File menu") || !await op.TapAsync("#filemenu .stk-open", "USB stick") || !await op.WaitOpenAsync("stick")) return;
            await Task.Delay(1000);
            if (!await op.TapAsync(column, "Vehicles") || !await op.TapAsync("#stk-copy", "Copy")) return;
            string? Copy() => Directory.EnumerateFiles(stick, name + ".json", SearchOption.AllDirectories).FirstOrDefault();
            await op.HostAsync(() => Copy() != null, 5000);
            if (Copy() == null) { op.S.Problem(Severity.Bug, "STICK-NOT-WRITTEN", $"'{name}' is not on the stick; the page says: {await SaysAsync(op)}"); return; }
            op.S.Ok($"'{name}' is on the stick; the page says: {await SaysAsync(op)}");

            File.AppendAllText(file, "\n"); // other settings than the stick's
            await Task.Delay(1000);
            if (!await op.TapAsync("#stick .cfg-tab[data-way='from']", "Copy from the stick")) return;
            await Task.Delay(1000);
            if (!await op.TapAsync(column, "Vehicles") || !await op.TapAsync("#stk-copy", "Copy")) return;
            string back = Path.Combine(vehicles, name + " (2).json");
            await op.HostAsync(() => File.Exists(back), 5000);
            if (File.Exists(back)) op.S.Ok($"it came back as '{name} (2)'; the page says: {await SaysAsync(op)}");
            else op.S.Problem(Severity.Bug, "STICK-NOT-READ", $"'{name}' did not come back from the stick; the page says: {await SaysAsync(op)}");
        }
        finally { Environment.SetEnvironmentVariable(AgOpenWeb.Services.Storage.StickTransfer.EnvVar, null); }
    }

    private static async Task<string> SaysAsync(FlowOp op)
    {
        await Task.Delay(500);
        return await op.Screen.EvalAsync<string>("() => document.getElementById('stk-status').textContent");
    }

    private static Task Flow(Run run, string code, string title, string story, Func<FlowOp, Task> body)
        => run.ScenarioAsync(Group, code, title, story, async s =>
        {
            await using var op = await FlowOp.OpenAsync(run, s);
            if (op == null) return;
            await op.ToldAsync(); op.HostSaid();
            await body(op);
            await op.CloseAllAsync();
        }, onTheRunsLine: false);

    private static async Task TypeThenAsync(FlowOp op, double metres, string leaveButton, string leaveName, string look = "aog")
    {
        await op.Screen.EvalAsync<object?>("() => { document.querySelector('.sa-look[data-look=" + look + "]').click(); return null; }");
        bool opened = look == "aog"
            ? await op.OpenMenuAsync("ln-vehicle", "settingsmenu", "Settings")
                && await op.TapAsync("#st-config", "Configuration") && await op.WaitOpenAsync("vehiclecfg")
                && await op.TapAsync("#vehiclecfg .aog-navbtn[data-group='0'][data-page='2']", "Antenna")
            : await op.OpenMenuAsync("ln-vehicle", "vehtoolhub", "Vehicle")
                && await op.TapAsync("#vth-vehconfig", "Configure Vehicle…") && await op.WaitOpenAsync("vehiclecfg");
        if (!opened)
        {
            op.S.Harness("the vehicle settings panel did not open");
            return;
        }
        string box = "#vehiclecfg .cfg-num[data-key=\"vehicle.antennaHeight\"]";
        if (!await op.TypeAsync(box, metres.ToString("0.00", CultureInfo.InvariantCulture), "Antenna height")) return;
        if (!await op.TapAsync("#vehiclecfg " + leaveButton, leaveName)) return;

        string name = await op.Rig.ReadAsync(() => op.Rig.Store.ActiveVehicleProfileName ?? "");
        string path = Path.Combine(op.Rig.DataRoot, "AgOpenWeb", "Vehicles", name + ".json");
        double? live = await op.Rig.ReadAsync(() => op.Rig.Store.Vehicle.AntennaHeight);
        double? onDisk = null;
        await op.HostAsync(() => (onDisk = OnDisk(path)) is { } d && Math.Abs(d - metres) < 0.005, 3000);
        if (live is not { } l || Math.Abs(l - metres) > 0.005)
            op.S.Harness(Run.F($"the antenna height typed did not reach the host ({live:0.00} m)"));
        else if (onDisk is { } d && Math.Abs(d - metres) < 0.005)
            op.S.Ok(Run.F($"leaving the panel with {leaveName} wrote the antenna height ({metres:0.00} m) to {Path.GetFileName(path)}"));
        else
            op.S.Problem(Severity.Bug, "PROFILE-NOT-SAVED-ON-CLOSE",
                Run.F($"the antenna height was typed as {metres:0.00} m and the panel left with {leaveName}; the profile file {Path.GetFileName(path)} still holds {(onDisk is { } x ? x.ToString("0.00", CultureInfo.InvariantCulture) + " m" : "no value")}: a key-off now loses it (AgOpenGPS saves when its settings form closes)"));
    }

    /// <summary>The antenna height in the profile file, wherever its JSON keeps it.</summary>
    private static double? OnDisk(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return Find(doc.RootElement);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or ArgumentException) { return null; }

        static double? Find(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
                foreach (var p in e.EnumerateObject())
                {
                    if (p.Name.Equals("antennaHeight", StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Number) return p.Value.GetDouble();
                    if (Find(p.Value) is { } v) return v;
                }
            return null;
        }
    }
}
