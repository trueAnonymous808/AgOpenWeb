// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace AgOpenWeb.Services.Navigation
{
    // Turns the answer of the OpenStreetMap Overpass API (every way tagged "highway" around a point, with its nodes)
    // into the road network a tractor may use.
    public static class OverpassParser
    {
        /// <summary>
        /// The radius of the road map downloaded for a trip (round its middle): the trip's own surroundings with 3 km to
        /// spare, at least 5 km - not the whole default circle, as the server's time grows with the area.
        /// </summary>
        public static double TripRadiusKm(double tripKm)
        {
            return System.Math.Max(5, tripKm / 2 + 3);
        }

        /// <summary>The Overpass query for the roads within radiusKm of a point.</summary>
        public static string Query(double lat, double lon, double radiusKm)
        {
            // only the road types a tractor uses (footways, cycleways and the like are most of a town's ways), the ways
            // with their tags and node lists, then their nodes without tags: a fraction of the size of everything
            var inv = CultureInfo.InvariantCulture;
            return "[out:json][timeout:300];way[\"highway\"~\"^(primary|primary_link|secondary|secondary_link|tertiary|tertiary_link|" +
                "unclassified|residential|living_street|service|track|road)$\"](around:" + ((int)(radiusKm * 1000)).ToString(inv) + "," +
                lat.ToString(inv) + "," + lon.ToString(inv) + ");out body qt;>;out skel qt;";
        }

        public static RoadNetwork Parse(string json, double centreLat, double centreLon, double radiusKm)
        {
            var net = new RoadNetwork(centreLat, centreLon, radiusKm);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("elements", out JsonElement elements) || elements.ValueKind != JsonValueKind.Array) return net;

            // nodes first (the answer lists them after the ways), then the ways through them
            foreach (JsonElement e in elements.EnumerateArray())
            {
                if (Text(e, "type") != "node") continue;
                net.AddNode(e.GetProperty("id").GetInt64(), e.GetProperty("lat").GetDouble(), e.GetProperty("lon").GetDouble());
            }
            foreach (JsonElement e in elements.EnumerateArray())
            {
                if (Text(e, "type") != "way" || !e.TryGetProperty("tags", out JsonElement tags)) continue;
                string highway = Text(tags, "highway");
                if (!TractorProfile.IsAllowed(highway)) continue;

                string oneway = Text(tags, "oneway");
                bool isOneway = oneway == "yes" || oneway == "1" || oneway == "true";
                bool reversed = oneway == "-1";
                var ids = new List<long>();
                foreach (JsonElement id in e.GetProperty("nodes").EnumerateArray()) ids.Add(id.GetInt64());
                if (reversed) ids.Reverse();
                net.AddWay(ids, TractorProfile.ClassOf(highway), isOneway || reversed, Text(tags, "name") ?? Text(tags, "ref"));
            }
            return net.Compact();
        }

        private static string Text(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
    }
}
