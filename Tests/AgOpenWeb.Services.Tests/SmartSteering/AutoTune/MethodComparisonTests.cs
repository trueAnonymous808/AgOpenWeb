// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering.AutoTune;

/// <summary>The A/B comparison: another steering method after every pass, the closest one kept or the old one back.</summary>
[TestFixture]
public class MethodComparisonTests
{
    private ConfigurationStore _store = null!;
    private MethodComparison _compare = null!;
    private double _t;
    private int _pass;

    // how far off the line each method runs here (m)
    private static readonly Dictionary<string, double> Off = new()
        { ["Pure Pursuit"] = 0.05, ["Adaptive"] = 0.04, ["MPC"] = 0.02, ["LQR"] = 0.03, ["Hybrid"] = 0.025, ["Stanley"] = 0.06 };

    private string Method => _store.Guidance.IsStanley ? "Stanley" : _store.SmartSteering.Method switch
    {
        SteerMethod.Mpc => "MPC", SteerMethod.Lqr => "LQR", SteerMethod.Hybrid => "Hybrid",
        _ => _store.SmartSteering.AdaptiveLookAhead ? "Adaptive" : "Pure Pursuit",
    };

    [SetUp]
    public void SetUp()
    {
        _store = new ConfigurationStore { ActiveVehicleProfileName = "Test" };
        _compare = new MethodComparison(_store);
        _t = 0;
        _pass = 0;
    }

    // one pass of 100 m at 9 km/h and the turn after it; the method that drove it
    private string Pass(bool simulator = false)
    {
        string method = Method;
        _pass++;
        for (int i = 0; i < 400; i++, _t += 0.1)
            _compare.Feed(new SteerSample
            {
                T = _t, Easting = _pass * 6, Northing = i * 0.25, OffLineM = Off[method], SpeedKmh = 9, Pass = _pass,
                Engaged = true, OnTrack = true, ModuleSteers = true, GoodData = true, Simulator = simulator,
            });
        for (int i = 0; i < 50; i++, _t += 0.1)
            _compare.Feed(new SteerSample { T = _t, Easting = _pass * 6, Northing = 100, SpeedKmh = 9, InUTurn = true, Simulator = simulator });
        return method;
    }

    [Test]
    public void Every_method_takes_its_turn_and_the_closest_is_kept()
    {
        _compare.Start();
        var driven = Enumerable.Range(0, 9).Select(_ => Pass()).ToList();
        Assert.That(driven.Take(5), Is.EqualTo(MethodComparison.Methods));
        Assert.That(_compare.Best, Is.Null, "the last one has driven once only");
        Pass();
        Assert.That(_compare.Best, Is.EqualTo("MPC"));
        Assert.That(_store.SmartSteering.CompareReport.Best, Is.EqualTo("MPC"));
        Assert.That(_store.SmartSteering.CompareReport.Methods[0], Does.StartWith("MPC\t2.0\t2\t"));
        _compare.Stop(true);
        Assert.That((Method, _compare.Running), Is.EqualTo(("MPC", false)));
        Assert.That(_store.SmartSteering.MethodToSave, Is.EqualTo(SteerMethod.Mpc));
    }

    [Test]
    public void The_method_from_before_comes_back_and_is_the_one_saved_meanwhile()
    {
        _store.Guidance.IsPurePursuit = false;
        _store.SmartSteering.Method = SteerMethod.Hybrid;
        _compare.Start();
        Pass();
        Pass();
        Assert.That(Method, Is.EqualTo("MPC"));
        var smart = _store.SmartSteering;
        Assert.That((smart.MethodToSave, smart.AdaptiveToSave, smart.PurePursuitToSave(_store.Guidance.IsPurePursuit)), Is.EqualTo((SteerMethod.Hybrid, false, false)));
        _compare.Stop(false);
        Assert.That((_store.Guidance.IsStanley, smart.Method, smart.AdaptiveLookAhead), Is.EqualTo((true, SteerMethod.Hybrid, false)));
    }

    [Test]
    public void A_method_chosen_by_hand_ends_it_and_stays()
    {
        _compare.Start();
        Pass();
        _store.SmartSteering.Method = SteerMethod.Lqr;
        Pass();
        Assert.That((_compare.Running, Method), Is.EqualTo((false, "LQR")));
    }

    [Test]
    public void Nothing_is_counted_in_the_simulator()
    {
        _compare.Start();
        Pass(simulator: true);
        Assert.That((_compare.Running, _compare.Passes.Count, Method), Is.EqualTo((false, 0, "Pure Pursuit")));
    }

    [Test]
    public void Passes_are_listed_without_a_comparison()
    {
        Pass();
        Pass();
        Assert.That(_store.SmartSteering.CompareReport.Passes, Has.Count.EqualTo(2));
        Assert.That(_store.SmartSteering.CompareReport.Running, Is.False);
    }

    [Test]
    public void The_tuner_does_not_take_the_changing_methods_for_a_change_by_hand()
    {
        var tuner = new SteerAutoTuner(_store, () => { });
        tuner.SetOn(true);
        string baseline = _store.SmartSteering.TuneBaseline;
        tuner.Paused = true;
        _store.SmartSteering.Method = SteerMethod.Mpc;
        for (int i = 0; i < 200; i++) tuner.Feed(new SteerSample { T = i * 0.1, GoodData = true });
        Assert.That(_store.SmartSteering.TuneReport.Status, Does.Contain("A/B comparison"));
        tuner.Paused = false;
        for (int i = 200; i < 400; i++) tuner.Feed(new SteerSample { T = i * 0.1, GoodData = true });
        Assert.That(_store.SmartSteering.TuneBaseline, Is.EqualTo(baseline));
        Assert.That(_store.SmartSteering.TuneReport.Log, Is.Empty);
    }
}
