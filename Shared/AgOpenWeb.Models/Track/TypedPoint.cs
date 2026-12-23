// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;

namespace AgOpenWeb.Models;

/// <summary>A point the operator types as latitude and longitude (Quick AB "By Coordinates").</summary>
public static class TypedPoint
{
    private const double MaxDistance = 100_000; // m from the field's origin

    /// <summary>The point in the field's local plane; null when it is good, else what to tell the operator.</summary>
    public static string? ToLocal(LocalPlane? plane, double lat, double lon, out GeoCoord local)
    {
        local = default;
        if (!double.IsFinite(lat) || lat < -90 || lat > 90)
            return OperatorText.Say("Invalid latitude (must be -90 to 90)").Wire;
        if (!double.IsFinite(lon) || lon < -180 || lon > 180)
            return OperatorText.Say("Invalid longitude (must be -180 to 180)").Wire;
        if (plane == null)
            return OperatorText.Say("Open a field first").Wire;
        var point = plane.ConvertWgs84ToGeoCoord(new Wgs84(lat, lon));
        // Latitude and longitude the wrong way round put the point thousands of km away.
        if (!(Math.Sqrt(point.Easting * point.Easting + point.Northing * point.Northing) <= MaxDistance))
            return OperatorText.Say("That point is more than 100 km from the field: check the latitude and longitude").Wire;
        local = point;
        return null;
    }

    /// <summary>A heading (0 to 360) to the tenth a line's name shows: 359.98 is 0, not "360".</summary>
    public static double ShownDegrees(double deg) => Math.Round(deg, 1) % 360;
}
