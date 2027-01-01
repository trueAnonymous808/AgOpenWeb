// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Models.Track;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.SmartSteering.AutoTune;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>What Pure Pursuit steered along: only a line's (or a contour's) angle has a part against the slope in it, and only a
/// U-turn's the U-turn compensation.</summary>
public enum PursuitOf { Line, RecordedPath, UTurn }

/// <summary>
/// The smart steering functions around the track guidance (<see cref="SmartSteeringConfig"/>): the
/// model steering (MPC, LQR and the hybrid of the two) in place of Pure Pursuit's angle, Pure
/// Pursuit's adaptive look-ahead and curve preview, the handover between the steerings and the
/// play compensation; and what they rest on, the steering gear as measured and the
/// vehicle's own learnt offset. U-turns, contours, recorded paths and reversing keep Pure
/// Pursuit's angle.
///
/// <para><b>Thread.</b> The GPS cycle's worker, as part of its guidance step; nothing here is read
/// from another thread. What it learnt goes to <see cref="SmartSteeringConfig.Learnt"/> (an
/// immutable object, swapped), which the host loop saves and a profile load replaces.</para>
/// </summary>
internal sealed class SmartSteeringStep
{
    /// <summary>The simulator turns by tan(angle) / 2 m (GpsSimulationService): its own wheelbase, whatever the vehicle's.</summary>
    public const double SimWheelbaseM = 2.0;
    /// <summary>The simulator takes the angle on its next tick.</summary>
    public const double SimDeadTimeS = 0.1;
    public const double DefaultDeadTimeS = 0.5, DefaultRateDegS = 25;
    /// <summary>Planned with while the turning speed was never measured: too slow only comes on gently, too fast shoots over the line.</summary>
    public const double UnknownRateDegS = 10;
    /// <summary>The model steers from this speed on (km/h).</summary>
    public const double MinSpeedKmh = 1;
    private const double LqrStepS = 0.1, HistoryS = 2, ModuleStaleS = 3;

    private readonly ConfigurationStore _store;
    private readonly IAutoSteerService _autoSteer;
    private readonly ILogger _logger;

    private readonly MpcSteering _mpc = new();
    private readonly LqrSteering _lqr = new();
    private readonly HybridBlend _blend = new();
    private readonly AdaptiveLookAhead _adaptive = new();
    private readonly SteerHandover _handover = new();
    private readonly SwayFilter _sway = new();
    private readonly PlayCompensation _play = new();
    private readonly HiddenPlay _hidden = new();
    // the motor's own dead time and how firmly it goes for the angle; until measured, as the field recordings of Dec 2026 show it
    private const double UsualMotorDelayS = 0.2, UsualMotorAnswerPerS = 2.3;
    private double _motorDelayS = UsualMotorDelayS, _motorAnswerPerS = UsualMotorAnswerPerS;
    private const double NearLineM = 0.8, NearLineRad = 0.17;
    private const double SoftMotorPerS = 4;      // a firmer one is there before it matters
    private bool _motorKnown;
    private readonly SteerDynamics _gear = new();
    private readonly GearMemory _gearKept = new();
    private readonly LineCentre _centre = new();
    private readonly TurnShare _turnShare = new();
    private readonly PoseAge _age = new();
    private readonly BendTrim _bendTrim = new();
    private double _bendExtraDeg, _bendTrimT = -1e9, _imuHeadingDeg = double.NaN;
    private readonly WheelSteady _wheelSteady = new();
    private readonly OffsetPace _offsetPace = new();
    private readonly TurnGate _turnGate = new();
    private readonly CurveMemory _curve = new();
    private readonly List<Vec2> _path = new();
    private readonly List<(double T, double Deg)> _asked = new();
    private double[] _pending = Array.Empty<double>(), _chain = Array.Empty<double>(), _feedForward = Array.Empty<double>();

    public SmartSteeringStep(ConfigurationStore store, IAutoSteerService autoSteer, ILogger logger)
    {
        _store = store;
        _autoSteer = autoSteer;
        _logger = logger;
    }

    // ---- this fix ----
    private long _start;
    private double _t;                       // s, this fix
    private bool _simulator, _goodData, _moduleHere, _wheelsFree;
    private double _wheelsReading;           // the module's reading (degrees), the last angle asked without one
    private double _wheels;                  // the angle they really stand at (the sensor's linearity taken into account)
    private bool _byModel, _finished;

    private SteerLearnt _learnt = new();     // the object the figures here came from, or went to
    private double _offsetDeg, _lastDeg, _sentDeg = double.NaN;
    private double _lastSolveT = -1e9, _lastMpcT = -1e9, _analyzedT = -1e9, _earlyT = -1e9;
    private const double OntoLineM = 0.5;
    private bool _onLine;
    private double _learnT = -1e9, _learnWheels, _fastLearnUntil = -1e9;
    private double _solveMs, _errorLoggedT = -1e9;
    private double _centreM;                 // how far the guidance was moved this fix for the learnt centre
    private bool _centreAsked;
    private double _shareSavedT = -1e9;
    private double _shareMiddle, _shareBig;   // and its linearity
    private int _shareCpd, _shareAckermann;  // the sensor's scale the turning share was learnt with
    private SteerZero? _zero;                // the module's sensor zero the offset goes with

    private SmartSteeringConfig Config => _store.SmartSteering;
    private bool Stanley => _store.Guidance.IsStanley;
    /// <summary>By iLQR near the line, MPC coming onto it and in turns: asked for, or chosen by the automatic mode.</summary>
    private bool Planned => Config.Method is SteerMethod.Ilqr or SteerMethod.Auto;
    private bool ModelSteers => !Stanley && Config.Method != SteerMethod.PurePursuit;
    private bool Adaptive => !Stanley && !ModelSteers && Config.AdaptiveLookAhead;

    /// <summary>What was learnt on the field, in the position the guidance sees this fix (m, + right).</summary>
    internal double FieldShiftM { get; set; }
    /// <summary>All the guidance sees the tractor moved aside on purpose this fix: the learnt middle, the field, the implement
    /// (m, + right of the tractor). No movement of the tractor's own.</summary>
    internal double AsideM { get; set; }
    /// <summary>The slide sideways the model steerings have learnt (m/s, + right of the line).</summary>
    internal double SlideMs => _sway.SlideMs;
    /// <summary>In a bend tighter than this (1/m) the tractor runs beside the line for other reasons than a slide.</summary>
    internal const double SlideLearnCurvature = 0.02;

    /// <summary>
    /// Before the fix is located: the wheels' angle (degrees, straight ahead not taken into account); NaN without a steer module.
    /// </summary>
    internal double WheelsNow()
    {
        if ((DateTime.UtcNow - _autoSteer.LastSteerDataUtc).TotalSeconds >= ModuleStaleS) return double.NaN;
        double reading = _autoSteer.LastSteerData.ActualSteerAngle;
        return _hidden.Wheels(reading * WasLinearity.Factor(reading, Config.WasLinMiddle, Config.WasLinBig));
    }

    /// <summary>The same as the angle that turns the tractor: with the offset and the share of it that turns.</summary>
    internal double TurningNow(double speedMs) => WheelsToModel(WheelsNow(), speedMs) + _offsetDeg;

    /// <summary>The learnt own offset (degrees), MPC's share in the hybrid and whether the model gave the last angle: for tests.</summary>
    public double OffsetDeg => _offsetDeg;
    public double MpcShare => Planned ? _ilqrSteers ? 0 : 1 : _blend.MpcShare;
    /// <summary>The sharpest bend seen ahead (1/m) when the program chose between iLQR and MPC: for tests.</summary>
    internal double BendAhead { get; private set; }
    public bool LastByModel { get; private set; }

    /// <summary>This fix's time (s), what was sent on the fix before (NaN: nothing) and the wheels' reading, for the sample.</summary>
    public double T => _t;
    public double SentBeforeDeg { get; private set; } = double.NaN;
    public double WheelsReadingDeg => _wheelsReading;
    /// <summary>The clock of the fix going on (s).</summary>
    internal double Seconds => _t;
    public bool ModuleHere => _moduleHere;
    public bool ModuleSteers => _moduleHere && !_wheelsFree;
    /// <summary>The learnt offset, once something learnt it (NaN: not); the play as measured.</summary>
    public double KnownOffsetDeg => Math.Abs(_offsetDeg) > 1e-9 ? _offsetDeg : double.NaN;
    public double PlayDeg => _hidden.PlayDeg > 0 ? _hidden.PlayDeg + (double.IsNaN(_gear.BacklashDeg) ? 0 : _gear.BacklashDeg) : _gear.BacklashDeg;
    /// <summary>The play behind the sensor (degrees; 0: none seen).</summary>
    public double HiddenPlayDeg => _hidden.PlayDeg;

    /// <summary>The steering's dead time (s) and turning speed (degrees a second): as measured, and safe guesses until then.</summary>
    public double DeadTimeS => _simulator ? SimDeadTimeS : double.IsNaN(_gearKept.DelayS) ? DefaultDeadTimeS
        : Math.Clamp(SteerDynamics.PlannedDelayS(_gearKept.DelayS, _gearKept.AnswerPerS), 0, 1);
    public double TurnRateDegS => _simulator || double.IsNaN(_gearKept.SlowerDegS) ? DefaultRateDegS : Math.Clamp(_gearKept.SlowerDegS, 5, 60);

