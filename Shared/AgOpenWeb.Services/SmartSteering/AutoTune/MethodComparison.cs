// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;

namespace AgOpenWeb.Services.SmartSteering.AutoTune;

/// <summary>
/// Every pass's distance off the line, and the A/B comparison (AgOpenGPS's): the steering method changes after every pass,
/// so all of them drive the same field on the same day, and the one that ran closest can be kept. Used on the host loop only.
/// <para><see cref="SmartSteeringConfig.MethodTrial"/> is what tells that it runs: a profile loaded meanwhile clears it, and
/// the profile's own method then stays; whatever saves meanwhile writes the method from before.</para>
/// </summary>
public sealed class MethodComparison
{
    public const int PassesEach = 2, PassesKept = 100, PassesShown = 40;

    /// <summary>The methods compared, by the names passes are told apart with (English; the page translates them).</summary>
    public static readonly IReadOnlyList<string> Methods = new[] { "Pure Pursuit", "Adaptive", "MPC", "LQR", "Hybrid" };

    private readonly ConfigurationStore _store;
    private readonly PassTracker _tracker = new();
    private readonly LineSettle _settle = new();
    private readonly List<PassResult> _passes = new();   // newest first
    private readonly List<PassResult> _compared = new();
    private string? _profile;
    private int _next, _lineMoves;
    private double _t = double.NaN;

    public MethodComparison(ConfigurationStore store) => _store = store;

    /// <summary>A pass has ended, for the app's log.</summary>
    public event Action<PassResult>? PassEnded;

    private SmartSteeringConfig Smart => _store.SmartSteering;
    public bool Running => Smart.MethodTrial != null;
    public IReadOnlyList<PassResult> Passes => _passes;

    private string Now => _store.Guidance.IsStanley ? "Stanley" : Smart.Method switch
    {
        SteerMethod.Mpc => "MPC",
        SteerMethod.Lqr => "LQR",
        SteerMethod.Hybrid => "Hybrid",
        _ => Smart.AdaptiveLookAhead ? "Adaptive" : "Pure Pursuit",
    };

    /// <summary>The method that ran closest to the line, once each has driven enough passes; null before.</summary>
    public string? Best
    {
        get
        {
            if (!Running) return null;
            var sum = PassTracker.Summary(_compared);
            return Methods.All(m => sum.TryGetValue(m, out var s) && s.Passes >= PassesEach) ? Methods.OrderBy(m => sum[m].RmsCm).First() : null;
        }
    }

    public void Start()
    {
        if (Running) return;
        _compared.Clear();
        _next = 0;
        Smart.MethodTrial = new MethodTrial(string.Empty, _store.Guidance.IsPurePursuit, Smart.Method, Smart.AdaptiveLookAhead);
        Drive(Methods[0]);
        Report();
    }

    /// <summary>Ends it: with the best method, or with the one from before.</summary>
    public void Stop(bool takeBest)
    {
        if (Smart.MethodTrial is not { } trial) return;
        if (takeBest && Best is { } best) Use(best);
        else
        {
            _store.Guidance.IsPurePursuit = trial.PurePursuit;
            Smart.Method = trial.Method;
            Smart.AdaptiveLookAhead = trial.Adaptive;
        }
        Smart.MethodTrial = null;
        Report();
    }

    public void Feed(SteerSample s)
    {
        string profile = _store.ActiveVehicleProfileName ?? "";
        if (_profile != null && _profile != profile || s.T < _t)
        {
            // another tractor, or the clock started again
            _tracker.Reset();
            _passes.Clear();
            _compared.Clear();
        }
        _profile = profile;
        _t = s.T;
        if (s.Simulator)
        {
            Stop(false);   // its tractor is not the real one
            Report();
            return;
        }
        // chosen by hand while it runs: that stays, and the comparison is over
        if (Smart.MethodTrial is { } trial && trial.Tried != Now) Smart.MethodTrial = null;

        bool holding = s.Engaged && !s.FreeDrive && !s.Reverse && s.ModuleSteers && s.OnTrack && s.SpeedKmh > 1;
        bool counts = holding && s.SpeedKmh > 3 && s.GoodData;
        if (s.LineMoves != _lineMoves) { _lineMoves = s.LineMoves; _settle.LineMoved(); }
        _settle.Update(s.Easting, s.Northing, s.OffLineM, counts);
        var done = _tracker.Feed(s.T, holding, s.Pass.ToString(CultureInfo.InvariantCulture) + (s.SameWay ? "+" : "-"), Now,
            s.Easting, s.Northing, s.OffLineM, counts && !_settle.Moved);
        if (done != null)
        {
            _passes.Insert(0, done);
            if (_passes.Count > PassesKept) _passes.RemoveAt(PassesKept);
            PassEnded?.Invoke(done);
            if (Running)
            {
                _compared.Add(done);
                _next = (_next + 1) % Methods.Count;
                Drive(Methods[_next]);
            }
        }
        Report();
    }

    private void Drive(string method)
    {
        Use(method);
        Smart.MethodTrial = Smart.MethodTrial! with { Tried = method };
    }

    private void Use(string method)
    {
        _store.Guidance.IsPurePursuit = true;
        Smart.Method = method switch
        {
            "MPC" => SteerMethod.Mpc,
            "LQR" => SteerMethod.Lqr,
            "Hybrid" => SteerMethod.Hybrid,
            _ => SteerMethod.PurePursuit,
        };
        // (only pure pursuit asks for it: under the others it stays as the driver has it)
        if (Smart.Method == SteerMethod.PurePursuit) Smart.AdaptiveLookAhead = method == "Adaptive";
        else if (Smart.MethodTrial is { } trial) Smart.AdaptiveLookAhead = trial.Adaptive;
    }

    private int _shown = -1;
    private PassResult? _shownLast;
    private string _shownNow = "";
    private bool _shownRunning;

    // a new object only when something in it changed: that is what sends it to the page
    private void Report()
    {
        string now = Running ? Now : "";
        var last = _passes.Count > 0 ? _passes[0] : null;
        if (_shown == _compared.Count && ReferenceEquals(_shownLast, last) && _shownNow == now && _shownRunning == Running) return;
        (_shown, _shownLast, _shownNow, _shownRunning) = (_compared.Count, last, now, Running);
        static string F(double v, string format) => v.ToString(format, CultureInfo.InvariantCulture);
        var sum = PassTracker.Summary(Running ? _compared : _passes);
        Smart.CompareReport = new SteerCompareReport(Running, now, Best ?? "",
            sum.OrderBy(kv => kv.Value.RmsCm).Select(kv => $"{kv.Key}\t{F(kv.Value.RmsCm, "0.0")}\t{kv.Value.Passes}\t{F(kv.Value.LengthM, "0")}").ToArray(),
            _passes.Take(PassesShown).Select(p => $"{p.When.ToString("HH:mm", CultureInfo.InvariantCulture)}\t{p.Method}\t{F(p.RmsCm, "0.0")}\t{F(p.MaxCm, "0")}\t{F(p.LengthM, "0")}").ToArray());
    }
}
