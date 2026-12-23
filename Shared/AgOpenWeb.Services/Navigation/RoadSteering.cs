// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Threading;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Services.PathPlanning;

namespace AgOpenWeb.Services.Navigation;

/// <summary>
/// EXPERIMENTAL: what AutoSteer follows while a road route is navigated (AgOpenGPS FormGPS.RouteSteer): the route moved into the
/// right-hand lane, its corners rounded, up to 15 km/h, on an RTK fix only, never in reverse and not on the last metres. The
/// operator allows it for one trip and then engages AutoSteer as on any line; whatever stops it switches AutoSteer off, and it
/// never takes the wheel back by itself. Speed and brakes stay with the driver.
/// <para><b>Thread.</b> Made and set on the host loop, followed on the GPS cycle.</para>
/// </summary>
public sealed class RoadSteering : IPathGuide
{
    private readonly RouteGuide _guide;
    private double _roadOffset, _trackOffset, _lastOff, _lookAhead, _speed;
    private double _lat, _lon;
    private bool _reversing, _rtk;
    private LocalPlane? _plane;
    private int _block = (int)SteerBlock.NoRoute;

    public RoadSteering(Route route, double roadOffsetM, double trackOffsetM)
    {
        _guide = new RouteGuide(route);
        SetOffsets(roadOffsetM, trackOffsetM);
    }

    /// <summary>Metres right (+) or left (-) of the mapped line, on roads and on field tracks.</summary>
    public void SetOffsets(double roadM, double trackM)
    {
        Volatile.Write(ref _roadOffset, RouteSteer.ClampOffset(roadM));
        Volatile.Write(ref _trackOffset, RouteSteer.ClampOffset(trackM));
    }

    /// <summary>Why it could not steer at the last fix; None when it can.</summary>
    public SteerBlock Block => (SteerBlock)Volatile.Read(ref _block);

    /// <summary>How far off its line the tractor was at the last fix (m), for the look-ahead.</summary>
    public double LastOffM => _lastOff;

    /// <summary>The fix the next <see cref="Follow"/> is for.</summary>
    public void SetFix(LocalPlane? plane, double lat, double lon, double speedKmh, bool reversing, bool rtk, double lookAheadM)
    {
        (_plane, _lat, _lon, _speed, _reversing, _rtk, _lookAhead) = (plane, lat, lon, speedKmh, reversing, rtk, lookAheadM);
    }

    public string EndReason => Block switch
    {
        SteerBlock.TooFast => OperatorText.Say("AutoSteer disengaged - faster than 15 km/h on the road").Wire,
        SteerBlock.OffRoute => OperatorText.Say("AutoSteer disengaged - too far from the route").Wire,
        SteerBlock.Reversing => OperatorText.Say("AutoSteer disengaged - reversing on the route").Wire,
        SteerBlock.NearArrival => OperatorText.Say("AutoSteer disengaged - almost at the destination").Wire,
        SteerBlock.NoRtk => OperatorText.Say("AutoSteer disengaged - no RTK fix on the road").Wire,
        _ => OperatorText.Say("AutoSteer disengaged - no route").Wire,
    };

    public RecordedPathFollower.Steer? Follow(double e, double n, double headingRad, double wheelbase, double maxSteerDegrees)
    {
        if (_plane is not { } plane) return Stop(SteerBlock.NoRoute);
        var state = _guide.Update(_lat, _lon);
        List<NavPoint> points = _guide.Route.Points;
        List<RoadClass> legs = _guide.Route.Legs;

        // the route near the tractor in local metres: one point behind, then ahead until well past the look-ahead
        int first = Math.Max(0, state.Segment - 1);
        var east = new List<double>();
        var north = new List<double>();
        double reach = Math.Max(RouteSteer.MinLookAheadM, _lookAhead) + 30, run = 0;
        for (int i = first; i < points.Count; i++)
        {
            GeoCoord g = plane.ConvertWgs84ToGeoCoord(new Wgs84(points[i].Lat, points[i].Lon));
            if (east.Count > 0 && i > state.Segment + 1)
                run += Math.Sqrt((g.Easting - east[^1]) * (g.Easting - east[^1]) + (g.Northing - north[^1]) * (g.Northing - north[^1]));
            else if (i == state.Segment + 1)
                run += Math.Sqrt((g.Easting - e) * (g.Easting - e) + (g.Northing - n) * (g.Northing - n));
            east.Add(g.Easting);
            north.Add(g.Northing);
            if (run > reach) break;
        }

        // roads are mapped on their centre line: drive in the right-hand lane; junctions are sharp points: drive them as arcs
        double road = Volatile.Read(ref _roadOffset), track = Volatile.Read(ref _trackOffset);
        var offsets = new List<double>();
        for (int k = 0; k + 1 < east.Count; k++)
            offsets.Add(first + k < legs.Count ? RouteSteer.LaneOffset(legs[first + k], road, track) : 0);
        RouteSteer.OffsetRight(east, north, offsets, out double[] laneE, out double[] laneN);
        RouteSteer.RoundCorners(laneE, laneN, RouteSteer.CornerRadius(wheelbase, maxSteerDegrees), out List<double> pathE, out List<double> pathN);
        SteerResult r = RouteSteer.PurePursuit(pathE, pathN, e, n, headingRad, _lookAhead, wheelbase, maxSteerDegrees);
        _lastOff = r.CrossTrackM;

        SteerBlock block = RouteSteer.Check(_guide.Route, state.Segment, r.CrossTrackM, _speed, _reversing, state.RemainingM);
        if (block == SteerBlock.None && !_rtk) block = SteerBlock.NoRtk;
        if (block != SteerBlock.None) return Stop(block);
        Volatile.Write(ref _block, (int)SteerBlock.None);
        return new RecordedPathFollower.Steer(r.AngleDeg, r.CrossTrackM, r.GoalE, r.GoalN);
    }

    private RecordedPathFollower.Steer? Stop(SteerBlock block)
    {
        Volatile.Write(ref _block, (int)block);
        return null;
    }
}