    // (the simulator's wheels do not lag)
    private double WheelLagS => _simulator ? 0 : CurveMemory.LagS(_gearKept.AnswerPerS);

    /// <summary>How fast the wheels turn, as far as it is known (degrees a second).</summary>
    public double RateDegS => PlanRateDegS(double.NaN);

    private double PlanRateDegS(double sideDegS)
    {
        if (_simulator) return DefaultRateDegS;
        if (double.IsNaN(_gearKept.SlowerDegS)) return _gearKept.SupposedDegS(UnknownRateDegS);
        return double.IsNaN(sideDegS) ? TurnRateDegS : Math.Clamp(sideDegS, 5, 60);
    }

    /// <summary>
    /// The share of that speed the wheels keep up over a whole swing. As good as never known the first time onto a line: with
    /// less room for the way back then, combines on uneven ground ran over it by a metre and more.
    /// </summary>
    public double MeanRateShare => _simulator ? 1 : double.IsNaN(_gear.MeanRateShare) ? UnknownMeanShare : _gear.MeanRateShare;
    private const double UnknownMeanShare = 0.6, StraightM = 150;   // no longer straight: a bend of this radius

    private double WheelbaseM => _simulator ? SimWheelbaseM : _store.Vehicle.Wheelbase;

    /// <summary>The start of a fix, before the guidance: the clock, the wheels' angle, another profile's figures.</summary>
    /// <param name="goodData">Settled RTK data: only then something is learnt.</param>
    public void Begin(bool simulator, bool goodData)
    {
        long now = Clock.Current.GetTimestamp();
        if (_start == 0) _start = now;
        _t = Clock.Current.ElapsedSeconds(_start, now);
        _goodData = goodData;
        // (in the dead zone the module kept the angle sent before: the models must not count on the last one asked)
        if (_finished && _autoSteer.IsInDeadZone && _asked.Count > 1) _asked.RemoveAt(_asked.Count - 1);
        _byModel = _finished = _centreAsked = false;
        _centreM = 0;
        // (in the dead zone the module goes on with the angle from before it)
        if (double.IsNaN(_sentDeg) || double.IsNaN(SentBeforeDeg) || !_autoSteer.IsInDeadZone) SentBeforeDeg = _sentDeg;

        if (simulator != _simulator)
        {
            // the simulator is not that tractor: nothing of the one goes to the other
            _simulator = simulator;
            Forget();
            Adopt(Config.Learnt);
        }
        else if (!ReferenceEquals(Config.Learnt, _learnt)) Adopt(Config.Learnt);

        var steer = _autoSteer.LastSteerData;
        _moduleHere = !simulator && (DateTime.UtcNow - _autoSteer.LastSteerDataUtc).TotalSeconds < ModuleStaleS;
        _wheelsFree = steer.SteerSwitchActive;   // the module says it does not steer now
        _wheelsReading = _moduleHere ? steer.ActualSteerAngle : double.IsNaN(_sentDeg) ? 0 : _sentDeg;
        if (_moduleHere) _guard.Seen(_wheelsReading);
        _wheels = _simulator ? _wheelsReading : _wheelsReading * WasLinearity.Factor(_wheelsReading, Config.WasLinMiddle, Config.WasLinBig);
        FollowZero();
    }

    private void Adopt(SteerLearnt learnt)
    {
        _learnt = learnt;
        _offsetDeg = _simulator ? 0 : SteerOffset.Clamp(learnt.OffsetDeg);
        _gearKept.Load(learnt.GearDelayS, learnt.GearRightDegS, learnt.GearLeftDegS, learnt.GearAnswerPerS);
        _gear.Reset();
        _centre.Load(_simulator ? 0 : learnt.CentreM);
        _turnShare.Load(_simulator ? "" : learnt.TurnShare);
        _hidden.Load(_simulator ? 0 : learnt.HiddenPlayDeg);
        bool known = learnt.MotorAnswerPerS > 0;
        _motorDelayS = known ? Math.Clamp(learnt.MotorDelayS, 0, 0.8) : UsualMotorDelayS;
        _motorAnswerPerS = known ? Math.Clamp(learnt.MotorAnswerPerS, 0.8, 15) : UsualMotorAnswerPerS;
        _motorKnown = known;
        _bendTrim.Reset();
        _weave.Forget();
        _shareCpd = 0;
        _shareMiddle = _shareBig = 0;
    }

    private void Forget()
    {
        _handover.Reset();
        _sway.Reset();
        _play.Reset();
        _blend.Reset();
        _adaptive.Reset();
        _mpc.ForgetWarmStart();
        _wheelSteady.Reset();
        _asked.Clear();
        _turnGate.Reset();
        _sentDeg = double.NaN;
        _lastSolveT = _lastMpcT = _turnT = -1e9;
    }

    // a new sensor zero moves the reading at the same wheel position: the learnt offset moves back by as much, and is
    // learnt again quickly for ten seconds
    private void FollowZero()
    {
        var zero = _store.AutoSteer.ModuleZero;
        if (ReferenceEquals(zero, _zero)) return;
        var before = _zero;
        _zero = zero;
        if (zero is { WithProfile: true }) { _shareCpd = 0; _shareMiddle = _shareBig = 0; }   // the turning share of that profile goes with its own scale
        if (before == null || zero == null || zero.WithProfile || _simulator) return;
        if (before.WasOffset == zero.WasOffset && before.CountsPerDegree == zero.CountsPerDegree && before.Ackermann == zero.Ackermann) return;
        // the sensor was turned or fitted anew: how the wheels turned the tractor at its old readings says nothing any more
        int scale = _autoSteer.LastSensorData.WasOffsetScale;
        bool sensorMoved = Math.Abs(zero.WasOffset - before.WasOffset) / Math.Max(1, zero.CountsPerDegree * scale) > SteerOffset.SensorMovedDeg;
        if (sensorMoved) { _turnShare.Forget(); _age.Forget(); }
        // the scale first: the reading straight ahead is scaled with the rest, and the zero's step counts in the new one
        double offset = SteerOffset.AfterScaleChange(_offsetDeg, before.CountsPerDegree, zero.CountsPerDegree, before.Ackermann, zero.Ackermann, scale);
        int cpd = (int)Math.Round(zero.CountsPerDegree);
        _offsetDeg = sensorMoved ? SteerOffset.AfterSensorMoved(offset, before.WasOffset, zero.WasOffset, cpd, zero.Ackermann, scale)
            : SteerOffset.AfterZeroChange(offset, before.WasOffset, zero.WasOffset, cpd, zero.Ackermann, scale);
        _fastLearnUntil = _t + 10;
        Publish(true);
    }

    // ---- the middle of the line, and the turning the wheels' angle is worth ----

    private readonly SensorGuard _guard = new();
    public static readonly string WheelSensorReason = OperatorText.Say("AutoSteer disengaged - the tractor turns otherwise than the wheel angle sensor says: check the sensor and its cable").Wire;
    public static readonly string NotFollowingReason = OperatorText.Say("AutoSteer disengaged - the wheels do not follow: check the steering motor, and the wheel angle sensor with its cable").Wire;

    /// <summary>
    /// AutoSteer steers, and the tractor turns otherwise than the wheel angle sensor says, or the wheels do not follow
    /// (<see cref="SensorGuard"/>): why it must go off; null: all is well.
    /// </summary>
    /// <param name="headingRad">By the IMU or two antennas; NaN: from the fixes only, which says too little.</param>
    public string? SensorWrong(bool steering, double headingRad, double speedMs)
    {
        if (steering && _moduleHere && !_wheelsFree && !double.IsNaN(_sentDeg))
            return _guard.NotFollowing(_t, _wheelsReading, _sentDeg, speedMs) ? NotFollowingReason
                : _guard.Step(_t, _wheels + _offsetDeg, _sentDeg + _offsetDeg, headingRad, speedMs, WheelbaseM, HalfBentDeg) ? WheelSensorReason : null;
        _guard.Reset();
        return null;
    }

    /// <summary>
    /// How far to move the position the guidance sees (m, + right of the line in the driving direction) so that the tractor's
    /// own steady distance beside the line goes. Eased in and out; nothing in the simulator.
    /// </summary>
    public double CentreShift(bool isReverse, double speedKmh)
    {
        _centreAsked = true;
        bool holding = !isReverse && Math.Abs(speedKmh) > MinSpeedKmh && !_simulator;
        double shift = _centre.Apply(_t, holding);
        return _centreM = holding ? shift : 0;
    }

    // the real distance off the line: learnt on a straight stretch only, in a bend the tractor runs beside it for other reasons
    private void LearnCentre(double offLineM, double v, bool isReverse, bool straightTrack)
    {
        bool straight = straightTrack || (_path.Count > 1 && Math.Abs(AdaptiveLookAhead.TightestCurvature(_path, 2 + v)) < 0.01);
        _centre.Learn(_t, offLineM, _goodData && !isReverse && !_simulator && v * 3.6 > 3 && straight);
        if (Math.Abs(_centre.LearntM - _learnt.CentreM) >= 0.005) Publish(false);
    }

    private bool ShareUsed => !_simulator;

