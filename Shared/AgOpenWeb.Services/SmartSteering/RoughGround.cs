// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.SmartSteering.AutoTune;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// Rough ground: the roll compensation on time and with the height that really cancels the antenna's swing
/// (<see cref="SmartSteeringConfig.RollShiftS"/>, <see cref="SmartSteeringConfig.RollGain"/>), and pit mode - for a moment
/// after a rock the compensation did not take out of the position, the steering does not chase the jump. With the values at 0
/// and 1 and pit mode off, the position and the angle are as without it. What it measures goes to the automatic tuner with
/// each fix (<see cref="Report"/>).
/// <para><b>Thread.</b> The GPS cycle's worker only.</para>
/// </summary>
internal sealed class RoughGround
{
    private const double AnalyzeEveryS = 15;

    private readonly SmartSteeringConfig _config;
    private readonly RollTune _tune = new();
    private readonly PitGuard _pit = new();
    private readonly List<(double T, double Roll)> _history = new();
    private (double Shift, double Gain, double Height) _measuredWith;
    private double _analyzedT = -1e9, _t;
    private long _start;

    public RoughGround(SmartSteeringConfig config) => _config = config;

    internal PitGuard Pit => _pit;

    /// <summary>What was measured so far, for the tuner; null: nothing to say yet.</summary>
    public RoughGroundReport? Report { get; private set; }

    // the roll at a time not long ago, between the readings around it
    private bool RollAt(double t, out double roll)
    {
        roll = 0;
        for (int i = _history.Count - 1; i > 0; i--)
        {
            var (t0, r0) = _history[i - 1];
            var (t1, r1) = _history[i];
            if (!(t0 <= t && t <= t1)) continue;
            roll = t1 > t0 ? r0 + (r1 - r0) * (t - t0) / (t1 - t0) : r1;
            return true;
        }
        return false;
    }

    /// <summary>The start of a fix: its roll (degrees, filtered).</summary>
    public void NextFix(double roll)
    {
        long now = Clock.Current.GetTimestamp();
        if (_start == 0) _start = now;
        _t = Clock.Current.ElapsedSeconds(_start, now);
        while (_history.Count > 0 && (_history[^1].T > _t || _t - _history[0].T > 2)) _history.RemoveAt(_history[^1].T > _t ? _history.Count - 1 : 0);
        if (_history.Count == 0 || _t - _history[^1].T > 0.02) _history.Add((_t, roll));
    }

    /// <summary>
    /// The roll for the compensation now, put on time: a reading that arrives late is carried forward by how fast it
    /// changes; one that arrives early is taken from a moment ago.
    /// </summary>
    public double CompensationRoll(double roll)
    {
        double shift = _config.RollShiftS;
        if (Math.Abs(shift) < 0.005) return roll;
        if (shift < 0) return RollAt(_t + shift, out double earlier) ? earlier : roll;
        if (!RollAt(_t - 0.2, out double before)) return roll;
        return roll + Math.Clamp((roll - before) / 0.2 * shift, -3, 3);
    }

    /// <summary>One fix of the real tractor: the antenna before the roll correction, and the correction made (m, to the right).</summary>
    /// <param name="peakRateDegS">The fastest roll change since the last fix, from the module (NaN: not sent).</param>
    public void Learn(double east, double north, double headingRad, double roll, double correctionM, double heightSet, double speedKmh,
        bool learn, double peakRateDegS)
    {
        var with = (_config.RollShiftS, _config.RollGain, heightSet);
        if (with != _measuredWith)
        {
            _measuredWith = with;
            _tune.Reset();
            Report = null;
        }
        _tune.AddSample(_t, east, north, headingRad, roll, correctionM, speedKmh, learn);
        _pit.Update(_t, roll, _tune.LeftSwingM, _config.PitMode, _config.PitRateDegS, peakRateDegS);
        if (_t - _analyzedT < AnalyzeEveryS) return;
        _analyzedT = _t;
        _tune.Analyze();
        var roll2 = _tune.Recommend(with.RollShiftS, with.RollGain, heightSet, out double shift, out double gain);
        var pit = _pit.Recommend(_config.PitRateDegS, out double rate, out double nowCm, out double otherCm);
        Report = new RoughGroundReport(roll2 == TuneVerdict.Recommend, shift, gain, pit == TuneVerdict.Recommend, rate, nowCm, otherCm,
            with.RollShiftS, with.RollGain, _config.PitRateDegS);
    }

    /// <summary>The distance off the line after the guidance, for judging pit mode's rate.</summary>
    public void OffLine(double offLineM, bool onLine) => _pit.FeedXte(_t, offLineM, onLine);

    /// <summary>The angle to send, held back for a moment after an unexplained rock.</summary>
    public double Smooth(double askedDeg) => _pit.Smooth(_t, askedDeg, _config.PitMode ? _config.PitRateDegS : 1e9);
}
