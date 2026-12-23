// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models.Timing;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The fix's position between the receiver and the guidance: the step that comes with a change of the RTK fix is worked
/// off smoothly (<see cref="FixStepSmoother"/>), and whether this fix is good data (settled RTK), which the heading fusion
/// and the learning go by. Switched off, the position passes through and only the good-data rule is kept.
/// Owned by the GPS cycle's pose step, on its thread.
/// </summary>
internal sealed class FixSmoothing
{
    /// <summary>Corrections older than this are no RTK fix to rely on (s).</summary>
    public const double OldCorrectionS = 3;

    private readonly FixStepSmoother _smoother = new();
    private readonly HeadingHold _hold = new();
    private long _start;
    private bool _rtkSeen, _hasQuality;
    private int _quality;
    private double _changedT = double.NaN;

    /// <summary>An RTK fix, settled, not being smoothed (the simulator's always is).</summary>
    public bool GoodData { get; private set; }
    /// <summary>The share of the normal weight GPS has on the heading: 1, or less while the IMU carries it.</summary>
    public double HeadingShare { get; private set; } = 1;
    /// <summary>What is still to be worked off (m).</summary>
    public double OffsetM => _smoother.OffsetM;

    /// <summary>Another local plane: the offset belongs to the old one. That RTK was seen stays.</summary>
    public void NewPlane()
    {
        _smoother.Reset();
        _hold.Reset();
        _hasQuality = false;
        _changedT = double.NaN;
    }

    /// <summary>One fix: the position in the local plane, smoothed when switched on.</summary>
    /// <param name="speedMs">Along the heading the tractor faces, negative in reverse.</param>
    /// <param name="headingRad">The heading of the fix before.</param>
    /// <param name="bridged">The RTK bridge carries the position (its end is a step to work off too).</param>
    /// <param name="slowTauS">After a bridge that ran out: the offset goes with this time constant (s).</param>
    public void Apply(bool on, bool simulator, int fixQuality, double ageS, double speedMs, double headingRad,
        ref double easting, ref double northing, bool bridged = false, double slowTauS = 0)
    {
        long now = Clock.Current.GetTimestamp();
        if (_start == 0) _start = now;
        double t = Clock.Current.ElapsedSeconds(_start, now);

        if (simulator)
        {
            NewPlane();
            _rtkSeen = false;
            GoodData = true;
            HeadingShare = 1;
            return;
        }

        bool rtk = fixQuality == 4 && ageS <= OldCorrectionS;
        _rtkSeen |= rtk;
        if (_hasQuality && fixQuality != _quality) _changedT = t;
        _hasQuality = true;
        _quality = fixQuality;

        bool runs = FixDataGate.SmootherRuns(on, _rtkSeen);
        if (!runs) _smoother.Reset();
        else if (fixQuality > 0 && double.IsFinite(easting) && double.IsFinite(northing) && double.IsFinite(speedMs))
        {
            _smoother.Step(t, FixStepSmoother.QualityKey(fixQuality, bridged), rtk, easting, northing, speedMs, headingRad, out double e, out double n, slowTauS);
            easting = e;
            northing = n;
        }
        GoodData = FixDataGate.Good(rtk, t, _changedT, runs ? _smoother.OffsetM : 0, false);
        // (a receiver that never had an RTK fix keeps the old behaviour)
        HeadingShare = _hold.FusionScale(t, runs && !GoodData);
    }
}