    // an angle of the wheels (straight ahead at minus the offset) as the turning it makes, on the same scale; and back
    private double WheelsToModel(double wheelsDeg, double v) =>
        ShareUsed ? _turnShare.Turning(wheelsDeg + _offsetDeg, v * 3.6) - _offsetDeg - _bendExtraDeg : wheelsDeg;
    // the wheels' speed (degrees a second) as the speed the turning changes with
    private double RateToModel(double rateDegS, double v) => ShareUsed ? rateDegS * _turnShare.RateShare(v * 3.6) : rateDegS;
    private double ModelToWheels(double modelDeg, double v, double maxDeg) =>
        ShareUsed ? Math.Clamp(_turnShare.WheelsFor(modelDeg + _offsetDeg + _bendExtraDeg, v * 3.6) - _offsetDeg, -maxDeg, maxDeg) : modelDeg;

    // Once a fix, before the model works out its angle. In a bend: what the tractor turns less there than reckoned with, on
    // top of the bend's own angle (BendTrim). wheels: as they stand, the side-hill part out.
    private void StepBend(double v, double wheelbase, double wheels)
    {
        double dt = _t - _bendTrimT;
        _bendTrimT = _t;
        _curve.Step(_t, v, _path);
        if (!ShareUsed) { _bendExtraDeg = 0; return; }
        _bendTrim.Learn(_t, _turnShare.Turning(wheels + _offsetDeg, v * 3.6), _imuHeadingDeg, v, wheelbase, v * 3.6 > 3 && _moduleHere && _goodData);
        double want = Math.Atan(wheelbase * _curve.At(_path, v * (DeadTimeS + WheelLagS))) * 180 / Math.PI;
        double now = _bendTrim.ExtraDeg(want, Math.Abs(_turnShare.Turning(Math.Sign(want) * Math.Abs(_store.Vehicle.MaxSteerAngle), v * 3.6)));
        _bendExtraDeg = dt > 1 ? now : _bendExtraDeg + (now - _bendExtraDeg) * Math.Min(1, dt / 0.3);
    }

    /// <summary>How much later than usual the receiver's messages come (s), as measured; 0: as usual, or not known.</summary>
    public double ReceiverLateS => _age.LateS;

    /// <summary>One fix, whoever steers: how the tractor leans (degrees; NaN: not measured).</summary>
    public void Lean(double rollDeg) => _sway.Lean(_t, rollDeg);

    /// <summary>One fix, whoever steers: how much the tractor turned at the wheels' angle, by the IMU (degrees; NaN: none), and by
    /// what there is without one: the two antennas, or the fixes.</summary>
    public void LearnTurning(double imuHeadingDeg, double speedMs, bool isReverse, double roll, double otherHeadingDeg = double.NaN)
    {
        if (_simulator) { _imuHeadingDeg = imuHeadingDeg; return; }
        _hidden.Bends = Articulated;
        _hidden.Step(_t, _wheels, double.IsNaN(imuHeadingDeg) ? otherHeadingDeg : imuHeadingDeg, speedMs, WheelbaseM, !isReverse && speedMs * 3.6 > 3 && _moduleHere && _goodData);
        imuHeadingDeg -= HalfBentDeg;
        otherHeadingDeg -= HalfBentDeg;
        _imuHeadingDeg = imuHeadingDeg;
        // (as the module has them: a scale being set in the settings counts once it is sent)
        int cpd = (int)Math.Round(_zero?.CountsPerDegree ?? _store.AutoSteer.CountsPerDegree), ackermann = _zero?.Ackermann ?? _store.AutoSteer.Ackermann;
        if (cpd != _shareCpd || ackermann != _shareAckermann)
        {
            if (_shareCpd > 0 && cpd > 0 && _shareAckermann > 0 && ackermann > 0)
            {
                double finer = _shareCpd / (double)cpd;
                _turnShare.ScaleChanged(finer * ackermann / _shareAckermann, finer);
            }
            _shareCpd = cpd;
            _shareAckermann = ackermann;
        }
        double middle = Config.WasLinMiddle, big = Config.WasLinBig;
        if (middle != _shareMiddle || big != _shareBig)
        {
            if (_shareMiddle > 0 && _shareBig > 0) _turnShare.LinearityChanged(_shareMiddle, _shareBig, middle, big);
            _shareMiddle = middle;
            _shareBig = big;
        }
        double wheels = (_moduleHere ? _hidden.Wheels(_wheels) : _wheels) - roll * -_store.AutoSteer.SideHillCompensation + _offsetDeg;
        _turnShare.Learn(_t, wheels, imuHeadingDeg, speedMs, WheelbaseM, !isReverse && speedMs * 3.6 > 3 && _moduleHere && _goodData);
        _age.Learn(_t, WheelsToModel(wheels - _offsetDeg, speedMs) + _offsetDeg, _store.Connections.IsDualGps ? otherHeadingDeg : imuHeadingDeg, speedMs, WheelbaseM,
            !isReverse && speedMs * 3.6 > 3 && _moduleHere && _goodData);
        if (_t - _shareSavedT < 120) return;
        _shareSavedT = _t;
        if (_turnShare.Save() != _learnt.TurnShare) Publish(true);
    }

    // ---- the look-ahead ----

    /// <summary>Pure Pursuit's look-ahead on the track (m): as the settings give it, or adapted to the curve ahead (as of the
    /// fix before), the dead time and weaving.</summary>
    public double LookAhead(double baseM, double speedKmh, bool isReverse, double offLineM) =>
        WithRoomForTheWheels(Adapt(baseM, speedKmh, isReverse, offLineM, double.NaN), speedKmh, isReverse, offLineM);

    /// <summary>The same in a U-turn of the radius; the model steerings' U-turns (Pure Pursuit drives them) take it too.</summary>
    public double LookAheadInTurn(double baseM, double speedKmh, bool isReverse, double offLineM, double radiusM) =>
        Adapt(baseM, speedKmh, isReverse, offLineM, 1 / Math.Max(2, radiusM));

    // Coming onto the line from off or across it: far enough ahead for the wheels to be turned back in time. The look-ahead of
    // the settings alone swung a steering of 14 degrees a second 4 m to either side at 10 km/h, on and on. On the line as set.
    private double WithRoomForTheWheels(double lookAheadM, double speedKmh, bool isReverse, double offLineM)
    {
        double v = Math.Abs(speedKmh) / 3.6;
        double least = 0;
        if (!Stanley && !ModelSteers && !isReverse && v * 3.6 > MinSpeedKmh && _t - _headingOffT < 1)
            least = AdaptiveLookAhead.WayBackM(lookAheadM, v, DeadTimeS + WheelLagS, RateToModel(PlanRateDegS(double.NaN), v), WheelbaseM, offLineM, _headingOffDeg);
        // longer at once, back no faster than the look-ahead moves elsewhere
        double was = _roomT, dt = Math.Clamp(_t - was, 0, 0.5);
        _roomT = _t;
        _roomM = Math.Max(least, _t - was > 2 ? 0 : _roomM - AdaptiveLookAhead.ChangePerS * dt);   // (not from before a pause: another place)
        return Math.Max(lookAheadM, _roomM);
    }

    private double _headingOffDeg, _headingOffT = -1e9, _roomM, _roomT;

    private double Adapt(double baseM, double speedKmh, bool isReverse, double offLineM, double turnCurvature)
    {
        bool turn = !double.IsNaN(turnCurvature);
        double kmh = Math.Abs(speedKmh);
        if (!(Adaptive || (turn && ModelSteers)) || isReverse || kmh < MinSpeedKmh)
        {
            _adaptive.Reset();
            return baseM;
        }
        double v = kmh / 3.6;
        double curvature = turn ? turnCurvature : AdaptiveLookAhead.TightestCurvature(_path, baseM + v * DeadTimeS);
        return _adaptive.Adapt(_t, baseM, v, DeadTimeS, curvature, offLineM, !turn);
    }

    // ---- the angle along the track ----

    /// <summary>
    /// The angle along the track (degrees, the side-hill part in it, within the limit): the model's when one is chosen and it
    /// can steer now, Pure Pursuit's with the curve preview, or the guidance's own as it is.
    /// </summary>
    public double Track(TrackGuidanceInput input, TrackGuidanceOutput output)
    {
        double kmh = Math.Abs(input.AvgSpeed);
        bool curved = input.Track!.Points.Count > 2;
        bool onLine = Math.Abs(output.DistanceFromLinePivot) < 32000;
        _headingOffDeg = output.HeadingErrorDegrees;
        _headingOffT = onLine ? _t : -1e9;
        // (the models learn it with the angle they work out)
        if (!ModelSteers && onLine && !input.IsReverse && kmh > MinSpeedKmh)
        {
            double lean = input.ImuRoll != 88888 ? input.ImuRoll * -input.SideHillCompFactor : 0;
            Learn(input.PivotPosition.Heading, kmh / 3.6, WheelbaseM, _wheels - lean, input.ImuRoll);
        }
        if (!ModelSteers && !Adaptive)
        {
            if (onLine)
            {
                if (curved && !input.IsReverse) FillPath(input.Track!, output, 10);
                LearnCentre(output.CrossTrackError - _centreM - FieldShiftM, kmh / 3.6, input.IsReverse, !curved);
            }
            return output.SteerAngle;
        }
        if (input.IsReverse || kmh < MinSpeedKmh || Math.Abs(output.DistanceFromLinePivot) >= 32000)
        {
            _path.Clear();
            NotNow();
            return output.SteerAngle;
        }
        double v = kmh / 3.6;
        FillPath(input.Track!, output, Math.Max(25, v * (Config.HorizonS + 1) + 10));
        LearnCentre(output.CrossTrackError - _centreM - FieldShiftM, v, false, !curved);
        bool begun = ModelSteers && JoinTurn(input.PivotPosition, v);
        double sideHill = input.ImuRoll != 88888 ? input.ImuRoll * -input.SideHillCompFactor : 0;
        double deg;
        if (ModelSteers)
        {
            _inTurn = StillTurned(output.CrossTrackError, input.PivotPosition.Heading, sideHill) || begun;
            _easedPath = begun && _easing.WayM > 0;
            deg = ModelDeg(input.PivotPosition, v, sideHill, input.ImuRoll, input.MaxSteerAngle);
            _inTurn = _easedPath = false;
            if (!double.IsFinite(deg)) return output.SteerAngle;
            _byModel = true;
            deg += sideHill;
        }
        else
        {
            if (input.Track!.Points.Count == 2) return output.SteerAngle;   // a straight line: nothing to see coming
            if (_path.Count < 2) return output.SteerAngle;
            _curve.Step(_t, v, _path);
            deg = output.SteerAngle + PathAhead.CurvePreviewDeg(_path, _curve, input.GoalPointDistance, v, DeadTimeS, WheelLagS, WheelbaseM, TurnRateDegS);
        }
        return Math.Clamp(deg, -input.MaxSteerAngle, input.MaxSteerAngle);
    }

