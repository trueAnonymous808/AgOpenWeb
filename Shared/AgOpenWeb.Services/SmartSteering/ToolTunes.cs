// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The steering values kept for each implement (<see cref="SmartSteeringConfig.PerTool"/>), in the vehicle profile as one text
/// (<see cref="SmartSteeringConfig.ToolTunes"/>): name and values, one after another. The vehicle profile's own values belong to
/// the implement marked in it; another implement loaded, they are kept under that one's name and the new one's come back.
/// </summary>
public static class ToolTunes
{
    private const char Entry = '¦', Pair = '¤';

    // the entry naming the implement the profile's own steering values belong to ('<' and '>' are never in a file name)
    private const string OwnKey = "<own>";

    public static Dictionary<string, string> Read(string? text)
    {
        var map = new Dictionary<string, string>();
        foreach (string e in (text ?? "").Split(Entry))
        {
            int i = e.IndexOf(Pair);
            if (i > 0) map[e[..i]] = e[(i + 1)..];
        }
        return map;
    }

    public static string Write(Dictionary<string, string> map) =>
        string.Join(Entry, map.Where(kv => kv.Key.Length > 0 && !kv.Key.Contains(Entry) && !kv.Key.Contains(Pair)).Select(kv => kv.Key + Pair + kv.Value));

    /// <summary>The implement the profile's own values were saved with; null: not known, they are taken as they are.</summary>
    public static string? OwnTool(Dictionary<string, string> map) => map.TryGetValue(OwnKey, out string? tool) && tool.Length > 0 ? tool : null;

    public static void SetOwnTool(Dictionary<string, string> map, string? tool)
    {
        if (string.IsNullOrEmpty(tool) || tool.Contains(Entry)) map.Remove(OwnKey);
        else map[OwnKey] = tool;
    }

    /// <summary>An implement profile got another name: what was kept for it goes along.</summary>
    public static string Renamed(string? text, string from, string to)
    {
        var map = Read(text);
        if (from != to && map.Remove(from, out string? kept)) map[to] = kept;
        if (OwnTool(map) == from) SetOwnTool(map, to);
        return Write(map);
    }

    /// <summary>How many implements have values kept (the mark is not one).</summary>
    public static int Count(string? text) => Read(text).Keys.Count(k => k != OwnKey);

    /// <summary>Switched on: the values in use are the hitched implement's. Off: they are whatever is hitched's, no mark holds.</summary>
    public static void SetOn(ConfigurationStore store, bool on)
    {
        var map = Read(store.SmartSteering.ToolTunes);
        SetOwnTool(map, on ? store.ActiveToolProfileName : null);
        store.SmartSteering.ToolTunes = Write(map);
        store.SmartSteering.PerTool = on;
    }

    /// <summary>
    /// The profiles were just loaded: with another implement than the vehicle's values were saved with, those are kept under its
    /// name and the new one's come back; the sensors' values are the tractor's and stay. True: the profile is to be saved.
    /// </summary>
    public static bool AfterLoad(ConfigurationStore store, string tool)
    {
        var smart = store.SmartSteering;
        if (!smart.PerTool || string.IsNullOrEmpty(tool)) return false;
        var map = Read(smart.ToolTunes);
        string? own = OwnTool(map);
        if (own == tool) return false;
        var now = SteerBaseline.From(store);
        if (own != null) map[own] = now.Save();
        if (own != null && map.TryGetValue(tool, out string? kept) && SteerBaseline.Load(kept) is { } values)
        {
            values.TakeTractorsOwn(now);
            values.WriteTo(store);
            if (smart.TuneBaseline.Length > 0) smart.TuneBaseline = values.Save();   // the limits go with the implement's values
        }
        SetOwnTool(map, tool);
        smart.ToolTunes = Write(map);
        return true;
    }
}
