// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Pipeline;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Pipeline;

/// <summary>
/// Lock-free position estimator. The latest <see cref="PoseSnapshot"/> is
/// stored as a single atomic reference; the GPS receive thread overwrites
/// it via <see cref="Interlocked.Exchange{T}"/> and any reader gets a
/// fully-consistent record without coordinating.
/// </summary>
public sealed class PositionEstimator : IPositionEstimator
{
    private PoseSnapshot? _latest;
    private double _filteredYawRate;
    private bool _hasFilteredYaw;

    public double MaxStaleSeconds { get; set; } = 1.0;

    // Low-pass weight for the IMU-less DERIVED yaw rate. The raw rate is a single-pair
    // heading-delta derivative, so when autosteer holds a line with small steering
    // corrections it oscillates — and GetPose extrapolates the latest rate FORWARD,
    // amplifying that dither into a visible heading "bounce" / whole-map wiggle (most
    // noticeable approaching the headland, where the line-follow correction is busiest).
    // EMA-damping the rate stops the forward prediction from chasing each correction,
    // while still ramping up within a few samples for a real sustained turn. Only the
    // derived (no-IMU) path is filtered; a real IMU yaw rate is used as-is.
    public double YawRateFilterAlpha { get; set; } = 0.3;

    public void UpdateFromGps(PoseSnapshot snapshot)
    {
        // Derive yaw rate from the heading delta versus the previous snapshot
        // when none was supplied (e.g., the internal simulator has no IMU and
        // passes YawRate=0). Without this, GetPose dead-reckons heading as
        // constant between samples and snaps to the new value at each
        // arrival. That snap propagates into the hitch's lateral position
        // (which depends on heading × hitch length) and from there into the
        // dead-reckoned tool, producing visible per-sample jitter while
        // turning. Using the heading-delta-derived yaw rate makes heading
        // ramp smoothly across the inter-sample interval, killing the snap.
        if (!double.IsFinite(snapshot.Heading)) return; // it would stay in the rate's filter and in every pose after it
        var prev = Volatile.Read(ref _latest);
        if (prev is not null && Math.Abs(snapshot.YawRateRadPerSec) < 1e-9)
        {
            double dt = Clock.Current.ElapsedSeconds(prev.TimestampTicks, snapshot.TimestampTicks);
            if (dt > 1e-6)
            {
                double dh = snapshot.Heading - prev.Heading;
                while (dh > Math.PI) dh -= 2 * Math.PI;
                while (dh < -Math.PI) dh += 2 * Math.PI;
                // No tractor turns a quarter round between two fixes: the heading was put right (the front was taken the
                // wrong way round). Gone on with as a turn, the implement swung round with it until the next fixes.
                if (Math.Abs(dh) > Math.PI / 2)
                {
                    _hasFilteredYaw = false;
                    Interlocked.Exchange(ref _latest, snapshot);
                    return;
                }
                double rawYaw = dh / dt;
                // EMA-damp the derived rate (see YawRateFilterAlpha) so a forward
                // extrapolation in GetPose can't amplify autosteer line-holding dither.
                _filteredYawRate = _hasFilteredYaw
                    ? _filteredYawRate + YawRateFilterAlpha * (rawYaw - _filteredYawRate)
                    : rawYaw;
                _hasFilteredYaw = true;
                snapshot = snapshot with { YawRateRadPerSec = _filteredYawRate };
            }
        }
        else if (Math.Abs(snapshot.YawRateRadPerSec) >= 1e-9)
        {
            // A real IMU yaw rate arrived — drop the derived-rate filter state so a later
            // return to the derived path doesn't resume from a stale value.
            _hasFilteredYaw = false;
        }
        Interlocked.Exchange(ref _latest, snapshot);
    }

    public PoseSnapshot? GetLatestSnapshot() => Volatile.Read(ref _latest);

    public InterpolatedPose GetPose(long nowTicks)
    {
        var snapshot = Volatile.Read(ref _latest);
        if (snapshot is null)
            return default;

        double dt = Clock.Current.ElapsedSeconds(snapshot.TimestampTicks, nowTicks);

        // Clamp to non-negative — a clock skew or out-of-order read shouldn't
        // rewind the prediction.
        if (dt < 0) dt = 0;

        // Cap dead reckoning to MaxStaleSeconds so long GPS dropouts don't
        // produce wild predictions; the watchdog upstream is the real safety.
        if (dt > MaxStaleSeconds) dt = MaxStaleSeconds;

        double heading = snapshot.Heading + snapshot.YawRateRadPerSec * dt;
        // Backing up, the heading faces where the tractor's front does and the speed has no sign: it goes the other way.
        double speed = snapshot.Reversing ? -Math.Abs(snapshot.SpeedMps) : snapshot.SpeedMps;
        double dx = Math.Sin(heading) * speed * dt;
        double dy = Math.Cos(heading) * speed * dt;

        return new InterpolatedPose(
            new Vec2(snapshot.Position.Easting + dx, snapshot.Position.Northing + dy),
            heading,
            snapshot.SpeedMps,
            snapshot.Roll);
    }
}
