// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using VehicleState = AgOpenWeb.Models.State.VehicleState;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Navigation;

/// <summary>
/// Road navigation while no field is open (AgOpenGPS FormGPS.Navigation): the way to a saved field, an address or a point on the
/// map, planned on a road map kept on this computer, followed fix by fix. Nothing of it runs while a field is open.
/// <para><b>What goes out.</b> Only on the operator's word: the road map's download tells the OpenStreetMap Overpass server the
/// middle and the size of the area, the address search tells Nominatim the text typed. Neither gets anything about the operator.</para>
/// <para><b>Thread.</b> The host loop; downloads and planning run on the thread pool and hand their result back to it.
/// <see cref="StateJson"/> and <see cref="RouteJson"/> may be read from anywhere.</para>
/// </summary>
public sealed class RoadNavigationService
{
    public const string RoadFileName = "roads.bin";
    /// <summary>The radius of a road map downloaded on its own: about 6 MB and a minute or two in the countryside.</summary>
    public const double RoadMapRadiusKm = 20;
    /// <summary>The farthest destination in a straight line: the map server gives up on much larger areas.</summary>
    public const double MaxTripKm = 100;
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(250);

    /// <summary>Off a route no other can be found from, it is looked for again this often.</summary>
    internal long ReplanEveryMs { get; set; } = 5000;

    private const string OverpassUrl = "https://overpass-api.de/api/interpreter";

    private readonly VehicleState _vehicle;
    private readonly FieldState _field;
    private readonly IGpsPipelineService _pipeline;
    private readonly IPersistentStateService _persistent;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<RoadNavigationService> _logger;
    private readonly IUiTimer _timer;
    private readonly HttpClient _http;
    private readonly string _roadFile;

    private RoadNetwork? _roads;
    private bool _roadsLoaded, _loading, _downloading, _planning, _searching, _waitsForRoads, _asksForMap;
    private Destination? _destination;
    private RouteGuide? _guide;
    private GuideState? _guideState;
    private RoadSteering? _steering;
    private bool _armed;
    private long _plannedAt;
    private double _lastLat, _lastLon;
    private volatile string? _progress;   // what the download shows: "" waiting for the server, else the MB so far
    private List<Destination>? _found;
    private object? _drawnGuide, _drawnPlane;
    private volatile string _stateJson = "{}", _routeJson = "[]";

    public RoadNavigationService(VehicleState vehicle, FieldState field, IGpsPipelineService pipeline, IPersistentStateService persistent,
        IUiDispatcher dispatcher, IUiTimerFactory timers, ILogger<RoadNavigationService> logger)
        : this(vehicle, field, pipeline, persistent, dispatcher, timers, logger, null, null) { }

    internal RoadNavigationService(VehicleState vehicle, FieldState field, IGpsPipelineService pipeline, IPersistentStateService persistent,
        IUiDispatcher dispatcher, IUiTimerFactory timers, ILogger<RoadNavigationService> logger, HttpMessageHandler? handler, string? folder)
    {
        _vehicle = vehicle;
        _field = field;
        _pipeline = pipeline;
        _persistent = persistent;
        _dispatcher = dispatcher;
        _logger = logger;
        _http = new HttpClient(handler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate })
        {
            Timeout = TimeSpan.FromSeconds(330),   // the query may take up to its own 300 s
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AgOpenWeb");
        _roadFile = Path.Combine(folder ?? Path.Combine(AppDataRoot.Documents, "Navigation"), RoadFileName);
        _timer = timers.Create();
        _timer.Interval = Every;
        _timer.Tick += (_, _) => Tick();
        Publish();
    }

    /// <summary>What the operator is told (an <see cref="OperatorText"/> as the toast carries it).</summary>
    public event Action<string>? Told;

    /// <summary>AutoSteer may, or may no longer, follow the route.</summary>
    public event Action<bool>? SteeringAllowed;

    /// <summary>The panel's and the bar's state, and the route's line in local metres, as the page reads them.</summary>
    public string StateJson => _stateJson;
    public string RouteJson => _routeJson;

    public bool IsNavigating => _destination != null;
    public bool Armed => _armed;
    internal GuideState? Guide => _guideState;
    internal RoadNetwork? Roads => _roads;

    private bool FieldOpen => _field.ActiveField != null;
    private bool HasFix => _vehicle.FixQuality > 0 && (_vehicle.Latitude != 0 || _vehicle.Longitude != 0);
    private (double Lat, double Lon) Here => (_vehicle.Latitude, _vehicle.Longitude);

    public void Start() => _timer.Start();

