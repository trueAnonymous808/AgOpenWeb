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
    double CentreM = 0, string TurnShare = "", double GearAnswerPerS = 0);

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

    private SteerTrial? _trial;
    /// <summary>A value the tuner is only trying out (null: none); whatever saves the profile meanwhile writes the kept one.</summary>
    public SteerTrial? Trial { get => Volatile.Read(ref _trial); set => Volatile.Write(ref _trial, value); }

    /// <summary>The steering style and the look ahead as they belong in the file. Set by hand over a tried value: as set.</summary>
    public int CalmToSave => Trial is { IsStyle: true } t && Math.Abs(Calm - t.Tried) < 1e-9 ? (int)Math.Round(t.Kept) : Calm;
    public double HorizonToSave => Trial is { IsStyle: false } t && Math.Abs(HorizonS - t.Tried) < 1e-9 ? t.Kept : HorizonS;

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

    private bool _frontCheck;
    /// <summary>A front taken the wrong way round at the start is put right by the first quick drive (one antenna).</summary>
    public bool FrontCheck { get => _frontCheck; set => SetProperty(ref _frontCheck, value); }

    private static double In(double v, double min, double max, double otherwise) => double.IsFinite(v) ? Math.Clamp(v, min, max) : otherwise;

    private bool _pitMode;
    /// <summary>For a moment after a rock the roll compensation did not take out, the angle changes only slowly.</summary>
    public bool PitMode { get => _pitMode; set => SetProperty(ref _pitMode, value); }

    public const double DefaultPitRateDegS = 4;
    private double _pitRateDegS = DefaultPitRateDegS;
    /// <summary>How fast the angle may change after such a rock (degrees a second).</summary>
    public double PitRateDegS { get => _pitRateDegS; set => SetProperty(ref _pitRateDegS, In(value, 1, 15, DefaultPitRateDegS)); }

    private double _rollShiftS;
    /// <summary>The roll compensation's timing (s): + the roll reading arrives late. 0: as it comes.</summary>
    public double RollShiftS { get => _rollShiftS; set => SetProperty(ref _rollShiftS, In(value, -0.3, 0.3, 0)); }

    private double _rollGain = 1;
    /// <summary>The antenna height that really cancels the swing, as a factor of the one set. 1: the one set.</summary>
    public double RollGain { get => _rollGain; set => SetProperty(ref _rollGain, In(value, 0.5, 1.5, 1)); }

    private double _wasLinMiddle = 1, _wasLinBig = 1;
    /// <summary>The steer angle sensor's linearity: real over read at 12-20 degrees, and from 20 (1: linear).</summary>
    public double WasLinMiddle { get => _wasLinMiddle; set => SetProperty(ref _wasLinMiddle, In(value, 0.85, 1.18, 1)); }
    public double WasLinBig { get => _wasLinBig; set => SetProperty(ref _wasLinBig, In(value, 0.85, 1.18, 1)); }

    private bool _fieldLearning;
    /// <summary>Where the tractor ran off the line before is steered against in advance on the next pass.</summary>
    public bool FieldLearning { get => _fieldLearning; set => SetProperty(ref _fieldLearning, value); }

    private int _fieldPlaces;
    /// <summary>The places learnt on the open field, for the panel; not kept here.</summary>
    public int FieldForgetCount => Volatile.Read(ref _fieldForget);
    private int _fieldForget;
    /// <summary>The operator asked to forget what was learnt on the open field (the host loop's keeper does it).</summary>
    public void ForgetField() => Interlocked.Increment(ref _fieldForget);
    public int FieldPlaces { get => Volatile.Read(ref _fieldPlaces); set => Volatile.Write(ref _fieldPlaces, value); }

    private bool _perTool;
    /// <summary>The steering values are kept for each implement and come back with it.</summary>
    public bool PerTool { get => _perTool; set => SetProperty(ref _perTool, value); }

    private string _toolTunes = string.Empty;
    /// <summary>This vehicle's steering values for each implement (ToolTunes' own text).</summary>
    public string ToolTunes { get => _toolTunes; set => SetProperty(ref _toolTunes, value ?? string.Empty); }

    private bool _estimator;
    /// <summary>The guidance steers from a position worked out from everything known: GPS, IMU, wheel angle and speed.</summary>
    public bool Estimator { get => _estimator; set => SetProperty(ref _estimator, value); }

    private bool _rtkBridge;
    /// <summary>A lost RTK fix is carried on for a while by the speed and the heading.</summary>
    public bool RtkBridge { get => _rtkBridge; set => SetProperty(ref _rtkBridge, value); }

    public const double DefaultBridgeMaxS = 120, DefaultBridgeMaxCm = 10;
    private double _bridgeMaxS = DefaultBridgeMaxS, _bridgeMaxCm = DefaultBridgeMaxCm;
    /// <summary>The longest bridge (s), and the estimated error it ends at (cm).</summary>
    public double BridgeMaxS { get => _bridgeMaxS; set => SetProperty(ref _bridgeMaxS, In(value, 10, 600, DefaultBridgeMaxS)); }
    public double BridgeMaxCm { get => _bridgeMaxCm; set => SetProperty(ref _bridgeMaxCm, In(value, 2, 50, DefaultBridgeMaxCm)); }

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
        Trial = null;
        Method = SteerMethod.PurePursuit;
        Calm = DefaultCalm;
        HorizonS = DefaultHorizonS;
        AdaptiveLookAhead = CalmSteering = PlayCompensation = FixSmoothing = false;
        AutoTune = LineCentre = TurnShare = FirmHold = ImuHeadingLead = TractorCheck = BaseWatch = FrontCheck = false;
        PitMode = FieldLearning = PerTool = Estimator = RtkBridge = false;
        PitRateDegS = DefaultPitRateDegS;
        RollShiftS = 0;
        RollGain = WasLinMiddle = WasLinBig = 1;
        BridgeMaxS = DefaultBridgeMaxS;
        BridgeMaxCm = DefaultBridgeMaxCm;
        ZeroHistory = string.Empty;
        TuneBaseline = string.Empty;
    }
}

/// <summary>The steering style (or the look ahead) as tried out now, and the value to go back to.</summary>
public sealed record SteerTrial(bool IsStyle, double Tried, double Kept);
