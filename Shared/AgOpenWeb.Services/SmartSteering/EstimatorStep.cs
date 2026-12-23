// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The state estimator in the GPS cycle (<see cref="SmartSteeringConfig.Estimator"/>): a filter that puts position, heading,
/// speed, the IMU and the steer angle together. Switched on and once it has learnt enough, the position and heading everything
/// goes by become a blend of the fix's and the filter's. The weight moves slowly, drops when the two disagree and comes back
/// after a calm spell, so the change is never a jump. Switched off, both pass through.
/// <para><b>Thread.</b> The GPS cycle's worker, as part of its pose step.</para>
/// </summary>
internal sealed class EstimatorStep
{
    private readonly ConfigurationStore _store;
    private readonly StateEstimator _filter = new();
    private readonly EstimatorBlend _blend = new();
    private double _wheelbase = double.NaN;
    private (double, double, int, double, double)? _sensor;   // the steer angle sensor's values the offset was learnt with
    private long _start;

    public EstimatorStep(ConfigurationStore store) => _store = store;

    /// <summary>The filter, for tests.</summary>
    internal StateEstimator Filter => _filter;
    /// <summary>How much of it is in this fix's position (0-1).</summary>
    public double Weight { get; private set; }

    /// <summary>Another local plane: position and heading start again, what was learnt about the vehicle stays.</summary>
    public void NewPlane()
    {
        _filter.ReseedPosition();
        _blend.Reset();
        Weight = 0;
    }

    /// <summary>The heading was turned round: the filter takes the new one.</summary>
    public void Realign(double headingRad, double imuHeadingRad)
    {
        _filter.RealignHeading(headingRad, imuHeadingRad);
        _blend.Reset();
    }

    /// <summary>One fix: the pivot's position and the heading, blended when the filter may be used.</summary>
    /// <param name="speedMs">Along the way the tractor points, negative in reverse.</param>
    /// <param name="courseRad">The heading from the positions alone; NaN: none to go by.</param>
    /// <param name="steerDeg">The angle the tractor really turns with; NaN without a steer module.</param>
    public void Apply(bool simulator, bool bridged, GpsData data, double speedMs, double courseRad, double steerDeg,
        ref double easting, ref double northing, ref double headingRad)
    {
        Weight = 0;
        // (nothing learnt in the simulator: the offsets would be the simulated tractor's)
        if (simulator || !_store.SmartSteering.Estimator)
        {
            if (_filter.Started) NewPlane();
            return;
        }
        long now = Clock.Current.GetTimestamp();
        if (_start == 0) _start = now;
        double t = Clock.Current.ElapsedSeconds(_start, now);

        double wheelbase = _store.Vehicle.Wheelbase;
        if (wheelbase != _wheelbase)
        {
            _wheelbase = wheelbase;
            _filter.Reset();   // another vehicle
        }
        var a = _store.AutoSteer;
        var c = _store.SmartSteering;
        var sensor = ((double)a.WasOffset, (double)a.CountsPerDegree, (int)a.Ackermann, c.WasLinMiddle, c.WasLinBig);
        if (_sensor is { } before && before != sensor) _filter.ForgetSteerOffset();
        _sensor = sensor;

        double heading = StateEstimator.Wrap(headingRad), imu = data.ImuValid && !data.HasDualHeading ? data.ImuHeading * Math.PI / 180 : double.NaN;
        _filter.Step(new StateEstimator.Inputs
        {
            T = t,
            East = easting,
            North = northing,
            PositionSigmaM = SigmaM(data, bridged),
            SpeedMs = speedMs,
            CourseRad = data.HasDualHeading ? double.NaN : courseRad,
            ImuHeadingRad = imu,
            DualHeadingRad = data.HasDualHeading ? heading : double.NaN,
            SteerRad = steerDeg * Math.PI / 180,
            WheelbaseM = wheelbase,
            HasYawRate = !double.IsNaN(imu) && !double.IsNaN(data.ImuTurnRateDegS),
            YawRateRadS = data.ImuTurnRateDegS * Math.PI / 180,
        });

        bool valid = _filter.Started;
        double de = 0, dn = 0, dh = 0;
        if (valid)
        {
            de = _filter[StateEstimator.E] - easting;
            dn = _filter[StateEstimator.N] - northing;
            dh = StateEstimator.Wrap(_filter[StateEstimator.H] - heading);
        }
        if (!double.IsFinite(de + dn + dh))
        {
            _filter.Reset();
            _blend.Reset();
            return;
        }
        double w = Weight = _blend.Update(t, Math.Sqrt(de * de + dn * dn), dh * 180 / Math.PI, _filter.Ready, valid);
        if (w <= 0) return;
        easting += w * de;
        northing += w * dn;
        headingRad = StateEstimator.Wrap(heading + w * dh);
        if (headingRad < 0) headingRad += 2 * Math.PI;
    }

    // how far the receiver's position can be off, by its fix (m); NaN: none to take
    private static double SigmaM(GpsData data, bool bridged)
    {
        if (bridged) return 0.1;   // dead reckoning: not as good as RTK
        return data.FixQuality switch
        {
            4 => data.DifferentialAge <= FixSmoothing.OldCorrectionS ? 0.02 : 0.1,
            5 => 0.25,
            2 => 0.6,
            1 => 1.5,
            _ => double.NaN,
        };
    }
}