    // the line ahead from the closest point, in the driving direction
    private void FillPath(Models.Track.Track track, TrackGuidanceOutput output, double lengthM)
    {
        _path.Clear();
        Vec2 at = output.ClosestPointPivot;
        _path.Add(at);
        var points = track.Points;
        bool same = output.State.IsHeadingSameWay;
        if (track.IsABLine)
        {
            double heading = Math.Atan2(points[1].Easting - points[0].Easting, points[1].Northing - points[0].Northing);
            double way = same ? lengthM : -lengthM;
            _path.Add(new Vec2(at.Easting + Math.Sin(heading) * way, at.Northing + Math.Cos(heading) * way));
            return;
        }
        int step = same ? 1 : -1;
        int i = same ? output.CurrentLocationIndex + 1 : output.CurrentLocationIndex;
        double gone = 0;
        for (int n = 0; n < points.Count && gone < lengthM; n++, i += step)
        {
            if (i < 0 || i >= points.Count)
            {
                if (!track.IsClosed) break;
                i = i < 0 ? points.Count - 1 : 0;
            }
            Vec2 last = _path[^1];
            double de = points[i].Easting - last.Easting, dn = points[i].Northing - last.Northing;
            double len = Math.Sqrt(de * de + dn * dn);
            if (len < 0.05) continue;   // on top of each other: no direction in it
            gone += len;
            _path.Add(new Vec2(points[i].Easting, points[i].Northing));
        }
        PathAhead.DropPointAtStart(_path);
    }

    /// <summary>
    /// The coarser search of a computer too slow for the fine one. Null: by the time it takes. A simulated drive says which:
    /// it is the same on a computer busy with other tests then.
    /// </summary>
    public bool? CoarseSearch { get; set; }

    /// <summary>The planned U-turn the tractor will leave its pass by, not begun yet; null: none.</summary>
    public IReadOnlyList<Vec3>? TurnAhead { get; set; }

    /// <summary>The passes at the two ends of that turn, or of the one being driven.</summary>
    public YouTurn.TurnEnds TurnEnds { get; set; }

    /// <summary>
    /// The path ahead goes over into the planned turn where that leaves the pass. Known only once the tractor was on it, the turn
    /// was begun from straight wheels: a motor of 9 degrees a second was metres late, and swung out of the turn.
    /// True: the turn's own plan steers already. It leads the wheels over just where the turn begins; handed over there only, they
    /// were on their way since two metres before it, went back and came again.
    /// </summary>
    private bool JoinTurn(Vec3 pivot, double v)
    {
        if (TurnAhead is not { Count: > 2 } planned || _path.Count < 2) return false;
        var turn = Eased(planned, v);
        Vec3 start = turn[0];
        double sooner = _easing.WayM > 0 ? v * TurnPlanAheadS + 1 : 0, before = 0;
        double gone = (pivot.Easting - start.Easting) * Math.Sin(start.Heading) + (pivot.Northing - start.Northing) * Math.Cos(start.Heading);
        double aside = (pivot.Easting - start.Easting) * Math.Cos(start.Heading) - (pivot.Northing - start.Northing) * Math.Sin(start.Heading);
        if (_easing.WayM > 0 && gone > 0 && gone < _easing.WayM && Math.Abs(aside) < 0.5 && Math.Abs(PathAhead.Wrap(pivot.Heading - start.Heading)) < 0.6)
            return FillTurnPath(planned, turn, pivot, true);
        for (int i = 0; i + 1 < _path.Count; i++)
        {
            double de = _path[i + 1].Easting - _path[i].Easting, dn = _path[i + 1].Northing - _path[i].Northing;
            double len = Math.Sqrt(de * de + dn * dn);
            if (len < 0.01) continue;
            double along = ((start.Easting - _path[i].Easting) * de + (start.Northing - _path[i].Northing) * dn) / len;
            double beside = ((start.Easting - _path[i].Easting) * dn - (start.Northing - _path[i].Northing) * de) / len;
            if (along < 0 || along > len || Math.Abs(beside) > 0.5) { before += len; continue; }
            if (Math.Abs(PathAhead.Wrap(Math.Atan2(turn[1].Easting - start.Easting, turn[1].Northing - start.Northing) - Math.Atan2(de, dn))) > 0.6) return false;
            _path.RemoveRange(i + 1, _path.Count - i - 1);
            // (the pass's own points to the turn: the heading here is read off the next bend, which may be 20 m away)
            Vec2 from = _path[i];
            for (double d = Math.Max(1, along - 3); d < along - 0.5; d += 1) _path.Add(new Vec2(from.Easting + de / len * d, from.Northing + dn / len * d));
            // The eased turn is come onto by its tangent, a curved pass is a centimetre or two beside that: with a point of the
            // pass 70 cm before it, it was a bend of 6 degrees one way and one of 4 the other, and the wheels were sent after them
            while (_easing.WayM > 0 && _path.Count > 1 && Math.Abs(_path[^1].Easting - start.Easting) + Math.Abs(_path[^1].Northing - start.Northing) < JoinWithinM)
                _path.RemoveAt(_path.Count - 1);
            foreach (var p in turn)
            {
                double e = p.Easting - _path[^1].Easting, n = p.Northing - _path[^1].Northing;
                if (e * e + n * n > 0.05 * 0.05) _path.Add(new Vec2(p.Easting, p.Northing));
            }
            OnAlongThePass(turn);
            PathAhead.DropPointAtStart(_path);
            return before + along < sooner;
        }
        return false;
    }

    private const double TurnPlanAheadS = 2, JoinWithinM = 3;

    // ---- the angle along a U-turn ----

    private double _turnT = -1e9;   // when it was last driven
    private const double AfterTurnS = 6, StraightDeg = 1.5, AfterTurnNearM = 1.5, AfterTurnNearRad = 0.6;

    // Handed over from its U-turn, the tractor is near the pass and all but along it, and the wheels are still turned: a motor of
    // 10 degrees a second needs two seconds for them. The methods for the line, which go by how far off it is, took that for
    // holding the line, and one tractor in eight ran over it, its implement 30 cm and more beside the pass where the work
    // begins. The U-turn's own steering, which looks as far ahead as the wheels need, goes on until they are straight.
    internal bool TurnJustDriven => _t - _turnT <= AfterTurnS;
    private bool StillTurned(double off, double heading, double sideHill)
    {
        double since = _t - _turnT;
        if (since > AfterTurnS) return false;
        bool near = Math.Abs(off) < AfterTurnNearM && _path.Count > 1 && Math.Abs(PathAhead.Wrap(heading - PathAhead.StartHeading(_path))) < AfterTurnNearRad;
        if (near && (since < 0.5 || Math.Abs(_wheels - sideHill + _offsetDeg) >= StraightDeg)) return true;
        _turnT = -1e9;
        return false;
    }

    private Vec3 _turnFirst;
    private int _turnCount, _turnPoints, _turnAt;
    /// <summary>Where on the turn the tractor is, as a point of the planned one.</summary>
    internal int TurnPoint => (int)Math.Round(_easing.OfPlanned(_turnAt / (double)Math.Max(1, _turnPoints)) * _turnCount);

    /// <summary>
    /// The angle along the path of a U-turn (degrees, within the limit): MPC plans it with the wheels'
    /// own speed. Pure Pursuit asks for the arc only where it begins; with 19 degrees a second and an S before the arc the
    /// tractor swung wider and wider, 4 m off the path, and the turn was given up beside the fence. NaN: Pure Pursuit's stays.
    /// </summary>
    public double Turn(IReadOnlyList<Vec3> turnPath, Vec3 pivot, double speedKmh, bool isReverse, double maxDeg)
    {
        return TurnsByModel ? Along(turnPath, pivot, speedKmh, isReverse, maxDeg, false) : double.NaN;
    }

