// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace AgOpenWeb.Services.Navigation
{
    public class Destination
    {
        public string Name;
        public double Lat;
        public double Lon;
        public double DistanceKm;   // straight line from where the tractor was when the list was made

        /// <summary>
        /// A search result only to the street or the village (the map has no house number there): the driver pins
        /// the exact place on the map.
        /// </summary>
        public bool Approximate;
    }

    // The places an address search finds, and a typed position.
    public static class Destinations
    {
        /// <summary>The OpenStreetMap Nominatim address search for a query, with results in the given language.</summary>
        public static string NominatimUrl(string query, string language)
        {
            return "https://nominatim.openstreetmap.org/search?q=" + Uri.EscapeDataString(query ?? "") +
                "&format=jsonv2&limit=8&accept-language=" + Uri.EscapeDataString(language ?? "en");
        }

        /// <summary>"46.25, 20.15", "46,25 20,15" or "46.25;20.15": a point; anything else: null.</summary>
        public static Destination ParseCoordinates(string text)
        {
            var numbers = System.Text.RegularExpressions.Regex.Matches(text, @"-?\d+(?:[.,]\d+)?");
            if (numbers.Count != 2) return null;
            string rest = System.Text.RegularExpressions.Regex.Replace(text, @"-?\d+(?:[.,]\d+)?", "");
            if (rest.Trim(' ', ',', ';', '\t').Length > 0) return null;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (!double.TryParse(numbers[0].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, inv, out double lat)) return null;
            if (!double.TryParse(numbers[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float, inv, out double lon)) return null;
            if (Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return null;
            return new Destination { Name = lat.ToString("0.00000", inv) + ", " + lon.ToString("0.00000", inv), Lat = lat, Lon = lon };
        }

        public static List<Destination> ParseNominatim(string json)
        {
            var result = new List<Destination>();
            using var doc = JsonDocument.Parse(json);
            foreach (JsonElement place in doc.RootElement.EnumerateArray())
            {
                // place_rank 30: a house or a building; less: a street (26), a village, a region...
                bool ranked = place.TryGetProperty("place_rank", out JsonElement rank) && rank.ValueKind == JsonValueKind.Number;
                result.Add(new Destination
                {
                    Name = place.GetProperty("display_name").GetString(),
                    Lat = double.Parse(place.GetProperty("lat").GetString(), CultureInfo.InvariantCulture),
                    Lon = double.Parse(place.GetProperty("lon").GetString(), CultureInfo.InvariantCulture),
                    Approximate = ranked && rank.GetInt32() < 30
                });
            }
            return result;
        }
    }
}
