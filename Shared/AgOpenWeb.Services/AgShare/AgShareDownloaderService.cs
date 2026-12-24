// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using Newtonsoft.Json;
using AgOpenWeb.Models;
using AgOpenWeb.Models.AgShare;
using AgOpenWeb.Models.Base;
using TrackModel = AgOpenWeb.Models.Track.Track;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.GeoJson;

namespace AgOpenWeb.Services.AgShare
{
    /// <summary>
    /// Service for downloading field data from AgShare cloud service.
    /// </summary>
    public class AgShareDownloaderService(AgShareClient agShareClient)
    {
        /// <summary>A cloud field's name as a folder's: without the characters a folder cannot have, never out of the fields folder.</summary>
        public static string FolderName(string? name)
        {
            string safe = string.Concat((name ?? "").Split(BadInNames)).Trim().TrimEnd('.', ' ');
            return safe.Length > 0 ? safe : "AgShare";
        }
        // (Windows' own list on every system: a field copied to a stick must open there too)
        private static readonly char[] BadInNames = "<>:\"/\\|?*".Concat(Enumerable.Range(0, 32).Select(i => (char)i)).ToArray();

        /// <summary>The folder for a downloaded field: the one that has it already, else a new one. Another field of the same
        /// name is never written over.</summary>
        public static string FolderFor(string fieldsDirectory, string? name, Guid id)
        {
            string dir = Path.Combine(fieldsDirectory, FolderName(name));
            for (int n = 2; HasLocalField(dir, Guid.Empty) && !IsField(dir, id); n++)
                dir = Path.Combine(fieldsDirectory, FolderName(name) + " (" + n + ")");
            return dir;
        }

        private static bool IsField(string dir, Guid id)
        {
            string path = Path.Combine(dir, "agshare.txt");
            return File.Exists(path) && Guid.TryParse(File.ReadAllText(path).Trim(), out Guid here) && here == id;
        }

        /// <summary>
        /// Downloads a field and saves it to disk. Not over the field that is open: closing it would write the old one back.
        /// </summary>
        public async Task<(bool success, string message)> DownloadAndSaveAsync(Guid fieldId, string fieldsDirectory, string? openField = null)
        {
            try
            {
                string json = await agShareClient.DownloadFieldAsync(fieldId);
                var dto = JsonConvert.DeserializeObject<AgShareFieldDto>(json);
                var model = AgShareFieldParser.Parse(dto!);
                string fieldDir = FolderFor(fieldsDirectory, model.Name, fieldId);
                if (string.Equals(Path.GetFileName(fieldDir), openField, StringComparison.OrdinalIgnoreCase))
                    return (false, "Close the field first");
                await FieldFileWriter.WriteAllFilesAsync(model, fieldDir);
                return (true, "Download successful");
            }
            catch (Exception ex)
            {
                return (false, $"Download failed: {ex.GetType().Name} - {ex.Message}");
            }
        }

        /// <summary>
        /// Retrieves a list of user-owned fields
        /// </summary>
        public async Task<List<AgShareGetOwnFieldDto>> GetOwnFieldsAsync()
        {
            return await agShareClient.GetOwnFieldsAsync();
        }

        /// <summary>
        /// Downloads a field DTO for preview only
        /// </summary>
        public async Task<AgShareFieldDto?> DownloadFieldPreviewAsync(Guid fieldId)
        {
            string json = await agShareClient.DownloadFieldAsync(fieldId);
            return JsonConvert.DeserializeObject<AgShareFieldDto>(json);
        }

        /// <summary>
        /// Downloads all user fields with progress reporting
        /// </summary>
        public async Task<(int Downloaded, int Skipped)> DownloadAllAsync(
            string fieldsDirectory,
            bool forceOverwrite = false,
            IProgress<int>? progress = null,
            string? openField = null)
        {
            var fields = await GetOwnFieldsAsync();
            int skipped = 0, downloaded = 0;

            foreach (var field in fields)
            {
                string dir = Path.Combine(fieldsDirectory, FolderName(field.Name));

                if ((HasLocalField(dir, field.Id) && !forceOverwrite) || string.Equals(Path.GetFileName(dir), openField, StringComparison.OrdinalIgnoreCase))
                {
                    skipped++;
                }
                else
                {
                    var preview = await DownloadFieldPreviewAsync(field.Id);
                    if (preview != null)
                    {
                        var model = AgShareFieldParser.Parse(preview);
                        await FieldFileWriter.WriteAllFilesAsync(model, dir);
                        downloaded++;
                    }
                }

                progress?.Report(downloaded + skipped);
            }

            return (downloaded, skipped);
        }