    /// <summary>
    /// The same along any path of points, in the way it is driven: the contour's line, a recorded route. Their own Pure Pursuit
    /// looks a few metres ahead whatever the wheels need: 24 cm beside a route, where a line is held within 5. NaN: theirs stays.
    /// </summary>
    public double Along(IReadOnlyList<Vec3> turnPath, Vec3 pivot, double speedKmh, bool isReverse, double maxDeg, bool calmed = true, double rollDeg = double.NaN)
    {
        double kmh = Math.Abs(speedKmh);
        if (!(_simulator || _moduleHere) || isReverse || kmh < MinSpeedKmh || turnPath.Count < 3) return double.NaN;
        if (!FillTurnPath(turnPath, calmed ? turnPath : Eased(turnPath, kmh / 3.6), pivot, !calmed)) { NotNow(); return double.NaN; }
        AsideM = FieldShiftM = 0;
        _calmed = calmed;
        // held as a line is, by the chosen method, with the learnt centre and the slope: driven as a turn, the tractor
        // stayed 30 cm beside a contour on a slope for as long as it lasted
        bool held = calmed && ModelSteers;
        double v = kmh / 3.6, sideHill = held && !double.IsNaN(rollDeg) ? rollDeg * -_store.AutoSteer.SideHillCompensation : 0;
        if (held)
        {
            double pe = _path[1].Easting - _path[0].Easting, pn = _path[1].Northing - _path[0].Northing, len = Math.Sqrt(pe * pe + pn * pn);
            pe /= len;
            pn /= len;
            LearnCentre((pivot.Easting - _path[0].Easting) * pn - (pivot.Northing - _path[0].Northing) * pe, v, false, false);
            double shift = AsideM = CentreShift(false, kmh);
            pivot = new Vec3(pivot.Easting + shift * pn, pivot.Northing - shift * pe, pivot.Heading);
        }
        (_inTurn, _onWay) = (!held, held);
        _easedPath = !calmed && _easing.WayM > 0;
        if (!calmed) _turnT = _t;
        double deg = ModelDeg(pivot, v, sideHill, held ? rollDeg : double.NaN, maxDeg) + sideHill;
        _inTurn = _onWay = _easedPath = false;
        if (!double.IsFinite(deg)) return double.NaN;
        _byModel = true;
        return Math.Clamp(deg, -maxDeg, maxDeg);
    }

    private readonly TurnEasing _easing = new();

    // the planned turn as the wheels can drive it at this speed
    private IReadOnlyList<Vec3> Eased(IReadOnlyList<Vec3> turn, double v) =>
        _easedTurn = _easing.Eased(turn, WheelbaseM, v, RateToModel(PlanRateDegS(double.NaN), v), TurnEnds);
    private IReadOnlyList<Vec3>? _easedTurn;

    private bool _easedPath;   // the path is a turn eased for the wheels: the plan starts from the angle it asks for itself
    private bool _inTurn, _calmed, _onWay;   // _onWay: along a contour or a route, held as a line is
    // Neither an IMU nor two antennas: the heading comes from the fixes and jumps by a degree, and the wheels went after it, 9
    // degrees from side to side. Calmer by this much they stand still, as close to the line; not in a bend, which it would cut.
    private readonly WeaveWatch _weave = new();
    private double WeaveCalm => Math.Round(_weave.Calm * 2) / 2;
    private double _gpsCalm;   // 1 on a straight, 0 in a bend of 100 m and tighter, or with an IMU
    private const double GpsOnlyCalmMpc = 6, GpsOnlyCalmLqr = 2;
    // (the wheels from one side to the other within it, and heavier on the heading: the pass after the turn is come onto straight)
    // (a slow motor needs longer than that: its whole way from lock to lock)
    private const double TurnHorizonS = 3.5, TurnWeightHeading = 2, LockToLockDeg = 60;

    /// <summary>
    /// Whether the model drives the U-turns: with every method, half as far beside the path as Pure Pursuit. Not where Pure
    /// Pursuit or Stanley was given a U-turn compensation of its own: that setting stays the driver's. And not without the
    /// wheels' angle from the module: the plan starts from where they stand (a module without a sensor says 0 for ever, and the
    /// wheels were turned on past the arc, to the stop and back: a whole loop beside the fence).
    /// </summary>
    internal bool TurnsByModel => (_simulator || _moduleHere && _guard.HasSensor) && (ModelSteers || _store.Guidance.UTurnCompensation == 1);

    // The path from where the tractor is on. A turn crosses itself or runs back beside its own beginning, so the place is
    // looked for only a little way on from the last one, and never where the path runs the other way.
    // (planned: the turn as it was planned, which tells whether it is still the same one; turn: the same, or eased for the wheels)
    private bool FillTurnPath(IReadOnlyList<Vec3> planned, IReadOnlyList<Vec3> turn, Vec3 pivot, bool fromStart)
    {
        bool same = planned.Count == _turnCount && turn.Count == _turnPoints && planned[0].Easting == _turnFirst.Easting && planned[0].Northing == _turnFirst.Northing;
        double from = FindOnTurn(turn, pivot, fromStart, same, out int found, out Vec2 at);
        // The same turn driven a second time (the operator went back to the pass, and the same one was planned again): the last
        // place is still at its end, 28 m from here, and the wheels were turned to the stop for it. Looked for afresh.
        if (same && from > LostOnTurnM && FindOnTurn(turn, pivot, fromStart, false, out int anew, out Vec2 there) < from / 2) (found, at) = (anew, there);
        _path.Clear();
        if (found < 0) return false;
        _turnFirst = planned[0];
        _turnCount = planned.Count;
        _turnPoints = turn.Count;
        _turnAt = found;
        _path.Add(at);
        for (int i = found + 1; i < turn.Count; i++)
        {
            double de = turn[i].Easting - _path[^1].Easting, dn = turn[i].Northing - _path[^1].Northing;
            if (de * de + dn * dn > 0.05 * 0.05) _path.Add(new Vec2(turn[i].Easting, turn[i].Northing));
        }
        if (fromStart) OnAlongThePass(turn);
        PathAhead.DropPointAtStart(_path);
        return _path.Count > 1;
    }

    // The plan looks further ahead than the turn goes: on along the pass it comes onto, which may be a curve.
    private void OnAlongThePass(IReadOnlyList<Vec3> turn)
    {
        double gone = ReferenceEquals(turn, _easedTurn) ? _easing.BeyondEndM : 0;
        for (int i = (int)(gone / YouTurn.TurnEnds.ApartM) + 1; i < (TurnEnds.After?.Count ?? 0); i++)
            _path.Add(new Vec2(TurnEnds.After![i].Easting, TurnEnds.After[i].Northing));
    }

    private const double LostOnTurnM = 2.5;

    // Where on the turn the tractor is, and how far from it (m, and a metre for each radian askew); same: only a little way on
    // from the last place.
    private double FindOnTurn(IReadOnlyList<Vec3> turn, Vec3 pivot, bool fromStart, bool same, out int found, out Vec2 at)
    {
        int from = same ? Math.Max(0, _turnAt - 2) : 0;
        double window = same ? 6 : double.MaxValue, gone = 0, bestGone = 0, best = double.MaxValue;
        at = default;
        found = -1;
        for (int i = from; i + 1 < turn.Count && gone < window; i++)
        {
            double de = turn[i + 1].Easting - turn[i].Easting, dn = turn[i + 1].Northing - turn[i].Northing;
            double len = Math.Sqrt(de * de + dn * dn);
            if (len < 0.01) continue;
            if (i >= _turnAt || !same) gone += len;
            double f = Math.Clamp(((pivot.Easting - turn[i].Easting) * de + (pivot.Northing - turn[i].Northing) * dn) / (len * len), 0, 1);
            double e = turn[i].Easting + f * de, n = turn[i].Northing + f * dn;
            double askew = PathAhead.Wrap(Math.Atan2(de, dn) - pivot.Heading);
            if (Math.Abs(askew) > Math.PI / 2) continue;
            double d = Math.Sqrt((pivot.Easting - e) * (pivot.Easting - e) + (pivot.Northing - n) * (pivot.Northing - n)) + Math.Abs(askew);
            if (d < best) { best = d; bestGone = gone; found = i; at = new Vec2(e, n); }
            // a turn just begun: on its first part, not where it comes by here again (a route may be taken up anywhere)
            else if (!same && fromStart && best < 2.5 && gone - bestGone > 6) break;
        }
        return best;
    }

    private void NotNow()
    {
        _blend.Suspend();
        _turnGate.Reset();
        _lastSolveT = -1e9;
    }

    private bool Articulated => _store.Vehicle.Type == VehicleType.FourWD && _moduleHere && !_simulator;
    // an articulated tractor's front half (the IMU on it) turns half as far as the tractor bends, without it going round a curve
    private double HalfBentDeg => Articulated ? (_hidden.Wheels(_wheels) + _offsetDeg) / 2 : 0;

    /// <summary>
    /// An articulated tractor turns its front half the moment it bends, half as far as it bends, and its joint swings out: steered
    /// as if it had front wheels it was seen turning before it went anywhere, and swung about the line. The middle between its two
    /// axles goes the way halfway between its two halves, and turns by the bend alone, as a tractor does by its wheels. So that is
    /// what is steered; its place is taken so that the joint, which is guided, comes onto the line (in a bend too).
    /// </summary>
    private Vec3 MiddleOf(Vec3 joint, double v, double wheelbase, double bentDeg)
    {
        double bent = (WheelsToModel(bentDeg, v) + _offsetDeg) * Math.PI / 180, along = Math.Atan(wheelbase * PathAhead.MeanCurvature(_path, 0, 3));
        double aside = wheelbase / 2 * (Math.Sin(bent / 2) - Math.Sin(along / 2)), heading = joint.Heading - bent / 2;
        return new Vec3(joint.Easting + Math.Cos(joint.Heading) * aside, joint.Northing - Math.Sin(joint.Heading) * aside, heading);
    }

