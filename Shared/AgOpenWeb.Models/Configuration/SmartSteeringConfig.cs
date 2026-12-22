// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AgOpenWeb.Models.Configuration;

/// <summary>What steers along a track while Stanley is off (<see cref="GuidanceConfig.IsStanley"/> wins over it).</summary>
public enum SteerMethod
{
    PurePursuit = 0,
    /// <summary>Model predictive: the tractor simulated a few seconds ahead.</summary>
    Mpc = 1,
    /// <summary>Linear state feedback with the steering's dead time in it.</summary>
    Lqr = 2,
    /// <summary>LQR holds the line, MPC takes the curves and coming onto the line.</summary>
    Hybrid = 3,
}

/// <summary>
/// What the steering learnt about this vehicle: its own offset (degrees: sensor zero, slope) and
/// the steering gear's dead time (s) and turning speeds (degrees a second); 0 = not measured yet.
/// Immutable: a change is another object.
/// </summary>
public sealed record SteerLearnt(double OffsetDeg = 0, double GearDelayS = 0, double GearRightDegS = 0, double GearLeftDegS = 0);

/// <summary>
/// The smart steering functions, each switched on by the operator; all off (the default) the
/// steering is exactly the one without them. Kept with the vehicle profile.
/// </summary>
public class SmartSteeringConfig : ObservableObject
{
    private SteerMethod _method;
    public SteerMethod Method
    {
        get => _method;
        set => SetProperty(ref _method, Enum.IsDefined(value) ? value : SteerMethod.PurePursuit);
    }

    public const int DefaultCalm = 7;
    public const double DefaultHorizonS = 3;

    private int _calm = DefaultCalm;
    /// <summary>The model steering's style: 1 sharp … 10 calm.</summary>
    public int Calm { get => _calm; set => SetProperty(ref _calm, Math.Clamp(value, 1, 10)); }

    private double _horizonS = DefaultHorizonS;
    /// <summary>How far ahead MPC plans on the line (s).</summary>
    public double HorizonS
    {
        get => _horizonS;
        set => SetProperty(ref _horizonS, double.IsFinite(value) ? Math.Clamp(value, 2, 5) : DefaultHorizonS);
    }

    private bool _adaptiveLookAhead;
    /// <summary>Pure Pursuit's look-ahead worked out on every fix (curves, dead time, weaving), with a curve preview.</summary>
    public bool AdaptiveLookAhead { get => _adaptiveLookAhead; set => SetProperty(ref _adaptiveLookAhead, value); }

    private bool _calmSteering;
    /// <summary>Small wobbles of the angle smoothed, never faster than the wheels turn, a smaller dead zone when fast.</summary>
    public bool CalmSteering { get => _calmSteering; set => SetProperty(ref _calmSteering, value); }

    private bool _playCompensation;
    /// <summary>The measured play of the steering made up for.</summary>
    public bool PlayCompensation { get => _playCompensation; set => SetProperty(ref _playCompensation, value); }

    private bool _fixSmoothing;
    /// <summary>The position step of an RTK fix change worked off smoothly, the heading held by the IMU meanwhile.</summary>
    public bool FixSmoothing { get => _fixSmoothing; set => SetProperty(ref _fixSmoothing, value); }

    private SteerLearnt _learnt = new();

    /// <summary>
    /// The figures in use. A profile load (host loop) puts another object here and the GPS cycle
    /// goes on from it; the cycle replaces it with what it learnt (<see cref="TryLearn"/>).
    /// </summary>
    public SteerLearnt Learnt
    {
        get => Volatile.Read(ref _learnt);
        set => Volatile.Write(ref _learnt, value ?? new SteerLearnt());
    }

    /// <summary>The GPS cycle's new figures, unless another profile was loaded since it read <paramref name="from"/>.</summary>
    public bool TryLearn(SteerLearnt from, SteerLearnt now) =>
        ReferenceEquals(Interlocked.CompareExchange(ref _learnt, now, from), from);

    /// <summary>The switches and values back to the defaults (all off); what was learnt stays.</summary>
    public void ResetSettings()
    {
        Method = SteerMethod.PurePursuit;
        Calm = DefaultCalm;
        HorizonS = DefaultHorizonS;
        AdaptiveLookAhead = CalmSteering = PlayCompensation = FixSmoothing = false;
    }
}