    public void Stop()
    {
        _timer.Stop();
        StopNavigation();
    }

    // ---- what the page asks for ----

    /// <summary>The panel was opened: read the stored road map, once.</summary>
    public void Open()
    {
        LoadRoads();
        Publish();
    }

    /// <summary>Looks for an address (or reads a typed position); the finds show in the panel.</summary>
    public async Task SearchAsync(string text, string language)
    {
        text = text.Trim();
        if (text.Length == 0 || _searching) return;
        if (Destinations.ParseCoordinates(text) is { } point)
        {
            _found = new List<Destination> { point };
            Publish();
            return;
        }
        _searching = true;
        _found = null;
        Publish();
        List<Destination>? found = null;
        try
        {
            string json = await _http.GetStringAsync(Destinations.NominatimUrl(text, language)).ConfigureAwait(false);
            found = Destinations.ParseNominatim(json);
        }
        catch (Exception ex)
        {
            _logger.LogInformation("Address search failed: {Kind}", ex.GetType().Name);   // not the text: it is an address
        }
        _dispatcher.Post(() =>
        {
            _searching = false;
            _found = found;
            if (found == null) Tell(OperatorText.Say("Address search failed: no internet?"));
            else if (found.Count == 0) Tell(OperatorText.Say("No such address found"));
            Publish();
        });
    }

    /// <summary>Starts guiding to a destination; asks for the road map first when the stored one does not cover the trip.</summary>
    public void Go(Destination destination)
    {
        if (FieldOpen) { Tell(OperatorText.Say("Close the field first: road navigation works without one")); return; }
        if (!HasFix) { Tell(OperatorText.Say("Navigation needs a GPS position")); return; }
        if (!double.IsFinite(destination.Lat) || !double.IsFinite(destination.Lon) || Math.Abs(destination.Lat) > 90 || Math.Abs(destination.Lon) > 180) return;
        if (RoadNetwork.DistanceM(Here.Lat, Here.Lon, destination.Lat, destination.Lon) > MaxTripKm * 1000)
        {
            Tell(OperatorText.Say("The destination is too far: at most {km} km in a straight line", OperatorText.Words("km", MaxTripKm.ToString("F0", CultureInfo.InvariantCulture))));
            return;
        }
        StopNavigation();   // the old route must not be followed, steered or "arrived at" while the new one is planned
        _destination = destination;
        _found = null;
        if (_loading) { _waitsForRoads = true; Publish(); return; }
        LoadRoads();
        if (_loading) _waitsForRoads = true;
        else PlanOrAsk();
        Publish();
    }

    /// <summary>Starts guiding to a point of the map, given in the local metres the map is drawn in.</summary>
    public void GoTo(double easting, double northing, string name)
    {
        if (_field.LocalPlane is not { } plane) { Tell(OperatorText.Say("Navigation needs a GPS position")); return; }
        var at = plane.ConvertGeoCoordToWgs84(new GeoCoord(northing, easting));
        Go(new Destination { Name = name, Lat = at.Latitude, Lon = at.Longitude });
    }

    /// <summary>The operator's yes to downloading the road map this trip needs.</summary>
    public void DownloadForTrip()
    {
        if (!_asksForMap || _destination is not { } to || !HasFix) return;
        _asksForMap = false;
        double trip = RoadNetwork.DistanceM(Here.Lat, Here.Lon, to.Lat, to.Lon) / 1000;
        _waitsForRoads = true;
        Download((Here.Lat + to.Lat) / 2, (Here.Lon + to.Lon) / 2, OverpassParser.TripRadiusKm(trip));
    }

    /// <summary>The road map round the tractor, for later without internet.</summary>
    public void DownloadHere()
    {
        if (HasFix) Download(Here.Lat, Here.Lon, RoadMapRadiusKm);
        else Tell(OperatorText.Say("Navigation needs a GPS position"));
    }

    public void StopNavigation()
    {
        Allow(false);
        _destination = null;
        _waitsForRoads = _asksForMap = false;
        _guide = null;
        _guideState = null;
        Publish();
    }

    /// <summary>Lets AutoSteer follow the route, for this trip only (the page has asked the operator).</summary>
    public void Allow(bool on)
    {
        if (on && (_guide == null || FieldOpen)) on = false;
        bool was = _armed;
        _armed = on;
        _steering = on ? new RoadSteering(_guide!.Route, _persistent.State.RouteRoadOffset, _persistent.State.RouteTrackOffset) : null;
        _pipeline.SetRoadSteering(_steering);
        if (was == on) return;
        _logger.LogInformation("Route AutoSteer (experimental) {State}", on ? "allowed" : "off");
        SteeringAllowed?.Invoke(on);
        Publish();
    }