    // the model's angle without the side-hill part; NaN: Pure Pursuit's stays
    private double ModelDeg(Vec3 pivot, double v, double sideHill, double roll, double maxDeg)
    {
        double wheelbase = WheelbaseM;
        if (_path.Count < 2 || wheelbase < 0.5)
        {
            NotNow();
            return double.NaN;
        }
        try
        {
            double wheels = (_moduleHere ? _hidden.Wheels(_wheels) : _wheels) - sideHill;
            _gpsCalm = double.IsNaN(_imuHeadingDeg) && !_store.Connections.IsDualGps && !_simulator && (!_inTurn || _calmed)
                ? Math.Round(Math.Clamp(1.5 - 150 * Math.Abs(AdaptiveLookAhead.TightestCurvature(_path, v * 3 + 5)), 0, 1) * 4) / 4 : 0;
            if (Articulated) pivot = MiddleOf(pivot, v, wheelbase, wheels);
            Learn(pivot.Heading, v, wheelbase, wheels, roll);
            StepBend(v, wheelbase, wheels);

            double pe = _path[1].Easting - _path[0].Easting, pn = _path[1].Northing - _path[0].Northing;
            double len = Math.Sqrt(pe * pe + pn * pn);
            pe /= len;
            pn /= len;
            double seen = (pivot.Easting - _path[0].Easting) * pn - (pivot.Northing - _path[0].Northing) * pe;
            double way = PathAhead.StartHeading(_path), heading = PathAhead.Wrap(pivot.Heading - way);
            // Where the tractor really goes against the line: the rocking on rough ground out, the slide in. What the
            // guidance moved aside on purpose is no movement of the tractor and goes on top of it.
            double aside = AsideM * Math.Cos(heading);
            bool learnSlide = _goodData && Math.Abs(AdaptiveLookAhead.TightestCurvature(_path, v + 3)) < SlideLearnCurvature;
            double off = _sway.Apply(_t, seen - aside, heading, v, learnSlide, way) + aside, headingOff = _sway.Course(heading, v);
            pivot = new Vec3(pivot.Easting + (off - seen) * pn, pivot.Northing - (off - seen) * pe, pivot.Heading + headingOff - heading);
            if (_age.LateS > 0.02)
            {
                // the receiver is late: from where the tractor was then to where it is now, by the wheels
                double late = _age.LateS, turned = v * Math.Tan((WheelsToModel(wheels, v) + _offsetDeg) * Math.PI / 180) / wheelbase * late;
                double course = headingOff + turned / 2, side = v * Math.Sin(course) * late, along = v * Math.Cos(course) * late;
                off += side;
                headingOff = PathAhead.Wrap(headingOff + turned - v * late * _curve.At(_path, v * late / 2));
                pivot = new Vec3(pivot.Easting + side * pn + along * pe, pivot.Northing - side * pe + along * pn, pivot.Heading + turned);
            }

            bool fresh = _t - _lastSolveT > 1;
            bool onLine = !fresh && !_inTurn && Math.Abs(off) < OntoLineM;
            if (onLine && !_onLine) _offsetPace.Begin();   // a pass begins where the line is reached
            _onLine = onLine;
            if (_t - _lastSolveT is > 0.02 and < 0.5) _fixS += (_t - _lastSolveT - _fixS) * 0.1;
            double deg;
            switch (_inTurn ? SteerMethod.Mpc : Config.Method)
            {
                case SteerMethod.Mpc:
                    deg = MpcDeg(pivot, v, wheelbase, wheels, sideHill, maxDeg, off, headingOff, fresh);
                    break;
                case SteerMethod.Ilqr:
                case SteerMethod.Auto:
                    // (Not an articulated tractor: it turns with half its bend at once, which the plan's tractor does not; it swung on the
                    // line on 13 of 28 machines, MPC on few. Once it steers it keeps the line from farther off: no going to and fro.)
                    // (And where the line kinks sharper than any steering follows, the inner passes of a wave: it cut from stop to
                    // stop and swung out by 1 to 2 m, MPC cut the corner. Not round the corners of a route or along a contour, which were
                    // driven once: there it ran wide 13 times on 28 machines, MPC 20 times.)
                    double wide = _ilqrSteers ? 1.5 * IlqrNearM : IlqrNearM;
                    BendAhead = Math.Abs(AdaptiveLookAhead.TightestCurvature(_path, v * 3 + 5));
                    bool kinks = !_onWay && BendAhead > (_ilqrSteers ? KinkCurvature : 0.7 * KinkCurvature);
                    // (until the kink is behind: handed back in the middle of it, the other plan took the wheels out of it again)
                    if (kinks) _kinkT = _t;
                    kinks = _t - _kinkT < KinkBehindM / Math.Max(0.5, v);
                    _ilqrSteers = !Articulated && !(Config.Method == SteerMethod.Auto && (_fixS > SlowFixS || kinks)) && Math.Abs(off) < wide && Math.Abs(headingOff) < 0.35 * wide;
                    deg = _ilqrSteers ? IlqrDeg(v, wheelbase, wheels, sideHill, maxDeg, off, headingOff, fresh)
                        : MpcDeg(pivot, v, wheelbase, wheels, sideHill, maxDeg, off, headingOff, fresh);
                    break;
                case SteerMethod.Lqr:
                    deg = LqrDeg(v, wheelbase, wheels, sideHill, maxDeg, off, headingOff);
                    break;
                default:
                    _blend.MotorKnown = _motorKnown;
                    double share = _blend.Update(_t, AdaptiveLookAhead.TightestCurvature(_path, v * 3 + 5), off, headingOff * 180 / Math.PI);
                    double lqr = LqrDeg(v, wheelbase, wheels, sideHill, maxDeg, off, headingOff);
                    double mpc = share > 0.001 ? MpcDeg(pivot, v, wheelbase, wheels, sideHill, maxDeg, off, headingOff, fresh) : double.NaN;
                    deg = HybridBlend.Blend(lqr, mpc, share);
                    break;
            }
            if (!double.IsFinite(deg)) return double.NaN;
            _weave.Step(_t, deg, !_simulator && !_inTurn && Math.Abs(off) < NearLineM && Math.Abs(headingOff) < NearLineRad);
            _lastSolveT = _t;
            return deg;
        }
        catch (Exception ex)
        {
            // never leave the tractor without an angle: Pure Pursuit's stays
            if (_t - _errorLoggedT > 10)
            {
                _errorLoggedT = _t;
                _logger.LogError(ex, "[SmartSteering] {Method} failed, Pure Pursuit steers", Config.Method);
            }
            return double.NaN;
        }
    }

    private const double TightBend = 1 / 20.0;   // 1/m

    private double[] _follow = Array.Empty<double>();

