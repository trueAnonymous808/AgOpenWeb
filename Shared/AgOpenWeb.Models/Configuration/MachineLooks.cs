// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;

namespace AgOpenWeb.Models.Configuration;

/// <summary>
/// How the machines are drawn on the 3D map (js/machines.js): the make of the vehicle and the kind of implement, kept with
/// their profiles. Empty: by the profile's name. The names are the page's.
/// </summary>
public static class MachineLooks
{
    public static readonly string[] Vehicles = { "aog", "case", "challenger", "claas", "deutz", "fendt", "holder", "jcb", "johndeere", "kubota", "landini", "massey", "newholland", "same", "steyr", "ursus", "valtra",
        "selfsprayer" };   // no make: a machine of its own kind
    public static readonly string[] Tools = { "general", "plough", "cultivator", "subsoiler", "disc", "seedbed", "powerharrow", "tiller", "striptill", "roller",
        "seeder", "planter", "potato", "weeder", "hoe", "sprayer", "spreader", "slurry", "manure", "mower", "mulcher", "rake", "baler", "header", "corn", "lifter" };

    /// <summary>The name if it is one of them, otherwise empty.</summary>
    public static string Known(string[] all, string? look) => look != null && all.Contains(look) ? look : "";

    /// <summary>AgOpenGPS's brand (setBrand_TBrand, _HBrand, _WDBrand by the vehicle's type): its own picture chooses nothing here.</summary>
    public static string FromAgOpenGps(string? brand)
    {
        string look = (brand ?? "").Trim().ToLowerInvariant();
        return look == "agopengps" ? "" : Known(Vehicles, look);
    }
}
