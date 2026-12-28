// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.ViewModels;

/// <summary>The lines the U-turns keep to, from the Draw AB window and the buttons beside the turn: put on the field's
/// boundary and saved with the field. It has no state; called on the UI thread, which owns the field.</summary>
public static class TurnLimitEditor
{
    private const int Most = 50;

    /// <summary>The page's JSON, <c>[[aE,aN,bE,bN],...]</c>, a line's own distance fifth where it has one; null when any of it
    /// is not as it should be.</summary>
    public static IReadOnlyList<TurnLimit>? Parse(string json)
    {
        try
        {
            var lines = JsonSerializer.Deserialize<double[][]>(json);
            return lines == null || lines.Length > Most || lines.Any(l => l is not { Length: 4 or 5 } || !l.All(double.IsFinite)) ? null
                : lines.Select(l => new TurnLimit(new Vec2(l[0], l[1]), new Vec2(l[2], l[3]), l.Length > 4 ? TurnLimit.Kept(l[4]) : null)).ToList();
        }
        catch (JsonException) { return null; }
    }

    public static void Apply(MainViewModel vm, IReadOnlyList<TurnLimit> limits)
    {
        var field = vm.State.Field.ActiveField;
        if (!vm.IsFieldOpen || field == null || vm.State.Field.CurrentBoundary is not { IsValid: true } boundary)
        {
            vm.ReportFailure("Load a field with a boundary first");
            return;
        }
        boundary.TurnLimits = limits;
        if (field.Boundary != null) field.Boundary.TurnLimits = limits;
        try
        {
            GeoJsonFieldService.SaveTurnLimits(field.DirectoryPath, limits);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            vm.ReportFailure("The turn lines could not be saved with the field");
            return;
        }
        vm.StatusMessage = limits.Count == 0 ? "The U-turns keep to the edge of the field again" : "The U-turns keep to the marked lines";
    }
}