    private double MpcDeg(Vec3 pivot, double v, double wheelbase, double wheels, double sideHill, double maxDeg, double off, double headingOff, bool fresh)
    {
        // the angles sent in the last dead time reach the wheels before anything asked now
        // Once the motor is known: its own dead time and how it eases onto the angle, as LQR has them. With the one longer dead
        // time and full speed after it, MPC swung a softly answering motor 14 to 26 cm to either side at 15 km/h.
        // From farther off the plan looks ahead by the longer dead time: shorter, a slow steering turned in too steeply and ran metres over.
        bool motor = _motorKnown && _motorAnswerPerS < SoftMotorPerS && !_simulator && _moduleHere && !_inTurn
            && Math.Abs(off) < NearLineM && Math.Abs(headingOff) < NearLineRad;
        double dead = motor ? _motorDelayS + _mpc.StepS : DeadTimeS;
        int steps = (int)Math.Round(dead / _mpc.StepS);
        if (_pending.Length != steps) _pending = new double[steps];
        for (int k = 0; k < steps; k++) _pending[k] = WheelsToModel(AskedAt(_t - dead + k * _mpc.StepS, (fresh ? wheels : _lastDeg) + sideHill) - sideHill, v);

        _mpc.WeightMove = 3e-5 * Math.Pow(2, (Config.Calm - 5) * 0.6) * (1 + (GpsOnlyCalmMpc - 1) * _gpsCalm) * WeaveCalm;
        _mpc.HorizonS = MpcSteering.EntryHorizonS(Config.HorizonS, dead, PlanRateDegS(double.NaN), off, headingOff);
        _mpc.WeightHeading = MpcSteering.EntryWeightHeading(off, headingOff);
        if (_inTurn)
        {
            _mpc.HorizonS = dead + (_calmed ? TurnHorizonS : Math.Max(TurnHorizonS, LockToLockDeg / PlanRateDegS(double.NaN)));   // (a route is no turn)
            _mpc.WeightHeading = TurnWeightHeading;
        }
        _mpc.KeepWayBack = _inTurn ? 0 : MpcSteering.EntryShare(off, headingOff);
        // In a tight bend being off the path is no coming onto a line: weighted as that, the wheels were to be brought back and the
        // heading kept to the path's, and a tractor on the outside of an 8 m corner ran 1.3 m wide with half its steering unused.
        // (Along a contour or a route only: the U-turn has its own weights, and the pass goes over into it.)
        if (_onWay && Math.Abs(AdaptiveLookAhead.TightestCurvature(_path, v * 3 + 5)) > TightBend)
        {
            _mpc.WeightHeading = Math.Min(_mpc.WeightHeading, MpcSteering.PlainWeightHeading);
            _mpc.KeepWayBack = 0;
        }
        if (fresh || _t - _lastMpcT > 1) _mpc.ForgetWarmStart();
        _mpc.Follow = null;
        if (_inTurn && _easedPath)
        {
            int n = (int)Math.Round(_mpc.HorizonS / _mpc.StepS);
            if (_follow.Length != n) _follow = new double[n];
            TurnEasing.WheelsAlong(_path, v * WheelLagS, v * _mpc.StepS, wheelbase, -_offsetDeg, _follow);
            _mpc.Follow = _follow;
        }
        long began = Stopwatch.GetTimestamp();
        double deg = _mpc.Solve(new MpcSteering.State
        {
            East = pivot.Easting,
            North = pivot.Northing,
            HeadingRad = pivot.Heading,
            SpeedMs = v,
            WheelbaseM = wheelbase,
            WheelDeg = WheelsToModel(wheels, v),   // (what they are worth in turning)
            MaxDeg = maxDeg,
            // (what the steering's limit is worth in turning: planned with more, a tight bend is begun too late)
            MaxRightDeg = WheelsToModel(maxDeg, v),
            MaxLeftDeg = -WheelsToModel(-maxDeg, v),
            SureRight = ShareUsed ? _turnShare.Sure(maxDeg, v * 3.6) : 1,
            SureLeft = ShareUsed ? _turnShare.Sure(-maxDeg, v * 3.6) : 1,
            RateDegS = RateToModel(PlanRateDegS(double.NaN), v),
            // (only onto a straight: in a bend, and where the pass goes over into the U-turn, it would be held back from turning)
            MeanRateShare = 1 - (1 - MeanRateShare) * Math.Max(0, 1 - StraightM * Math.Abs(AdaptiveLookAhead.TightestCurvature(_path, v * 3 + 5))),
            RateRightDegS = RateToModel(PlanRateDegS(_gearKept.RightDegS), v),
            RateLeftDegS = RateToModel(PlanRateDegS(_gearKept.LeftDegS), v),
            AnswerPerS = motor ? _motorAnswerPerS : _simulator ? 0 : MpcSteering.EntryAnswer(_gearKept.AnswerPerS, off, headingOff),
            BiasDeg = _offsetDeg,
            LastDeg = WheelsToModel(fresh ? wheels : _lastDeg, v),
            Pending = _pending,
        }, _path);
        // a slow tablet: the coarser search above 20 ms, back to the fine one below 6 ms
        _solveMs += (Stopwatch.GetElapsedTime(began).TotalMilliseconds - _solveMs) * 0.1;
        if (CoarseSearch is { } coarse) _mpc.Quick = coarse;
        else if (!_mpc.Quick && _solveMs > 20) _mpc.Quick = true;
        else if (_mpc.Quick && _solveMs < 6) _mpc.Quick = false;
        _lastMpcT = _t;
        return ModelToWheels(deg, v, maxDeg);
    }

    private const double SlowFixS = 0.15;       // a receiver slower than this: MPC holds bends better, and straights as well (28 machines at 5 Hz)
    private const double KinkCurvature = 1 / 20.0;
    private const double KinkBehindM = 6;
    private double _kinkT = -1e9;
    private const double IlqrNearM = 0.5;        // from farther off MPC comes onto the line
    private const double IlqrGpsCalm = 5;       // times firmer on the angle with the receiver alone
    private const double TyreRollM = 0.3, HeavyTyreRollM = 0.5;   // rolled until a new angle turns the machine; a combine's
    private readonly IlqrSteering _ilqr = new();
    private bool _ilqrSteers;
    private double _ilqrT = -1e9, _fixS = 0.1, _turnsRad;

    private double IlqrDeg(double v, double wheelbase, double wheels, double sideHill, double maxDeg, double off, double headingOff, bool fresh)
    {
        const double R = Math.PI / 180;
        fresh |= _t - _ilqrT > 0.5;
        _ilqrT = _t;
        bool eases = !_simulator && _moduleHere;
        double motor = eases ? _motorAnswerPerS : 20, dead = (eases ? _motorDelayS + IlqrSteering.LaterS : DeadTimeS) + _fixS;
        double tyre = _simulator ? 0 : (_store.Vehicle.Type == VehicleType.Harvester ? HeavyTyreRollM : TyreRollM) / Math.Max(0.5, v);
        double lag = (eases ? 1 / motor : WheelLagS) + tyre;
        _ilqr.WheelbaseM = wheelbase;
        _ilqr.SpeedMs = Math.Max(0.5, v);
        _ilqr.MotorPerS = motor;
        _ilqr.AnswerPerS = 1 / (1 / motor + tyre);
        _ilqr.RateRadS = RateToModel(PlanRateDegS(double.NaN), v) * R * IlqrSteering.RateShare;
        _ilqr.WeightAngle = 0.15 * LqrSteering.SlowerFirmer(v) * LqrSteering.StyleWeight(Config.Calm, true, Math.Round(DeadTimeS, 1)) * Math.Max(1, Math.Pow(v / 4, 4))
            * (1 + (IlqrGpsCalm - 1) * _gpsCalm) * WeaveCalm;
        // (a receiver of 5 Hz that is late as well: 30 times it weaved on 28 machines, planned as firmly as at 10 Hz)
        if (_fixS > 0.1) _ilqr.WeightAngle *= _fixS * _fixS / 0.01;
        _ilqr.WeightMove = 2 * _ilqr.WeightAngle;

        // to where it will be when the angle asked now begins to act: the wheels themselves, and what they turn the machine by
        double e = off, h = headingOff, stand = (WheelsToModel(wheels, v) + _offsetDeg) * R;
        _turnsRad = fresh || tyre <= 0 ? stand : _turnsRad + (stand - _turnsRad) * (1 - Math.Exp(-_fixS / tyre));
        double turns = _turnsRad;
        for (double gone = 0; gone < dead - 1e-9;)
        {
            double dt = Math.Min(0.05, dead - gone);
            double asked = (WheelsToModel(AskedAt(_t - dead + gone + 1e-6, wheels + sideHill) - sideHill, v) + _offsetDeg) * R;
            _ilqr.Move(ref e, ref h, ref turns, asked, _curve.At(_path, v * (gone + dt / 2)), dt);
            double most = _ilqr.RateRadS * dt;
            stand += Math.Clamp((1 - Math.Exp(-motor * dt)) * (asked - stand), -most, most);
            gone += dt;
        }
        _ilqr.WheelsRad = stand;
        double bend = 0;
        for (int i = 0; i <= _ilqr.Steps; i++)
        {
            double t = dead + i * IlqrSteering.StepS;
            _ilqr.Curvature[i] = _curve.At(_path, v * (t + IlqrSteering.StepS / 2));
            _ilqr.Wanted[i] = Math.Atan(wheelbase * _curve.At(_path, v * (t + lag)));
            if (i < 20) bend = Math.Max(bend, Math.Abs(_ilqr.Wanted[i]));
        }
        _ilqr.LimitRad = Math.Min(Math.Min(WheelsToModel(maxDeg, v) + _offsetDeg, -(WheelsToModel(-maxDeg, v) + _offsetDeg)) * R,
            MpcSteering.LateralLimitDeg(v, wheelbase) * R + bend);
        if (fresh) _ilqr.Forget();
        double last = (WheelsToModel(fresh ? wheels : _lastDeg, v) + _offsetDeg) * R;
        return ModelToWheels(_ilqr.Solve(e, h, turns, last, _fixS) / R - _offsetDeg, v, maxDeg);
    }

    private double LqrDeg(double v, double wheelbase, double wheels, double sideHill, double maxDeg, double off, double headingOff)
    {
        // the angles sent in the dead time, as the wheels will take them (the offset in, the side-hill part out)
        // (once the motor is known: its own dead time, and how it eases onto the angle, in place of one longer dead time)
        bool eases = !_simulator && _moduleHere;
        int n = eases ? (int)Math.Round(_motorDelayS / LqrStepS) + 1 : _lqr.DelaySteps(DeadTimeS);
        _lqr.AnswerPerS = eases ? Math.Round(_motorAnswerPerS * 2) / 2 : 0;
        if (_chain.Length != n)
        {
            _chain = new double[n];
            _feedForward = new double[n + 1];
        }
        for (int i = 0; i < n; i++)
            _chain[i] = (WheelsToModel(AskedAt(_t - (i + 1) * LqrStepS + 1e-6, wheels + sideHill) - sideHill, v) + _offsetDeg) * Math.PI / 180;
        // the path's angle where each of them acts, and where the one asked now will
        double lag = eases ? 1 / _lqr.AnswerPerS : WheelLagS;
        for (int i = 0; i <= n; i++) _feedForward[i] = Math.Atan(wheelbase * _curve.At(_path, v * ((n - i) * LqrStepS + lag)));
        _lqr.WeightSteer = LqrSteering.SlowerFirmer(v) * LqrSteering.StyleWeight(Config.Calm, Config.Method == SteerMethod.Hybrid, Math.Round(DeadTimeS, 1)) * (1 + (GpsOnlyCalmLqr - 1) * _gpsCalm) * WeaveCalm;
        // (alone it comes onto the line too; in the hybrid MPC does that)
        _lqr.EntryRateRadS = Config.Method == SteerMethod.Lqr ? RateToModel(PlanRateDegS(double.NaN), v) * Math.PI / 180 : 0;
        double deg = _lqr.Steer(off, headingOff, _chain, v, wheelbase, _feedForward, maxDeg * Math.PI / 180,
            (WheelsToModel(wheels, v) + _offsetDeg) * Math.PI / 180, eases ? Math.Atan(wheelbase * _curve.At(_path, 0)) : 0) * 180 / Math.PI - _offsetDeg;
        return ModelToWheels(deg, v, maxDeg);
    }

