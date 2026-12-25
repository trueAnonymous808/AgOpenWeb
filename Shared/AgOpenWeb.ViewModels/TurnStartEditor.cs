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

/// <summary>Where the U-turns start, from the Draw AB window: put on the field's boundary and saved with the
/// field. It has no state; called on the UI thread, which owns the field.</summary>
public static class TurnStartEditor
{
    private const int Most = 50;

    /// <summary>The page's JSON, <c>[[aE,aN,bE,bN],...]</c>, or null when any of it is not as it should be.</summary>
    public static IReadOnlyList<TurnStart>? Parse(string json)
    {
        try
        {
            var lines = JsonSerializer.Deserialize<double[][]>(json);
            return lines == null || lines.Length > Most || lines.Any(l => l is not { Length: 4 } || !l.All(double.IsFinite)) ? null
                : lines.Select(l => new TurnStart(new Vec2(l[0], l[1]), new Vec2(l[2], l[3]))).ToList();
        }
        catch (JsonException) { return null; }
    }

    public static void Apply(MainViewModel vm, IReadOnlyList<TurnStart> starts)
    {
        var field = vm.State.Field.ActiveField;
        if (!vm.IsFieldOpen || field == null || vm.State.Field.CurrentBoundary is not { IsValid: true } boundary)
        {
            vm.ReportFailure("Load a field with a boundary first");
            return;
        }
        boundary.TurnStarts = starts;
        if (field.Boundary != null) field.Boundary.TurnStarts = starts;
        try
        {
            GeoJsonFieldService.SaveTurnStarts(field.DirectoryPath, starts);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException)
        {
            vm.ReportFailure("The turn lines could not be saved with the field");
            return;
        }
        vm.StatusMessage = starts.Count == 0 ? "The turns start at the edge of the field again" : "The turns start at the marked lines";
    }
}
