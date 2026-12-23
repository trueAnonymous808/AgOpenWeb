// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Navigation;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Navigation;

/// <summary>Road navigation from the choice of a destination to the arrival, with a stand-in for the map servers.</summary>
[TestFixture]
public class RoadNavigationServiceTests
{
    // a road north from the tractor, 1.1 km, then one east, 760 m
    private const string Map = """
        {"elements":[
        {"type":"way","id":1,"nodes":[1,2,3],"tags":{"highway":"residential","name":"Main"}},
        {"type":"way","id":2,"nodes":[2,4],"tags":{"highway":"track","name":"Field track"}},
        {"type":"node","id":1,"lat":47.000,"lon":19.000},
        {"type":"node","id":2,"lat":47.010,"lon":19.000},
        {"type":"node","id":3,"lat":47.020,"lon":19.000},
        {"type":"node","id":4,"lat":47.010,"lon":19.010}]}
        """;

    private sealed class Servers : HttpMessageHandler
    {
        public readonly List<string> Asked = new();
        public readonly Queue<Func<HttpResponseMessage>> Answers = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            string body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancel);
            lock (Asked) Asked.Add(request.RequestUri + " " + request.Headers.UserAgent + " " + WebUtility.UrlDecode(body));
            return Answers.Count > 0 ? Answers.Dequeue()() : throw new HttpRequestException("no internet");
        }
    }

    /// <summary>What the workers hand back runs when the test says so, on the test's thread, as on the host loop.</summary>
    private sealed class Loop : IUiDispatcher
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _posted = new();
        public bool CheckAccess() => true;
        public void Post(Action action, UiDispatcherPriority priority = UiDispatcherPriority.Default) => _posted.Add(action);
        public Task InvokeAsync(Action action, UiDispatcherPriority priority = UiDispatcherPriority.Default) { action(); return Task.CompletedTask; }
        public void RunNext()
        {
            Assert.That(_posted.TryTake(out var next, 10_000), Is.True, "nothing came back");
            next!();
        }
    }

    private string _folder = "";
    private readonly Servers _servers = new();
    private Loop _loop = null!;
    private ApplicationState _state = null!;
    private IGpsPipelineService _pipeline = null!;
    private RoadNavigationService _nav = null!;
    private List<string> _told = null!;

    [SetUp]
    public void SetUp()
    {
        _folder = Path.Combine(Path.GetTempPath(), "agow-roads-" + Guid.NewGuid().ToString("N"));
        _servers.Asked.Clear();
        _servers.Answers.Clear();
        _loop = new Loop();
        _state = new ApplicationState();
        _state.Field.LocalPlane = new LocalPlane(new Wgs84(47, 19), new SharedFieldProperties());
        At(47.0, 19.0);
        _pipeline = Substitute.For<IGpsPipelineService>();
        _nav = Make();
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private RoadNavigationService Make()
    {
        var persistent = Substitute.For<IPersistentStateService>();
        persistent.State.Returns(new PersistentAppState());
        var nav = new RoadNavigationService(_state.Vehicle, _state.Field, _pipeline, persistent, _loop, new Threading.ManualUiTimerFactory(),
            NullLogger<RoadNavigationService>.Instance, _servers, _folder) { RetryPause = TimeSpan.Zero, ReplanEveryMs = 0 };
        _told = new List<string>();
        nav.Told += _told.Add;
        return nav;
    }

    private void At(double lat, double lon)
    {
        _state.Vehicle.Latitude = lat;
        _state.Vehicle.Longitude = lon;
        _state.Vehicle.FixQuality = 4;
    }

    private static HttpResponseMessage Ok(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text) };
    private JsonElement State => JsonDocument.Parse(_nav.StateJson).RootElement;
    private string Phase => State.GetProperty("phase").GetString()!;
    private static Destination End => new() { Name = "Far field", Lat = 47.010, Lon = 19.010 };

    /// <summary>Under way to <see cref="End"/>, the road map downloaded for it.</summary>
    private void Drive()
    {
        _servers.Answers.Enqueue(() => Ok(Map));
        _nav.Go(End);
        _loop.RunNext();                 // there is no stored road map
        Assert.That(Phase, Is.EqualTo("ask"));
        _nav.DownloadForTrip();
        _loop.RunNext();                 // the download
        _loop.RunNext();                 // the plan
        Assert.That(Phase, Is.EqualTo("drive"));
    }

    [Test]
    public void Nothing_is_asked_of_a_server_before_the_operator_says_yes()
    {
        _nav.Open();
        _loop.RunNext();
        _nav.Go(End);
        Assert.That(Phase, Is.EqualTo("ask"));
        Assert.That(_servers.Asked, Is.Empty);
    }

    [Test]
    public void The_way_there_is_downloaded_planned_followed_and_ends_on_arrival()
    {
        Drive();
        Assert.That(_servers.Asked, Has.Count.EqualTo(1));
        Assert.That(_servers.Asked[0], Does.StartWith("https://overpass-api.de/api/interpreter AgOpenWeb data=[out:json]"));
        Assert.That(JsonDocument.Parse(_nav.RouteJson).RootElement.GetArrayLength(), Is.EqualTo(3));
        Assert.That(State.GetProperty("turn").GetString(), Is.EqualTo("Right"));
        Assert.That(State.GetProperty("road").GetString(), Is.EqualTo("Field track"));
        Assert.That(State.GetProperty("turnM").GetDouble(), Is.EqualTo(1112).Within(5));

        At(47.010, 19.005);
        _nav.Tick();
        Assert.That(State.GetProperty("turn").GetString(), Is.EqualTo("Arrive"));
        Assert.That(State.GetProperty("leftM").GetDouble(), Is.EqualTo(379).Within(5));

        At(47.010, 19.0099);
        _nav.Tick();
        Assert.That(Phase, Is.EqualTo("idle"));
        Assert.That(_told, Does.Contain(OperatorText.Say("You have arrived").Wire));
        Assert.That(_nav.RouteJson, Is.EqualTo("[]"));
    }

    [Test]
    public void The_stored_road_map_serves_the_next_trip_without_internet()
    {
        Drive();
        _servers.Asked.Clear();
        _nav = Make();
        _nav.Go(End);
        _loop.RunNext();                 // read from the disk
        _loop.RunNext();                 // the plan
        Assert.That(Phase, Is.EqualTo("drive"));
        Assert.That(_servers.Asked, Is.Empty);
    }

    [Test]
    public void A_busy_map_server_is_asked_once_more()
    {
        _servers.Answers.Enqueue(() => new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
        Drive();
        Assert.That(_servers.Asked, Has.Count.EqualTo(2));
    }

    [Test]
    public void Without_internet_the_trip_ends_and_says_why()
    {
        _nav.Go(End);
        _loop.RunNext();
        _nav.DownloadForTrip();
        _loop.RunNext();
        Assert.That(Phase, Is.EqualTo("idle"));
        Assert.That(_told, Is.EqualTo(new[] { OperatorText.Say("Road map not downloaded: no internet?").Wire }));
    }

    [Test]
    public void Off_the_route_another_is_planned_from_where_the_tractor_is()
    {
        Drive();
        for (int i = 0; i < RouteGuide.ReplanAfterFixes; i++) { At(47.0195 + i * 1e-5, 19.000); _nav.Tick(); }
        _loop.RunNext();
        Assert.That(State.GetProperty("leftM").GetDouble(), Is.EqualTo(1056 + 758).Within(10));
        Assert.That(State.GetProperty("turn").GetString(), Is.EqualTo("Left"), "coming from the north");
    }

    [Test]
    public void An_open_field_ends_it_and_none_starts_with_one()
    {
        Drive();
        _state.Field.ActiveField = new Field { Name = "Home" };
        _nav.Tick();
        Assert.That(Phase, Is.EqualTo("idle"));
        _nav.Go(End);
        Assert.That(_nav.IsNavigating, Is.False);
    }

    [Test]
    public void A_destination_too_far_is_refused()
    {
        _nav.Go(new Destination { Name = "Far", Lat = 49, Lon = 19 });
        Assert.That(_nav.IsNavigating, Is.False);
        Assert.That(_told, Has.Count.EqualTo(1));
    }

    [Test]
    public void AutoSteer_may_follow_only_a_route_under_way_and_only_that_trip()
    {
        var allowed = new List<bool>();
        _nav.SteeringAllowed += allowed.Add;
        _nav.Allow(true);
        Assert.That(allowed, Is.Empty, "no route");
        Drive();
        _nav.Allow(true);
        _pipeline.Received(1).SetRoadSteering(Arg.Is<RoadSteering?>(r => r != null));
        _nav.StopNavigation();
        Assert.That(allowed, Is.EqualTo(new[] { true, false }));
        Drive2();
        Assert.That(_nav.Armed, Is.False, "the next trip asks again");
    }

    private void Drive2()
    {
        _nav.Go(End);
        _loop.RunNext();
        Assert.That(Phase, Is.EqualTo("drive"));
    }

    [Test]
    public async Task An_address_search_sends_the_text_and_shows_the_finds_with_their_distance()
    {
        _servers.Answers.Enqueue(() => Ok("""[{"lat":"47.01","lon":"19.0","display_name":"Main street, Village","place_rank":26}]"""));
        await _nav.SearchAsync("Main street", "hu");
        _loop.RunNext();
        var found = State.GetProperty("found")[0];
        Assert.That(found.GetProperty("km").GetDouble(), Is.EqualTo(1.1));
        Assert.That(found.GetProperty("approx").GetBoolean(), Is.True);
        Assert.That(_servers.Asked[0], Does.Not.Contain("47.0").And.Contain("accept-language=hu"), "not where the tractor is");
    }

    [Test]
    public async Task A_typed_position_needs_no_server()
    {
        await _nav.SearchAsync("47.01, 19.01", "en");
        Assert.That(State.GetProperty("found")[0].GetProperty("lat").GetDouble(), Is.EqualTo(47.01));
        Assert.That(_servers.Asked, Is.Empty);
    }
}