    /// <summary>How far right (+) or left (-) of the mapped line AutoSteer drives (m); kept.</summary>
    public void SetOffset(bool track, double metres)
    {
        metres = RouteSteer.ClampOffset(metres);
        if (track) _persistent.State.RouteTrackOffset = metres;
        else _persistent.State.RouteRoadOffset = metres;
        _persistent.Save();
        _steering?.SetOffsets(_persistent.State.RouteRoadOffset, _persistent.State.RouteTrackOffset);
        Publish();
    }

    /// <summary>The map under the route: "street", "satellite" or "none"; kept.</summary>
    public void SetMap(string map)
    {
        if (map is not ("street" or "satellite" or "none")) return;
        _persistent.State.RouteMap = map;
        _persistent.Save();
        Publish();
    }

    // ---- following ----

    internal void Tick()
    {
        if (IsNavigating && FieldOpen) StopNavigation();
        else if (_guide != null && HasFix && (Here.Lat != _lastLat || Here.Lon != _lastLon))
        {
            (_lastLat, _lastLon) = Here;
            _guideState = _guide.Update(_lastLat, _lastLon);
            if (_guideState.Arrived)
            {
                StopNavigation();
                Tell(OperatorText.Say("You have arrived"));
            }
            else if (_guideState.NeedsReplan && Environment.TickCount64 - _plannedAt >= ReplanEveryMs) PlanOrAsk();
        }
        if (IsNavigating || _downloading || _searching || _planning) Publish();
    }

    private void PlanOrAsk()
    {
        _waitsForRoads = false;
        if (_destination is not { } to || _planning) return;   // the end of the planning looks again
        var (lat, lon) = Here;
        if (_roads is not { } roads || !roads.Covers(lat, lon) || !roads.Covers(to.Lat, to.Lon))
        {
            if (_guide != null) return;   // left the map on the way: the old route stays the best there is
            _asksForMap = true;
            return;
        }
        _planning = true;
        _plannedAt = Environment.TickCount64;
        _ = Task.Run(() =>
        {
            Route? route = null;
            try { route = RoutePlanner.Plan(roads, lat, lon, to.Lat, to.Lon); }
            catch (Exception ex) { _logger.LogWarning(ex, "Route planning failed"); }
            _dispatcher.Post(() => Planned(to, route, lat, lon));
        });
    }

    private void Planned(Destination to, Route? route, double lat, double lon)
    {
        _planning = false;
        if (!ReferenceEquals(_destination, to)) PlanOrAsk();   // stopped or changed meanwhile
        else if (route == null && _guide == null)
        {
            StopNavigation();
            Tell(OperatorText.Say("No route found"));
        }
        else if (route != null)
        {
            _guide = new RouteGuide(route);
            _guideState = _guide.Update(lat, lon);
            if (_armed) Allow(true);   // the new route is the one it may follow
        }
        Publish();
    }

    // ---- the road map ----

    private void LoadRoads()
    {
        if (_roadsLoaded || _loading) return;
        _loading = true;
        _ = Task.Run(() =>
        {
            var roads = RoadNetwork.Load(_roadFile);
            _dispatcher.Post(() =>
            {
                _loading = false;
                _roadsLoaded = true;
                _roads ??= roads;
                if (_waitsForRoads && !_downloading) PlanOrAsk();
                Publish();
            });
        });
    }

    private void Download(double lat, double lon, double radiusKm)
    {
        if (_downloading) return;
        _downloading = true;
        _progress = "";
        Publish();
        _ = Task.Run(async () =>
        {
            RoadNetwork? net = null;
            OperatorText? failed = null;
            try
            {
                string json;
                try { json = await FetchRoadsAsync(lat, lon, radiusKm).ConfigureAwait(false); }
                catch (Exception ex) when (Busy(ex))
                {
                    // the public server is often busy: one more try after a short pause
                    await Task.Delay(RetryPause).ConfigureAwait(false);
                    json = await FetchRoadsAsync(lat, lon, radiusKm).ConfigureAwait(false);
                }
                net = OverpassParser.Parse(json, lat, lon, radiusKm);
                if (net.NodeCount == 0) (net, failed) = (null, OperatorText.Say("No roads in this area on the map"));
                else net.Save(_roadFile);
            }
            catch (Exception ex)
            {
                _logger.LogInformation("Road map download failed: {Kind}", ex.GetType().Name);
                failed = Busy(ex) ? OperatorText.Say("The map server is busy, try again later")
                    : ex is HttpRequestException ? OperatorText.Say("Road map not downloaded: no internet?")
                    : net != null ? OperatorText.Say("The road map could not be saved")
                    : OperatorText.Say("The road map could not be read");
            }
            _dispatcher.Post(() =>
            {
                _downloading = false;
                _progress = null;
                if (net != null) (_roads, _roadsLoaded) = (net, true);
                if (failed != null) Tell(failed);
                else Tell(OperatorText.Say("Road map downloaded"));
                if (_waitsForRoads)
                {
                    if (net != null) PlanOrAsk();
                    else StopNavigation();
                }
                Publish();
            });
        });
    }

