// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AgOpenWeb.Services.SmartSteering
{
    /// <summary>
    /// Which RTK base a field was last worked with. Every base gives positions as good as its own surveyed place: with
    /// another one (or the same one surveyed again) the whole field, its lines and boundary, lies some centimetres to
    /// decimetres elsewhere, and new passes do not fit the worked ones. Pure logic; the field keeps one line of text.
    /// </summary>
    public sealed class BaseWatch
    {
        public const double SameM = 0.03;      // the same base, not surveyed again
        public const int SettledReports = 3;   // AgIO tells every 5 s: the receiver has gone over to the new corrections

        private string field;
        private double seenLat = double.NaN, seenLon = double.NaN;
        private int reports;

        /// <summary>The base the open field was last worked with (degrees); NaN: not known.</summary>
        public double FieldLat { get; private set; } = double.NaN;
        public double FieldLon { get; private set; } = double.NaN;

        /// <summary>After a change: how far the new base is from the one before (m).</summary>
        public double MovedM { get; private set; }

        /// <summary>The line Report asks to be kept with the field.</summary>
        public string Line => FieldLat.ToString("R", CultureInfo.InvariantCulture) + ";" + FieldLon.ToString("R", CultureInfo.InvariantCulture);

        public enum Result { Nothing, Keep, Changed }

        /// <summary>
        /// One report of the base in use. fieldName: the open field, null when none; readLine: the field's kept line (null:
        /// none), asked for once a field. Keep: the line is to be written; Changed: that too, and the driver told.
        /// </summary>
        public Result Report(double lat, double lon, bool rtkFixed, string fieldName, Func<string> readLine)
        {
            if (string.IsNullOrEmpty(fieldName))
            {
                field = null;
                return Result.Nothing;
            }
            if (fieldName != field)
            {
                Load(readLine());
                field = fieldName;
            }
            if (!(Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180)) return Result.Nothing;
            if (!(DistanceM(seenLat, seenLon, lat, lon) <= SameM)) reports = 0;
            seenLat = lat;
            seenLon = lon;
            if (!rtkFixed)
            {
                reports = 0;
                return Result.Nothing;
            }
            if (++reports < SettledReports) return Result.Nothing;

            double moved = DistanceM(FieldLat, FieldLon, lat, lon);
            if (moved <= SameM) return Result.Nothing;
            bool known = !double.IsNaN(moved);
            FieldLat = lat;
            FieldLon = lon;
            MovedM = known ? moved : 0;
            return known ? Result.Changed : Result.Keep;
        }

        private void Load(string line)
        {
            FieldLat = FieldLon = double.NaN;
            string[] p = (line ?? "").Split(';');
            if (p.Length != 2 || !double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                || !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)) return;
            FieldLat = lat;
            FieldLon = lon;
        }

        /// <summary>Metres between two places; NaN when one is not known.</summary>
        public static double DistanceM(double lat1, double lon1, double lat2, double lon2)
        {
            const double R = 6371000, Rad = Math.PI / 180;
            double n = (lat2 - lat1) * Rad, e = (lon2 - lon1) * Rad * Math.Cos((lat1 + lat2) / 2 * Rad);
            return R * Math.Sqrt(n * n + e * e);
        }
    }
    /// <summary>
    /// A curve or boundary being recorded while the RTK fix is away: told once for each time it goes, not for a blink.
    /// Pure logic.
    /// </summary>
    public sealed class WeakRecording
    {
        public const double WeakS = 2;    // away so long before it is told
        public const double GoodS = 5;    // back so long before it is told again

        private double weakSinceT = double.NaN, goodSinceT = double.NaN;
        private bool told;

        /// <summary>One fix; true: tell the driver now.</summary>
        public bool Step(double t, bool recording, bool weak)
        {
            if (!recording)
            {
                told = false;
                weakSinceT = goodSinceT = double.NaN;
                return false;
            }
            if (weak)
            {
                goodSinceT = double.NaN;
                if (double.IsNaN(weakSinceT)) weakSinceT = t;
                if (told || t - weakSinceT < WeakS) return false;
                told = true;
                return true;
            }
            weakSinceT = double.NaN;
            if (double.IsNaN(goodSinceT)) goodSinceT = t;
            if (t - goodSinceT >= GoodS) told = false;
            return false;
        }
    }
}