        /// <summary>
        /// Whether the folder already holds a field: this one, or another of the same name (made here and never
        /// shared, for instance). Only "force overwrite" may replace that one's boundary, lines and origin.
        /// </summary>
        public static bool HasLocalField(string dir, Guid id)
        {
            if (File.Exists(Path.Combine(dir, "field.geojson")) || File.Exists(Path.Combine(dir, "Field.txt"))) return true;
            string agsharePath = Path.Combine(dir, "agshare.txt");
            try
            {
                return File.Exists(agsharePath) && Guid.TryParse(File.ReadAllText(agsharePath).Trim(), out Guid guid) && guid == id;
            }
            catch (IOException)
            {
                return true;
            }
        }
    }

    /// <summary>
    /// Writes a downloaded LocalFieldModel into a field folder: field.geojson for the field
    /// itself, plus the per-feature files AgOpenWeb still keeps in AgOpenGPS formats.
    /// </summary>
    public static class FieldFileWriter
    {
        /// <summary>
        /// Writes all files required for a field
        /// </summary>
        public static async Task WriteAllFilesAsync(LocalFieldModel field, string fieldDir)
        {
            if (!Directory.Exists(fieldDir))
                Directory.CreateDirectory(fieldDir);

            await WriteAgShareIdAsync(fieldDir, field.FieldId);
            WriteFieldGeoJson(fieldDir, field.Origin, field.Boundaries);
            GeoJsonFieldService.SaveTracks(fieldDir, ToTracks(field.AbLines));
            // Flags, headland lines, contours and the applied area are local work, not part of
            // what AgShare stores, so a re-download leaves them alone (AgOpenGPS #1203).
        }

        /// <summary>
        /// Writes agshare.txt with the field ID
        /// </summary>
        private static async Task WriteAgShareIdAsync(string fieldDir, Guid fieldId)
        {
            await File.WriteAllTextAsync(Path.Combine(fieldDir, "agshare.txt"), fieldId.ToString());
        }

        /// <summary>
        /// Writes the origin and boundary rings to field.geojson. A re-download over an existing
        /// field replaces those and keeps the rest (headland, background image); with no rings
        /// in the download the existing boundary stays. An earlier download still in AgOpenGPS
        /// files is imported first, so it can't win over this one on the next open.
        /// </summary>
        private static void WriteFieldGeoJson(string fieldDir, Wgs84 origin, List<List<LocalPoint>>? boundaries)
        {
            var fields = new FieldService();
            Field field;
            try
            {
                field = fields.LoadField(fieldDir);
            }
            catch (FileNotFoundException)
            {
                field = new Field { Name = Path.GetFileName(fieldDir), CreatedDate = DateTime.Now };
            }
            field.DirectoryPath = fieldDir;
            field.Origin = new Position { Latitude = origin.Latitude, Longitude = origin.Longitude };
            field.LastModifiedDate = DateTime.Now;

            if (boundaries is { Count: > 0 })
            {
                var boundary = field.Boundary ?? new Boundary();
                boundary.OuterBoundary = null;
                boundary.InnerBoundaries.Clear();
                for (int i = 0; i < boundaries.Count; i++)
                {
                    var polygon = new BoundaryPolygon();
                    foreach (var pt in BoundaryUtils.WithHeadings(ConvertToVec3List(boundaries[i])))
                        polygon.Points.Add(new BoundaryPoint(pt.Easting, pt.Northing, pt.Heading));
                    polygon.UpdateBounds();
                    if (i == 0)
                        boundary.OuterBoundary = polygon;
                    else
                    {
                        // Holes were written drive-through, as before.
                        polygon.IsDriveThrough = true;
                        boundary.InnerBoundaries.Add(polygon);
                    }
                }
                field.Boundary = boundary;
            }

            fields.SaveField(field);
        }

        /// <summary>
        /// The downloaded AB lines and curves as tracks. They replace the field's tracks, as the
        /// download always replaced its track file.
        /// </summary>
        private static List<TrackModel> ToTracks(List<AbLineLocal> abLines)
        {
            var tracks = new List<TrackModel>();
            foreach (var ab in abLines)
            {
                var track = new TrackModel { Name = ab.Name ?? "Unnamed", IsVisible = true };
                if (ab.CurvePoints is { Count: > 1 })
                {
                    track.Type = TrackType.Curve;
                    track.Points = ab.CurvePoints.Select(p => new Vec3(p.Easting, p.Northing, p.Heading)).ToList();
                }
                else
                {
                    track.Type = TrackType.ABLine;
                    track.Points = new List<Vec3>
                    {
                        new(ab.PtA.Easting, ab.PtA.Northing, ab.Heading),
                        new(ab.PtB.Easting, ab.PtB.Northing, ab.Heading),
                    };
                }
                tracks.Add(track);
            }
            return tracks;
        }

        /// <summary>
        /// Helper to convert LocalPoint list to Vec3 list
        /// </summary>
        private static List<Vec3> ConvertToVec3List(List<LocalPoint> points)
        {
            var result = new List<Vec3>();
            foreach (var pt in points)
            {
                result.Add(pt);
            }
            return result;
        }
    }
}
