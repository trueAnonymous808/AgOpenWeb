// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Fields;

/// <summary>
/// A boundary still being driven, kept in the field's folder until it is finished: after a power
/// cut the recording goes on from its end instead of from the beginning (AgOpenGPS
/// BoundaryDraftFiles). One file for the outer boundary, one for an inner one.
/// </summary>
public static class BoundaryDraftFiles
{
    public static string PathOf(string fieldFolder, BoundaryType type) =>
        Path.Combine(fieldFolder, type == BoundaryType.Inner ? "boundary-draft-inner.txt" : "boundary-draft.txt");

    public static void Save(string fieldFolder, BoundaryType type, IReadOnlyList<BoundaryPoint> points)
    {
        if (!Directory.Exists(fieldFolder)) return;   // the field was deleted meanwhile: not made again
        var text = new StringBuilder(points.Count * 32);
        foreach (var p in points)
            text.Append(CultureInfo.InvariantCulture, $"{p.Easting:0.000},{p.Northing:0.000},{p.Heading:0.00000}\n");
        AtomicJsonFile.WriteAtomic(PathOf(fieldFolder, type), text.ToString());
    }

    /// <summary>The points kept; none: empty. A line that cannot be read is left out.</summary>
    public static List<BoundaryPoint> Load(string fieldFolder, BoundaryType type)
    {
        var points = new List<BoundaryPoint>();
        string path = PathOf(fieldFolder, type);
        if (!File.Exists(path)) return points;
        foreach (string line in File.ReadLines(path))
        {
            string[] w = line.Split(',');
            if (w.Length == 3 && Number(w[0], out double e) && Number(w[1], out double n) && Number(w[2], out double h))
                points.Add(new BoundaryPoint(e, n, h));
        }
        return points;

        static bool Number(string s, out double v) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    }

    public static void Delete(string fieldFolder, BoundaryType type)
    {
        string path = PathOf(fieldFolder, type);
        File.Delete(path + AtomicJsonFile.BackupSuffix);
        File.Delete(path);
    }
}
