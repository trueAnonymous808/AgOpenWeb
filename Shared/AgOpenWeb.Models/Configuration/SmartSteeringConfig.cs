// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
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
/// the steering gear's dead time (s) and turning speeds (degrees a second), how far it runs beside the line by itself (m, + right)
/// and how much of the wheel angle becomes turning (TurnShare's own text); 0 or empty = not measured yet.
/// Immutable: a change is another object.
/// </summary>
public sealed record SteerLearnt(double OffsetDeg = 0, double GearDelayS = 0, double GearRightDegS = 0, double GearLeftDegS = 0,
    double CentreM = 0, string TurnShare = "");

/// <summary>One line of the tractor check (texts as <see cref="OperatorText.Wire"/>); <paramref name="State"/>: 0 still learning,
/// 1 good, 2 worth a look, 3 wrong.</summary>
public sealed record TractorCheckLine(int State, string Name, string Detail, string Advice);

/// <summary>
/// The automatic tuner's state for the panel, each text as <see cref="OperatorText.Wire"/>: what it is doing, its changes
/// (newest first, each "HH:mm", a tab and the text) and the suggestions its limits hold back. Immutable.
/// </summary>
public sealed record SteerTuneReport(string Status, IReadOnlyList<string> Log, IReadOnlyList<string> Held)
{
    public static readonly SteerTuneReport None = new(string.Empty, Array.Empty<string>(), Array.Empty<string>());
}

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

    private bool _autoTune;
    /// <summary>The steering values tuned by themselves while working, a small step at a time.</summary>
    public bool AutoTune { get => _autoTune; set => SetProperty(ref _autoTune, value); }

    private string _tuneBaseline = string.Empty;
    /// <summary>The steering values from when <see cref="AutoTune"/> was switched on, as its service wrote them: the centre of its limits.</summary>
    public string TuneBaseline { get => _tuneBaseline; set => SetProperty(ref _tuneBaseline, value ?? string.Empty); }

    private bool _lineCentre;
    /// <summary>The steady distance the tractor runs beside the line learnt and taken out.</summary>
    public bool LineCentre { get => _lineCentre; set => SetProperty(ref _lineCentre, value); }

    private bool _turnShare;
    /// <summary>The model steerings reckon with how much the tractor really turns at a wheel angle (soft ground).</summary>
    public bool TurnShare { get => _turnShare; set => SetProperty(ref _turnShare, value); }

    private bool _firmHold;
    /// <summary>The hybrid holds the line more firmly, moving the wheels more.</summary>
    public bool FirmHold { get => _firmHold; set => SetProperty(ref _firmHold, value); }

    private bool _imuHeadingLead;
    /// <summary>The antenna's sideways swing in turns taken off the GPS heading, worked out from the IMU's turn.</summary>
    public bool ImuHeadingLead { get => _imuHeadingLead; set => SetProperty(ref _imuHeadingLead, value); }

    private bool _tractorCheck;
    /// <summary>A message when a part of the steering looks wrong (sensor, motor, play).</summary>
    public bool TractorCheck { get => _tractorCheck; set => SetProperty(ref _tractorCheck, value); }

    private bool _baseWatch;
    /// <summary>A message when the field is worked with another RTK base than the last time.</summary>
    public bool BaseWatch { get => _baseWatch; set => SetProperty(ref _baseWatch, value); }

    private string _zeroHistory = string.Empty;
    /// <summary>Where the steer angle sensor stood straight ahead, day by day (the tractor check's own text).</summary>
    public string ZeroHistory { get => _zeroHistory; set => SetProperty(ref _zeroHistory, value ?? string.Empty); }

    private IReadOnlyList<TractorCheckLine> _tractorChecks = Array.Empty<TractorCheckLine>();
    /// <summary>The tractor check's lines for the panel; not kept. Written on the host loop.</summary>
    public IReadOnlyList<TractorCheckLine> TractorChecks
    {
        get => Volatile.Read(ref _tractorChecks);
        set => Volatile.Write(ref _tractorChecks, value ?? Array.Empty<TractorCheckLine>());
    }

    private SteerTuneReport _tuneReport = SteerTuneReport.None;
    /// <summary>What the automatic tuner is doing, for the panel; not kept. Written on the host loop.</summary>
    public SteerTuneReport TuneReport
    {
        get => Volatile.Read(ref _tuneReport);
        set => Volatile.Write(ref _tuneReport, value ?? SteerTuneReport.None);
    }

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
        AutoTune = LineCentre = TurnShare = FirmHold = ImuHeadingLead = TractorCheck = BaseWatch = false;
        ZeroHistory = string.Empty;
        TuneBaseline = string.Empty;
    }
}