    internal TimeSpan RetryPause { get; set; } = TimeSpan.FromSeconds(5);

    // a server that answers with an error, or not in time, is busy; no answer at all is no internet
    private static bool Busy(Exception ex) => ex is TaskCanceledException || ex is HttpRequestException { StatusCode: not null };

    private async Task<string> FetchRoadsAsync(double lat, double lon, double radiusKm)
    {
        _progress = "";
        using var request = new HttpRequestMessage(HttpMethod.Post, OverpassUrl)
        {
            Content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("data", OverpassParser.Query(lat, lon, radiusKm)) }),
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
        using var text = new MemoryStream();
        var buffer = new byte[65536];
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            text.Write(buffer, 0, read);
            _progress = (text.Length / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture);
        }
        return Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
    }

    private void Tell(OperatorText text) => Told?.Invoke(text.Wire);

    // ---- what the page gets ----

    private void Publish()
    {
        var plane = _field.LocalPlane;
        if (!ReferenceEquals(_guide, _drawnGuide) || !ReferenceEquals(plane, _drawnPlane))
        {
            (_drawnGuide, _drawnPlane) = (_guide, plane);
            _routeJson = Json(w =>
            {
                w.WriteStartArray();
                if (_guide != null && plane != null)
                    foreach (var p in _guide.Route.Points) Point(w, plane, p);
                w.WriteEndArray();
            });
        }

        string phase = _asksForMap ? "ask" : _guide != null ? "drive" : _destination != null ? (_downloading ? "download" : "plan") : "idle";
        _stateJson = Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("phase", phase);
            w.WriteBoolean("free", !FieldOpen);
            w.WriteString("to", _destination?.Name ?? "");
            if (_progress is { } mb) w.WriteString("mb", mb);
            w.WriteBoolean("searching", _searching);
            w.WriteString("map", _persistent.State.RouteMap);
            w.WriteNumber("roadOffset", _persistent.State.RouteRoadOffset);
            w.WriteNumber("trackOffset", _persistent.State.RouteTrackOffset);
            if (_roads != null)
            {
                w.WriteNumber("roadsKm", Math.Round(_roads.RadiusKm));
                w.WriteBoolean("roadsHere", HasFix && _roads.Covers(Here.Lat, Here.Lon));
            }
            if (_found != null)
            {
                w.WriteStartArray("found");
                foreach (var d in _found)
                {
                    w.WriteStartObject();
                    w.WriteString("name", d.Name);
                    w.WriteNumber("lat", d.Lat);
                    w.WriteNumber("lon", d.Lon);
                    if (d.Approximate) w.WriteBoolean("approx", true);
                    if (HasFix) w.WriteNumber("km", Math.Round(RoadNetwork.DistanceM(Here.Lat, Here.Lon, d.Lat, d.Lon) / 1000, 1));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (_guideState is { } s)
            {
                w.WriteString("turn", s.NextTurn.ToString());
                w.WriteString("road", s.NextRoadName ?? "");
                w.WriteNumber("turnM", Math.Round(s.NextTurnDistanceM));
                w.WriteNumber("leftM", Math.Round(s.RemainingM));
                w.WriteNumber("leftS", Math.Round(s.RemainingS));
                w.WriteNumber("seg", s.Segment);
                if (plane != null) { w.WritePropertyName("on"); Point(w, plane, s.OnRoute); }
            }
            if (_armed) w.WriteString("steer", (_steering?.Block ?? SteerBlock.NoRoute).ToString());
            w.WriteEndObject();
        });
    }

    private static void Point(Utf8JsonWriter w, LocalPlane plane, NavPoint p)
    {
        var g = plane.ConvertWgs84ToGeoCoord(new Wgs84(p.Lat, p.Lon));
        w.WriteStartArray();
        w.WriteNumberValue(Math.Round(g.Easting, 1));
        w.WriteNumberValue(Math.Round(g.Northing, 1));
        w.WriteEndArray();
    }

    private static string Json(Action<Utf8JsonWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) write(w);
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }
}