    // the angle asked for at a time before (the fallback when nothing is kept)
    internal double AskedAt(double t, double fallback)
    {
        for (int i = _asked.Count - 1; i >= 0; i--)
            if (_asked[i].T <= t) return _asked[i].Deg;
        return _asked.Count > 0 ? _asked[0].Deg : fallback;
    }

    // driving straight on, the angle the wheels needed for the heading change that really came is the offset (a slope,
    // a sensor zero a little off); learnt slowly, only from good data with the steering quiet, and never in the simulator
    private void Learn(double heading, double v, double wheelbase, double wheels, double roll)
    {
        double dt = Math.Clamp(_t - _learnT, 0, 0.5);
        _learnT = _t;
        bool straight = _turnGate.Straight(_t, heading, out double turn);
        bool steady = _wheelSteady.IsSteady(_t, wheels);
        _wheelSteady.Add(_t, wheels);
        // (the heading's step since the last fix was made by the wheels in between)
        double between = dt is > 0 and < 0.5 ? (wheels + _learnWheels) / 2 : wheels;
        _learnWheels = wheels;
        if (!straight || !(v > 1) || !_moduleHere || !_goodData || !SteerOffset.CanLearn(wheels, _offsetDeg, roll, steady, out bool wide)) return;
        // what the wheels are worth in turning, as the model reckons with it: with their whole angle, every correction on ground
        // where the tyres slip passed for offset (half of it, on the field recordings of Dec 2026)
        double offset = Math.Atan(turn * wheelbase / v) * 180 / Math.PI - WheelsToModel(between, v);
        _offsetPace.Noisy = double.IsNaN(_imuHeadingDeg) && !_store.Connections.IsDualGps;
        _offsetDeg = SteerOffset.Clamp(SteerOffset.Learn(_offsetDeg, offset, dt, _offsetPace.Tau(offset - _offsetDeg, dt, _t < _fastLearnUntil, wide)));
        Publish(false);
    }

    // ---- on the angle sent ----

    /// <summary>
    /// The angle to send from the one asked, whatever steered: another steering taking over goes on from the last angle, the
    /// play made up for, never past the limit. Kept for the dead time and for measuring the gear.
    /// </summary>
    public double Finish(double deg, double speedKmh, bool isReverse, double roll, PursuitOf along = PursuitOf.Line)
    {
        _finished = true;
        LastByModel = _byModel;
        double max = Math.Abs(_store.Vehicle.MaxSteerAngle);
        if (!_byModel && ModelSteers && ShareUsed && !isReverse && double.IsFinite(deg))
        {
            // what the tyres lose, as the models make up for it (learnt forwards only): without it a turn to the side that
            // loses more ran beside its path
            deg = _turnShare.ForPurePursuit(deg, along == PursuitOf.Line ? roll * -_store.AutoSteer.SideHillCompensation : 0,
                along == PursuitOf.UTurn ? _store.Guidance.UTurnCompensation : 1, Math.Abs(speedKmh));
        }
        // whoever steers: a sensor zero 2.5 degrees out ran Pure Pursuit and Stanley 20 to 40 cm beside the line
        if (!_byModel) deg = Math.Clamp(SteerOffset.OnAngle(deg, _byModel, !_simulator, _offsetDeg), -max, max);   // (NaN stays NaN)
        double asked = deg, sent = deg;
        if (isReverse || !double.IsFinite(deg))
        {
            Reset();
        }
        else
        {
            double own = asked;
            asked = _handover.Apply(_t, asked, _byModel ? SteerSource.Model : SteerSource.PurePursuit);
            if (asked != own) asked = Math.Clamp(asked, -max, max);
            sent = asked;
            if (!_simulator) sent = Math.Clamp(_play.Apply(_moduleHere ? _hidden.ToSend(asked, _wheels) : asked, _gear.BacklashDeg), -max, max);
            else _play.Reset();
        }
        // from here on as the sensor reads it: the module steers to its own reading
        if (!_simulator && double.IsFinite(sent)) sent = WasLinearity.Apply(sent, Config.WasLinMiddle, Config.WasLinBig);
        _lastDeg = asked - roll * -_store.AutoSteer.SideHillCompensation;
        while (_asked.Count > 0 && _asked[^1].T > _t) _asked.RemoveAt(_asked.Count - 1);
        while (_asked.Count > 1 && _t - _asked[1].T > HistoryS) _asked.RemoveAt(0);   // (the last one before stays: a long dead zone)
        _asked.Add((_t, asked));

        Measure(!isReverse && Math.Abs(speedKmh) > MinSpeedKmh);
        _sentDeg = sent;
        return sent;
    }

    /// <summary>The end of the fix's guidance: nothing was steered, so the next angle starts afresh.</summary>
    public void End()
    {
        if (!_centreAsked) _centre.Apply(_t, false);   // off the line: it eases out
        if (_finished) return;
        LastByModel = false;
        Reset();
        // Nothing is on its way to the wheels: they stand where the driver holds them. Without this the first moments after
        // switching on were planned as if the first angle had been sent all along the dead time.
        _asked.Clear();
        if (_moduleHere) _asked.Add((_t, _wheels));
        _sentDeg = double.NaN;
        _turnT = -1e9;   // (a turn it was switched off in is over: switched on again elsewhere, it does not go on)
        _path.Clear();
        NotNow();
    }

    private void Reset()
    {
        _handover.Reset();
        _play.Reset();
    }

    // the wheels against the angle sent a fix ago: the dead time, the turning speeds and the play
    private void Measure(bool driving)
    {
        if (!_moduleHere || _wheelsFree || double.IsNaN(_sentDeg)) return;
        _gear.AddSample(_t, _sentDeg, _wheelsReading, driving);
        if (_t - _analyzedT < 10)
        {
            // its speed and its motor's answer are wanted at once; the other figures not: a dead time from too few movements, taken in
            // again and again, stayed wrong.
            if (_gear.Ready || (_motorKnown && !double.IsNaN(_gearKept.SlowerDegS)) || _t - _earlyT < 2) return;
            _earlyT = _t;
            _gear.AnalyzeEarly();
            if (double.IsNaN(_gearKept.SlowerDegS)) _gearKept.TakeEarly(_gear);
            if (!_motorKnown) TakeMotor();
            return;
        }
        _analyzedT = _t;
        if (!_gear.TakeNew()) return;
        _gear.Analyze();
        _gearKept.Take(_gear);
        TakeMotor();
        Publish(false);
    }

    private void TakeMotor()
    {
        if (!(_gear.MotorAnswerPerS > 0)) return;
        double part = _motorKnown ? 0.2 : 1, answer = Math.Clamp(_gear.MotorAnswerPerS, 0.8, 15);
        // (less the one step every plan adds: the angle worked out now acts until the next fix)
        _motorDelayS += (Math.Max(0, _gear.MotorDeadS - SteerDynamics.StepS) - _motorDelayS) * part;
        _motorAnswerPerS += (answer - _motorAnswerPerS) * part;
        _motorKnown = true;
    }

    // what was learnt, for the profile, once it moved enough to matter
    private void Publish(bool now)
    {
        if (_simulator) return;
        double Kept(double v) => double.IsNaN(v) ? 0 : Math.Round(v, 2);
        if (!now && Math.Abs(_offsetDeg - _learnt.OffsetDeg) < 0.05 && !GearMemory.Moved(_learnt.GearDelayS, _gearKept.DelayS)
            && !GearMemory.Moved(_learnt.GearRightDegS, _gearKept.RightDegS) && !GearMemory.Moved(_learnt.GearLeftDegS, _gearKept.LeftDegS)
            && !GearMemory.Moved(_learnt.GearAnswerPerS, _gearKept.AnswerPerS)
            && !(_motorKnown && (Math.Abs(_motorDelayS - _learnt.MotorDelayS) > 0.05 || Math.Abs(_motorAnswerPerS - _learnt.MotorAnswerPerS) > 0.1 * _motorAnswerPerS))
            && Math.Abs(_hidden.PlayDeg - _learnt.HiddenPlayDeg) < 0.15
            && Math.Abs(_centre.LearntM - _learnt.CentreM) < 0.005) return;
        var next = new SteerLearnt(Math.Round(_offsetDeg, 3), Kept(_gearKept.DelayS), Kept(_gearKept.RightDegS), Kept(_gearKept.LeftDegS),
            Math.Round(_centre.LearntM, 3), _turnShare.Save(),
            Kept(Math.Max(0, _gearKept.AnswerPerS)),
            _motorKnown ? Math.Round(_motorDelayS, 2) : 0, _motorKnown ? Math.Round(_motorAnswerPerS, 2) : 0, Math.Round(_hidden.PlayDeg, 2));
        if (Config.TryLearn(_learnt, next)) _learnt = next;   // else another profile was loaded: its figures, on the next fix
    }
}
