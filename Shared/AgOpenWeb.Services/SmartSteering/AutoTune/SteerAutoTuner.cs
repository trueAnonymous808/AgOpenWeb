// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Gps;
using static AgOpenWeb.Models.OperatorText;

namespace AgOpenWeb.Services.SmartSteering.AutoTune;

/// <summary>
/// Tunes the steering by itself while the tractor works (carried over from the AgOpenGPS fork). The tuners learn from every
/// fix; what one of them suggests is applied, one small change a minute at most, only at a pass change (just after a U-turn) or
/// with AutoSteer off, and never further than <see cref="SteerAutoGuard"/> allows from the values at switch-on. Every change is
/// then on trial: the distance off the line before and after decides whether it stays.
/// <para>No timer and no lock of its own: <see cref="SteerAutoTuneService"/> feeds it on the host loop, where the settings are
/// written and the profiles loaded too.</para>
/// </summary>
public sealed class SteerAutoTuner
{
    public const double CheckEveryS = 5, RetryUndoneS = 1800;
    /// <summary>A method setting that was no better rests three hours.</summary>
    public const double TurnsRestS = 10800;
    private const int LogLines = 30;

    private readonly ConfigurationStore _store;
    private readonly Action _save;

    public SteerAutoTuner(ConfigurationStore store, Action save)
    {
        _motorFast = new MotorTune(_motor);
        _store = store;
        _save = save;
    }

    /// <summary>A change was made or undone: told to the operator.</summary>
    public event Action<OperatorText>? Changed;

    /// <summary>The Steer Wizard calibrates step by step: nothing changes beside it.</summary>
    public bool WizardOpen { get; set; }

    private SmartSteeringConfig Smart => _store.SmartSteering;
    // Every method but Pure Pursuit makes up for what the tyres lose, side by side, angle by angle: the sensor's scale must not be
    // moved for it as well. (The straight ahead is learnt whoever steers.)
    private bool LostTurningMadeUpFor => !_store.Guidance.IsStanley && Smart.Method != SteerMethod.PurePursuit;
    private bool PurePursuitSteers => !_store.Guidance.IsStanley && Smart.Method == SteerMethod.PurePursuit;
    private string Profile => _store.ActiveVehicleProfileName ?? "";

    // ---- the tuners ----
    private readonly WasZeroTune _was = new();
    private readonly StraightPath _wasPath = new();
    private readonly RollZeroTune _roll = new();
    private readonly SteerGeometryCal _geometry = new();
    private readonly MotorTune _motor = new();
    /// <summary>From here on (km/h) the fast gain is most of what the module is sent.</summary>
    private const double FastGainFromKmh = 11;
    private readonly MotorTune _motorFast;   // the gain above 12 km/h
    private readonly MotorLearnGate _motorGate = new();
    private readonly FusionTune _fusion = new();
    private readonly DeadZoneTune _deadZone = new();
    private readonly LineSettle _settle = new();
    private int _lineMoves, _wasScale = 1;
    private readonly LookAheadTune _lookAhead = new();
    private readonly LookAheadSpeedTune _lookAheadSpeed = new();
    private readonly LostLineRaises _lostLineRaises = new();
    private readonly AcquireTune _acquire = new();
    private readonly IntegralTune _integral = new();
    private readonly UTurnTune _uTurn = new();
    private readonly SideHillTune _sideHill = new();
    private readonly SteerDynamics _gear = new();
    private readonly PassTracker _passes = new();

    // ---- this fix, and when things happened (s) ----
    private double _t, _lastApplyT = double.NaN, _lastCheckT = -1e9, _analyzedT = -1e9, _turnEndedT = double.NaN;
    private bool _wasInTurn, _wasEngaged, _engaged, _inTurn;
    private double _letGoHeading = double.NaN, _speedKmh;

    // ---- a change on trial ----
    private readonly ChangeVerifier _trial = new();
    private readonly HeldZeroUndo _heldUndo = new();
    private SteerBaseline? _trialBefore;
    private Tuned _trialOf, _heldOf;
    private bool _judgedByItsTuner, _trialSteadies, _trialLosingLine;
    private readonly Dictionary<string, double> _undoneUntil = new();

    // ---- what the operator sees ----
    private readonly List<string> _log = new();
    private readonly Dictionary<Tuned, string> _held = new();
    private OperatorText? _status;
    private string? _profile, _seen;
    private int? _wasWarned, _lastZero;

    public SteerBaseline? Baseline => SteerBaseline.Load(Smart.TuneBaseline);
    /// <summary>Something still has to be put back although the tuner is off: go on feeding.</summary>
    public bool Busy => _heldUndo.Held;
    public ChangeVerifier Trial => _trial;

    // ---- the operator's buttons ----

    public void SetOn(bool on)
    {
        if (on == Smart.AutoTune) return;
        SettleHeldUndo(false);
        EndTurns(true);
        ForgetTrial();
        _seen = null;   // today's values are the start: nothing changed by hand yet
        Smart.AutoTune = on;
        if (on)
        {
            ResetAll();
            TakeBaseline();
        }
        _held.Clear();
        _status = on ? OperatorText.Say("Learning...") : null;
        _save();
        Report();
    }

    /// <summary>The values from when it was switched on, put back.</summary>
    public bool Restore()
    {
        if (Baseline is not { } b) return false;
        EndTurns(true);
        _heldUndo.Drop();
        _rollZeroGoal = double.NaN;
        Write(b);
        ResetAll();
        ForgetMotorLimits();
        _held.Clear();
        Note(OperatorText.Say("Starting values restored"));
        _lastApplyT = _t;
        Report();
        return true;
    }

    /// <summary>Today's values become the starting ones and the limits move with them: for a tractor that was set far off.</summary>
    public void TakeBaselineNow()
    {
        SettleHeldUndo(false);
        TakeBaseline();
        _held.Clear();
        ForgetMotorLimits();
        ForgetTrial();
        _save();
        Note(OperatorText.Say("New starting values"));
        Report();
    }

    /// <summary>The program stops: an undo still waiting is made now, and a value being tried in turns goes back.</summary>
    public void Close()
    {
        bool open = _heldUndo.Held || _turns != null;
        EndTurns(true);
        SettleHeldUndo(true);
        if (open) _save();
    }

    // (an undo still held: the baseline keeps the zero it puts back, not the one judged worse)
    private void TakeBaseline() => Smart.TuneBaseline = _heldUndo.WithOldZero(Profile, SteerBaseline.From(_store)).Save();

    // ---- a fix ----

    public void Feed(SteerSample s)
    {
        // the clock starts again (another run of a test, a replay): nothing older counts
        if (s.T < _t) { ResetAll(); _lastCheckT = _analyzedT = -1e9; _turnEndedT = double.NaN; _lastApplyT = double.NaN; }
        _t = s.T;
        _engaged = s.Engaged;
        _inTurn = s.InUTurn;
        _speedKmh = s.SpeedKmh;
        if (double.IsNaN(_lastApplyT)) _lastApplyT = _t;   // a minute of data before the first change
        NoteTurnsAndTakeOvers(s);
        NoteProfile();
        if (!Smart.AutoTune)
        {
            _rollZeroGoal = double.NaN;
            SettleHeldUndo(false);
            return;
        }
        if (!s.Simulator) Learn(s);   // the simulator teaches nothing: its tractor is not the real one
        StepRollZero();
        Tick(s);
        Report();
    }

    private void NoteTurnsAndTakeOvers(SteerSample s)
    {
        if (_wasInTurn && !s.InUTurn)
        {
            _turnEndedT = _t;
            _trial.PassStart(_t);
            _letGoHeading = double.NaN;
        }
        _wasInTurn = s.InUTurn;
        // let go and taken back on the same line: the driver took the pass over; after turning round: a new pass
        if (_wasEngaged && !s.Engaged && !s.InUTurn) _letGoHeading = s.HeadingRad;
        else if (!_wasEngaged && s.Engaged)
        {
            _trial.Reengaged(_t, double.IsNaN(_letGoHeading) ? double.NaN : Math.Abs(Math.IEEERemainder(s.HeadingRad - _letGoHeading, 2 * Math.PI)));
            _letGoHeading = double.NaN;
        }
        _wasEngaged = s.Engaged;
    }

    private void Learn(SteerSample s)
    {
        bool steering = s.Engaged && !s.FreeDrive && !s.Reverse && s.ModuleSteers;
        bool onLine = steering && s.OnTrack && s.SpeedKmh > 3 && s.GoodData;
        _wasScale = s.WasScale;
        _rough = s.Rough;
        if (s.LineMoves != _lineMoves) { _lineMoves = s.LineMoves; _settle.LineMoved(); }
        bool held = _settle.Update(s.Easting, s.Northing, s.OffLineM, onLine);
        bool straight = onLine && Math.Abs(s.WheelsDeg) < 5;
        var a = _store.AutoSteer;

        _wasPath.Add(s.Easting, s.Northing, s.HeadingRad, steering && s.OnTrack && s.SpeedKmh > 2);
        if (_wasPath.Straight && s.GoodData) _was.Add(s.WheelsDeg, s.OffLineM, s.SpeedKmh);
        // from the straight ahead as the steering has learnt it: a zero a little off reads one side's angles too big and the other's
        // too small, which would pass for an Ackermann error (the learnt offset is without the side-hill compensation's part)
        double straightAhead = !double.IsNaN(s.OffsetDeg) ? s.OffsetDeg + (double.IsNaN(s.RollDeg) ? 0 : s.RollDeg * a.SideHillCompensation) : 0;
        _geometry.AddFix(s.T, s.Easting, s.Northing, s.HeadingRad, s.WheelsDeg + straightAhead, s.SpeedKmh, s.Reverse, s.GoodData && s.ModuleSteers, _store.Vehicle.Wheelbase);

        // the motor and the dead zone only while the line is held: the wheels slamming about while it is lost look like a motor fault
        _motor.DeadZoneDeg = a.DeadzoneHeading;
        bool motorMay = _motorGate.MayLearn(s.T, held, s.OffLineM) && !double.IsNaN(s.SentDeg);
        if (_motorGate.LossBegan)
        {
            _motor.Reset();
            _motorFast.Reset();
            _deadZone.Reset();
        }
        // with a fast gain the plain one is judged only where it steers alone: between the two speeds it is a blend of both
        _motor.AddSample(s.T, s.SentDeg, s.WheelsDeg, s.SpeedKmh, motorMay && (a.ProportionalGainFast <= 0 || s.SpeedKmh <= SpeedGain.SlowKmh));
        if (steering && s.SpeedKmh > 2 && !double.IsNaN(s.SentDeg))
        {
            if (a.ProportionalGainFast <= 0 || s.SpeedKmh <= SpeedGain.SlowKmh) _motor.AddSteered(s.T, s.SentDeg, s.WheelsDeg);
            else if (s.SpeedKmh >= FastGainFromKmh) _motorFast.AddSteered(s.T, s.SentDeg, s.WheelsDeg);
        }
        _motorFast.DeadZoneDeg = a.DeadzoneHeading;
        _motorFast.AddSample(s.T, s.SentDeg, s.WheelsDeg, s.SpeedKmh, motorMay && s.SpeedKmh >= FastGainFromKmh);
        _deadZone.AddSample(s.T, s.SentDeg, s.WheelsDeg, s.InDeadZone, s.SpeedKmh, motorMay);

        bool pp = PurePursuitSteers;
        _lookAhead.AddSample(s.Easting, s.Northing, s.OffLineM, held && pp);
        _lookAheadSpeed.AddSample(s.Easting, s.Northing, s.OffLineM, held && pp, s.SpeedKmh);
        _acquire.AddSample(s.Easting, s.Northing, s.OffLineM, onLine && pp);
        _integral.AddSample(s.Easting, s.Northing, s.OffLineM, straight && held && pp);
        _uTurn.AddSample(s.Easting, s.Northing, s.OffLineM, s.InUTurn && !s.TurnByModel, onLine, s.GoodData);   // (the compensation is Pure Pursuit's and Stanley's)
        _sideHill.AddSample(s.Easting, s.Northing, s.RollDeg, s.WheelsDeg, s.OffLineM, onLine);
        if (s.Plane != _plane)
        {
            // another field: its own ground, and its own metres
            _plane = s.Plane;
            _roll.OtherField();
            _rollZeroGoal = double.NaN;
        }
        _roll.TurnedZero = _store.Ahrs.RollZeroTurned;
        _roll.LearntZero = _store.Ahrs.RollZeroLearnt;
        _roll.ZeroIs(_store.Ahrs.RollZero);
        _roll.AddSample(s.Easting, s.Northing, s.HeadingRad, s.RollDeg, straight && Math.Abs(s.OffLineM) < 0.1);
        _roll.AddWay(s.T, s.Easting, s.Northing, s.SpeedKmh / 3.6, s.RollDeg, s.GoodData && !s.Reverse);
        bool fused = !double.IsNaN(s.GpsHeadingRad);
        _fusion.AddSample(fused ? s.GpsHeadingRad : 0, fused ? s.HeadingRad : 0, fused && straight && s.SpeedKmh > 5);

        _gear.AddSample(s.T, double.IsNaN(s.SentDeg) ? s.WheelsDeg : s.SentDeg, s.WheelsDeg, steering && !double.IsNaN(s.SentDeg) && s.SpeedKmh > 1);
        if (_t - _analyzedT > 10)
        {
            _analyzedT = _t;
            if (_gear.TakeNew()) _gear.Analyze();
        }
        _trial.Feed(s.T, s.OffLineM, s.SpeedKmh, Math.Abs(s.WheelsDeg) >= 5, held);

        bool holding = steering && s.OnTrack && s.SpeedKmh > 1;
        if (_useOf != Smart.Method) { _useOf = Smart.Method; _mpcUse.Reset(); }
        if (holding && held) _mpcUse.Add(Smart.Method is SteerMethod.Hybrid or SteerMethod.Ilqr or SteerMethod.Auto ? s.MpcShare : Smart.Method == SteerMethod.Mpc ? 1 : 0);
        _deadTimeS = s.DeadTimeS;
        // (the method in the key: another one is another pass; the direction: the way back is one too)
        if (_passes.Feed(s.T, holding, s.Pass + (s.SameWay ? "+" : "-"), Smart.Method.ToString(), s.Easting, s.Northing, s.OffLineM, onLine && !_settle.Moved) is { } pass) TurnsPass(pass);
    }

    private int _plane;
    private RoughGroundReport? _rough;

    // another vehicle loaded: its own steering, its own learning
    private void NoteProfile()
    {
        string profile = Profile, tool = _store.ActiveToolProfileName ?? "";
        bool toolChanged = _tool != null && _tool != tool;
        _tool = tool;
        if (profile == _profile)
        {
            if (toolChanged && Smart.PerTool) NoteTool(tool);
            return;
        }
        bool first = _profile == null;
        _profile = profile;
        if (first) return;
        _heldUndo.Drop();   // judged on the other vehicle
        _rollZeroGoal = double.NaN;
        DropTurns();      // the profile brought its own value
        ResetAll();
        _roll.Reset();
        _gear.Reset();
        ForgetMotorLimits();
        _undoneUntil.Clear();
        _held.Clear();
        _log.Clear();
        _wasWarned = null;
        _seen = null;
        _status = null;
        _lastApplyT = _t;
    }

    private string? _tool;

    // another implement with its own steering values (ToolTunes put them in at the load): the tuners learnt the one before
    private void NoteTool(string tool)
    {
        DropTurns();
        ResetAll();
        _held.Clear();
        _seen = null;
        _lastApplyT = _t;
        Note(OperatorText.Say("Implement: {name}, with its own steering values", Words("name", tool)));
    }

    // The roll zero on its way to where it was found to be. A jump would push the line aside under a steering tractor; a hundredth
    // of a degree a second is half a millimetre on a 3 m high antenna, which nobody feels and the steering follows.
    private const double RollZeroStepDeg = 0.01, RollZeroStepS = 1;
    private double _rollZeroGoal = double.NaN, _rollZeroSteppedT = -1e9;

    private void StepRollZero()
    {
        if (double.IsNaN(_rollZeroGoal) || (_engaged && _t - _rollZeroSteppedT < RollZeroStepS)) return;
        _rollZeroSteppedT = _t;
        if (_seen != null && _seen != SeenNow()) { _rollZeroGoal = double.NaN; return; }   // somebody else set something: Tick deals with it
        double left = _rollZeroGoal - _store.Ahrs.RollZero;
        bool there = !_engaged || Math.Abs(left) <= RollZeroStepDeg;
        _store.Ahrs.RollZero = there ? _rollZeroGoal : Math.Round(_store.Ahrs.RollZero + Math.Sign(left) * RollZeroStepDeg, 3);
        _seen = SeenNow();
        if (!there) return;
        _rollZeroGoal = double.NaN;
        _save();
    }

    // ---- deciding ----

    private void Tick(SteerSample s)
    {
        if (_t - _lastCheckT < CheckEveryS) return;
        double before = _lastCheckT;
        _lastCheckT = _t;
        double sinceTurn = _t - _turnEndedT;
        bool window = sinceTurn >= 0 && sinceTurn <= TunerGate.AfterTurnS;

        if (WizardOpen) { _status = OperatorText.Say("Paused while the Steer Wizard is open"); return; }
        if (ChangedByHand()) return;
        if (s.Simulator) { _status = OperatorText.Say("Paused in the simulator"); return; }
        if (_inTurn || (!s.GoodData && _engaged))
        {
            // in the U-turn the check is not used up: the short window after it must not be missed
            if (_inTurn) _lastCheckT = before;
            _status = OperatorText.Say("Learning...");
            return;
        }
        if (CheckTrial()) return;
        double left = SteerAutoGuard.CooldownS - (_t - _lastApplyT);
        if (left > 0)
        {
            if (TunerGate.CooldownEndsInWindow(left, sinceTurn)) _lastCheckT = before;
            _status = OperatorText.Say("Learning...");
            return;
        }
        if (!TunerGate.MayApply(_engaged, _inTurn, sinceTurn))
        {
            _status = OperatorText.Say("Learning, changes wait for the next pass");
            return;
        }
        if (Baseline is not { } b)
        {
            TakeBaseline();
            _save();
            return;
        }

        var was = SteerBaseline.From(_store);
        _judgedByItsTuner = _trialSteadies = _trialLosingLine = false;
        var done = TryApply(b, was);
        if (done == null)
        {
            if (window) _lastCheckT = before;
            _status = OperatorText.Say("Learning...");
            return;
        }
        _lastApplyT = _t;
        // A change whose effect is not in holding the line (coming onto it, the U-turn, the roll zero that moves the line
        // itself) would be judged by chance: its own tuner, watching what it changed, goes back if it went too far.
        if (_judgedByItsTuner) _trialBefore = null;
        else
        {
            _trialBefore = was;
            _trial.Begin(_t, _trialOf.ToString());
            _lookAhead.MarkTrialStart();
        }
        _status = OperatorText.Say("Last change:").Then(done);
        Note(done);
        Changed?.Invoke(done);
    }

    private bool RecentlyUndone(string key) => _undoneUntil.TryGetValue(key, out double until) && until > _t;

    // Whether a suggestion may be applied; one the limits stop is shown (and logged the first time).
    private bool Allowed(Tuned what, bool wants, bool within, string start, string suggested)
    {
        if (!wants) { _held.Remove(what); return false; }
        if (RecentlyUndone(what.ToString()))
        {
            _held[what] = TuneTexts.Name(what).ThenSay("Undone recently, tried again later").Wire;
            return false;
        }
        if (within)
        {
            _held.Remove(what);
            _trialOf = what;
            return true;
        }
        var line = TuneTexts.Name(what).ThenSay("Starting value {start}, suggested {new}", Words("start", start), Words("new", suggested));
        if (!_held.ContainsKey(what)) Note(OperatorText.Say("At the limit:").Then(line));
        _held[what] = line.Wire;
        return false;
    }

    // the zeros first, then the geometry, the motor and the rest: each later one builds on the earlier ones
    private OperatorText? TryApply(SteerBaseline b, SteerBaseline now)
    {
        now = SteerBaseline.Load(now.Save())!;
        static string F(double v, int digits) => TuneTexts.F(v, digits);
        static string N(int? v) => v?.ToString(CultureInfo.InvariantCulture) ?? "";

        double reads = _was.Known ? _was.ReadsDeg : 0;
        int counts = WasZeroMath.CountsToMove(reads, 0, (int)Math.Round(now.Cpd), now.Ackermann, _wasScale);
        double leastZeroStep = SteerAutoGuard.MinWasStepDeg;
        if (Allowed(Tuned.WasZero, _was.Known && Math.Abs(reads) >= leastZeroStep && _was.HalvesAgree(), SteerAutoGuard.WasOffsetOk(b, now.WasOffset + counts, now.Cpd * _wasScale),
            N(b.WasOffset), N((now.WasOffset + counts))))
        {
            int old = now.WasOffset;
            now.WasOffset += counts;
            Write(now);
            _was.Moved(-reads);
            _geometry.Reset();   // measured with the old zero: further with the new one it would look like an Ackermann error
            _sideHill.Reset();
            ResetLineTuners();
            var text = TuneTexts.Change(Tuned.WasZero, N(old), N(now.WasOffset));
            if (SteerAutoGuard.WasMountWarning(reads, now.WasOffset, _wasWarned ?? b.WasOffset, now.Cpd * _wasScale))
            {
                _wasWarned = now.WasOffset;
                text = text.ThenSay("Check the steer angle sensor's mounting: a move this big is usually mechanical.");
            }
            return text;
        }

        // (a roll zero that jumps while AutoSteer is on moves the line under the tractor: then it goes over bit by bit, StepRollZero)
        var rollV = _roll.Recommend(now.RollZero, out double rollZero);
        if (_roll.Sure && double.IsNaN(_rollZeroGoal) && _store.Ahrs.RollZeroLearnt != now.RollZero)
        {
            _store.Ahrs.RollZeroLearnt = now.RollZero;   // tomorrow it starts from here
            _save();
        }
        if (Allowed(Tuned.RollZero, rollV == TuneVerdict.RollZeroOff, SteerAutoGuard.RollZeroOk(b, rollZero), F(b.RollZero, 2) + "°", F(rollZero, 2) + "°"))
        {
            var text = TuneTexts.Change(Tuned.RollZero, F(now.RollZero, 2) + "°", F(rollZero, 2) + "°").Then(TuneTexts.Why(rollV));
            _rollZeroGoal = rollZero;
            StepRollZero();
            _judgedByItsTuner = true;
            ResetLineTuners();
            return text;
        }

        // the roll compensation's timing and height, right after its zero: every position on rough ground rests on them
        var rough = _rough is { } r && r.WithShiftS == now.RollShift && r.WithGain == now.RollGain ? _rough : null;
        if (Allowed(Tuned.RollCompensation, rough is { RollWants: true }, rough != null && SteerAutoGuard.RollShiftOk(b, rough.RollShiftS) && SteerAutoGuard.RollGainOk(b, rough.RollGain),
            Roll(b.RollShift, b.RollGain), rough != null ? Roll(rough.RollShiftS, rough.RollGain) : ""))
        {
            var text = TuneTexts.Change(Tuned.RollCompensation, Roll(now.RollShift, now.RollGain), Roll(rough!.RollShiftS, rough.RollGain));
            now.RollShift = rough.RollShiftS;
            now.RollGain = rough.RollGain;
            Write(now);
            ResetLineTuners();
            return text;
        }
        static string Roll(double shift, double gain) => TuneTexts.F(shift, 2) + " s / " + TuneTexts.F(gain * 100, 0) + " %";

        // the geometry only on a sensor zero known to be right: a zero error would be taken for its own
        bool zeroKnown = _was.Known && Math.Abs(reads) < leastZeroStep;
        int cpdNow = (int)Math.Round(now.Cpd);
        int? cpd = zeroKnown ? _geometry.RecommendedCpd(cpdNow, LostTurningMadeUpFor) : null;
        int? ackermann = zeroKnown ? _geometry.RecommendedAckermann(now.Ackermann, LostTurningMadeUpFor) : null;
        if (Allowed(Tuned.CountsPerDegree, cpd.HasValue && SteerAutoGuard.ScaleStepWorth(cpdNow, cpd.Value), cpd.HasValue && SteerAutoGuard.CpdOk(b, cpd.Value), F(b.Cpd, 0), N(cpd)))
        {
            var text = TuneTexts.Change(Tuned.CountsPerDegree, N(cpdNow), N(cpd));
            now.Cpd = cpd.Value;
            return Geometry(text);
        }
        if (Allowed(Tuned.Ackermann, ackermann.HasValue && SteerAutoGuard.ScaleStepWorth(now.Ackermann, ackermann.Value,
                LostTurningMadeUpFor ? SteerAutoGuard.MinAckermannStepShareLearnt : 0.03), ackermann.HasValue && SteerAutoGuard.AckermannOk(b, ackermann.Value),
            N(b.Ackermann), N(ackermann)))
        {
            var text = TuneTexts.Change(Tuned.Ackermann, N(now.Ackermann), N(ackermann));
            now.Ackermann = ackermann.Value;
            return Geometry(text);
        }
        OperatorText Geometry(OperatorText text)
        {
            Write(now);
            _geometry.Reset();
            _was.Reset();   // the readings so far are on the old scale
            _sideHill.Reset();
            ResetLineTuners();
            return text;
        }

        // the sensor's linearity right after its scale
        var lin = Linearity(now, out double middle, out double big);
        if (Allowed(Tuned.Linearity, zeroKnown && lin == TuneVerdict.SensorNotLinear, SteerAutoGuard.LinearityOk(b, middle, big),
            F(b.LinMiddle, 2) + " / " + F(b.LinBig, 2), F(middle, 2) + " / " + F(big, 2)))
        {
            var text = TuneTexts.Change(Tuned.Linearity, F(now.LinMiddle, 2) + " / " + F(now.LinBig, 2), F(middle, 2) + " / " + F(big, 2)).Then(TuneTexts.Why(lin));
            now.LinMiddle = middle;
            now.LinBig = big;
            Write(now);
            return text;
        }

        var v = _motor.Recommend(now.Kp, now.MinPwm, out int kp, out int pwm, _store.AutoSteer.MaxPwm);
        // (its strength is measured itself, a minute later again: waiting up to half an hour for the line to tell left it weak)
        bool weak = false;
        if (v == TuneVerdict.Collecting) weak = (v = _motor.RecommendWeak(now.Kp, out kp)) == TuneVerdict.Slow;
        if (Allowed(Tuned.Motor, Wants(v) && (kp != now.Kp || pwm != now.MinPwm), SteerAutoGuard.KpOk(b, kp) && SteerAutoGuard.MinPwmOk(b, pwm),
            b.Kp + " / " + b.MinPwm, kp + " / " + pwm))
        {
            var text = TuneTexts.Change(Tuned.Motor, now.Kp + " / " + now.MinPwm, kp + " / " + pwm).Then(TuneTexts.Why(v));
            now.Kp = kp;
            now.MinPwm = pwm;
            Write(now);
            _judgedByItsTuner = weak;
            _motor.ResetAll();
            _motorFast.ResetAll();   // without a fast gain of its own the fast side steers with this one too
            return text;
        }

        // The fast gain. Where there is one, the plain tuner sees no fast driving: on a field worked only fast nobody else would put
        // a wrong minimum PWM right (the one value for both), and the fast gain would go down to its limit for it.
        v = _motorFast.Recommend(now.KpFast > 0 ? now.KpFast : now.Kp, now.MinPwm, out int kpFast, out int fastPwm, _store.AutoSteer.MaxPwm);
        weak = false;
        if (v == TuneVerdict.Collecting && now.KpFast > 0) weak = (v = _motorFast.RecommendWeak(now.KpFast, out kpFast)) == TuneVerdict.Slow;
        bool pwmFirst = fastPwm != now.MinPwm;
        if (Allowed(Tuned.MinPwm, now.KpFast > 0 && pwmFirst && v is TuneVerdict.Oscillates or TuneVerdict.DeadBand, SteerAutoGuard.MinPwmOk(b, fastPwm),
            b.MinPwm.ToString(CultureInfo.InvariantCulture), fastPwm.ToString(CultureInfo.InvariantCulture)))
        {
            var text = TuneTexts.Change(Tuned.MinPwm, N(now.MinPwm), N(fastPwm)).Then(TuneTexts.Why(v));
            now.MinPwm = fastPwm;
            Write(now);
            _motorFast.ResetAll();
            _motor.ResetAll();
            return text;
        }
        if (Allowed(Tuned.MotorFast, !pwmFirst && v is TuneVerdict.Oscillates or TuneVerdict.Slow && kpFast != now.KpFast, SteerAutoGuard.KpFastOk(b, kpFast), N(b.Kp), N(kpFast)))
        {
            var text = TuneTexts.Change(Tuned.MotorFast, now.KpFast > 0 ? N(now.KpFast) : "-", N(kpFast)).Then(TuneTexts.Why(v));
            now.KpFast = kpFast;
            Write(now);
            _judgedByItsTuner = weak;
            _motorFast.ResetAll();
            _motor.ResetAll();   // a fast gain switched on: the plain one's samples so far had the fast side in them
            return text;
        }

        v = _fusion.Recommend(now.FusionWeight, 0.002, GpsHeadingFusionService.FusionShareToWeight, out double weight);
        if (Allowed(Tuned.Fusion, Wants(v), SteerAutoGuard.FusionOk(b, weight), Percent(b.FusionWeight), Percent(weight)))
        {
            var text = TuneTexts.Change(Tuned.Fusion, Percent(now.FusionWeight), Percent(weight)).Then(TuneTexts.Why(v));
            now.FusionWeight = weight;
            Write(now);
            _fusion.Reset();
            return text;
        }
        static string Percent(double w) => TuneTexts.F(w / GpsHeadingFusionService.FusionShareToWeight * 100, 1) + " %";

        v = _deadZone.Recommend(now.DeadZoneHeading * 0.01, now.DeadZoneDelay, 0.1, 5, 1, 10, out double zone, out int delay);
        int zoneCenti = (int)Math.Round(zone * 100);
        if (Allowed(Tuned.DeadZone, Wants(v) && (zoneCenti != now.DeadZoneHeading || delay != now.DeadZoneDelay),
            SteerAutoGuard.DeadZoneOk(b, zoneCenti) && SteerAutoGuard.DelayOk(b, delay), Zone(b.DeadZoneHeading, b.DeadZoneDelay), Zone(zoneCenti, delay)))
        {
            var text = TuneTexts.Change(Tuned.DeadZone, Zone(now.DeadZoneHeading, now.DeadZoneDelay), Zone(zoneCenti, delay)).Then(TuneTexts.Why(v));
            now.DeadZoneHeading = zoneCenti;
            now.DeadZoneDelay = delay;
            Write(now);
            _deadZone.Reset();
            return text;
        }
        static string Zone(int centi, int s) => TuneTexts.F(centi * 0.01, 1) + "° / " + s + " s";

        v = _lookAhead.Recommend(now.Hold, 1, 7, out double hold);
        bool lost = _lookAhead.LosingLine && _lostLineRaises.MayBypass(_lookAhead.WeaveM);
        // the line being lost on the tractor outranks the simulation, a few times in a row at most
        if (Allowed(Tuned.LookAhead, Wants(v) && Math.Abs(hold - now.Hold) > 1e-9, SteerAutoGuard.HoldOk(b, hold), F(b.Hold, 1), F(hold, 1))
            && (lost || SimulationAccepts(Tuned.LookAhead, now, hold, now.SpeedFactor, now.AcquireFactor)))
        {
            var text = TuneTexts.Change(Tuned.LookAhead, F(now.Hold, 1), F(hold, 1)).Then(TuneTexts.Why(v));
            _trialSteadies = v == TuneVerdict.Weaves;
            _trialLosingLine = lost;
            _lostLineRaises.HoldChanged(_lookAhead.LosingLine, lost, _lookAhead.WeaveM);
            now.Hold = hold;
            Write(now);
            _lookAhead.Reset();
            _lookAheadSpeed.Reset();
            return text;
        }

        v = _lookAheadSpeed.Recommend(now.SpeedFactor, 0.5, 3, out double factor);
        if (Allowed(Tuned.SpeedFactor, Wants(v) && Math.Abs(factor - now.SpeedFactor) > 1e-9, SteerAutoGuard.SpeedFactorOk(b, factor), F(b.SpeedFactor, 1), F(factor, 1))
            && SimulationAccepts(Tuned.SpeedFactor, now, now.Hold, factor, now.AcquireFactor))
        {
            var text = TuneTexts.Change(Tuned.SpeedFactor, F(now.SpeedFactor, 1), F(factor, 1)).Then(TuneTexts.Why(v, true));
            _trialSteadies = v == TuneVerdict.Weaves;
            now.SpeedFactor = factor;
            Write(now);
            _lookAhead.Reset();
            _lookAheadSpeed.Reset();
            return text;
        }

        v = _acquire.Recommend(now.AcquireFactor, 0.2, 3, out double acquire);
        if (Allowed(Tuned.Acquire, Wants(v) && Math.Abs(acquire - now.AcquireFactor) > 1e-9, SteerAutoGuard.AcquireOk(b, acquire), F(b.AcquireFactor, 2), F(acquire, 2))
            && SimulationAccepts(Tuned.Acquire, now, now.Hold, now.SpeedFactor, acquire))
        {
            var text = TuneTexts.Change(Tuned.Acquire, F(now.AcquireFactor, 2), F(acquire, 2)).Then(TuneTexts.Why(v));
            now.AcquireFactor = acquire;
            Write(now);
            _acquire.Reset();
            _judgedByItsTuner = true;
            return text;
        }

        v = _integral.Recommend(now.Integral, 0, 1, out double integral);
        if (Allowed(Tuned.Integral, Wants(v) && Math.Abs(integral - now.Integral) > 1e-9, SteerAutoGuard.IntegralOk(b, integral), F(b.Integral, 2), F(integral, 2)))
        {
            var text = TuneTexts.Change(Tuned.Integral, F(now.Integral, 2), F(integral, 2)).Then(TuneTexts.Why(v));
            now.Integral = integral;
            Write(now);
            _integral.Reset();
            return text;
        }

        v = _uTurn.Recommend(now.UTurnComp, 0.2, 2, out double comp);
        if (Allowed(Tuned.UTurn, Wants(v) && Math.Abs(comp - now.UTurnComp) > 1e-9, SteerAutoGuard.UTurnOk(b, comp), F(b.UTurnComp, 1), F(comp, 1)))
        {
            var text = TuneTexts.Change(Tuned.UTurn, F(now.UTurnComp, 1), F(comp, 1)).Then(TuneTexts.Why(v));
            now.UTurnComp = comp;
            Write(now);
            _uTurn.Reset();
            _judgedByItsTuner = true;
            return text;
        }

        v = _sideHill.Recommend(now.SideHill, 0, 1, out double side);
        if (Allowed(Tuned.SideHill, v == TuneVerdict.Recommend, SteerAutoGuard.SideHillOk(b, side), F(b.SideHill, 2), F(side, 2)))
        {
            var text = TuneTexts.Change(Tuned.SideHill, F(now.SideHill, 2), F(side, 2)).Then(TuneTexts.Why(v));
            now.SideHill = side;
            Write(now);
            _sideHill.Reset();
            ResetLineTuners();
            return text;
        }

        // nothing else wants a change: the model steering's own settings, a step at a time
        BeginTurns();
        return null;
    }

    // the linearity the geometry has measured (the one in use where a band has too few samples)
    private TuneVerdict Linearity(SteerBaseline now, out double middle, out double big)
    {
        middle = now.LinMiddle;
        big = now.LinBig;
        _geometry.Linearity(out double m, out double b);
        if (double.IsNaN(m) && double.IsNaN(b)) return TuneVerdict.Collecting;
        // the turning share is learnt by angle: the tyres lose more at small angles than at big ones, which looks just like a
        // sensor that is not linear
        if (LostTurningMadeUpFor) return TuneVerdict.Good;
        if (!double.IsNaN(m)) middle = Math.Round(WasLinearity.Clamp(m), 3);
        if (!double.IsNaN(b)) big = Math.Round(WasLinearity.Clamp(b), 3);
        return Math.Abs(middle - now.LinMiddle) < 0.02 && Math.Abs(big - now.LinBig) < 0.02 ? TuneVerdict.Good : TuneVerdict.SensorNotLinear;
    }

    private static bool Wants(TuneVerdict v) => v != TuneVerdict.Collecting && v != TuneVerdict.Good;

    // a look-ahead change is tried in a simulation of this tractor first, once its steering gear is measured
    private bool SimulationAccepts(Tuned what, SteerBaseline now, double hold, double mult, double acquire)
    {
        if (!_gear.Ready) return true;
        var current = new SteerSim.Look { Hold = now.Hold, Mult = now.SpeedFactor, Acquire = now.AcquireFactor };
        var candidate = new SteerSim.Look { Hold = hold, Mult = mult, Acquire = acquire };
        // (the simulated wheels do not ease onto the angle: that time is in the delay, or a weak motor's weaving is missed)
        double delay = SteerDynamics.PlannedDelayS(_gear.DelayS, _gear.AnswerPerS);
        if (SteerSim.NotWorse(current, candidate, _store.Vehicle.Wheelbase, _speedKmh > 3 ? _speedKmh : 8, delay, _gear.MaxRateDegS, _gear.BacklashDeg,
            _store.Vehicle.MaxSteerAngle, out double nowCm, out double candidateCm)) return true;
        _held[what] = TuneTexts.Name(what).ThenSay("Worse in the simulation ({old} → {new} cm)", Words("old", TuneTexts.F(nowCm, 1)), Words("new", TuneTexts.F(candidateCm, 1))).Wire;
        return false;
    }

    // ---- a change on trial ----

    // what of a sensor a change moved; null: nothing of a sensor
    private static HeldValue? SensorChange(Tuned what) => what switch
    {
        Tuned.WasZero => HeldValue.WasZero,
        Tuned.RollZero => HeldValue.RollZero,
        Tuned.CountsPerDegree or Tuned.Ackermann => HeldValue.WasScale,
        Tuned.Linearity => HeldValue.WasLinearity,
        Tuned.RollCompensation => HeldValue.RollCompensation,
        _ => null,
    };

    private bool UndoMayApply(Tuned what) => TunerGate.UndoMayApply(SensorChange(what) != null, _engaged, _inTurn, _t - _turnEndedT);

    // true: nothing else changes now
    private bool CheckTrial()
    {
        if (_heldUndo.Held)
        {
            if (!UndoMayApply(_heldOf))
            {
                // (the 5 s cadence must not miss the 3 s window)
                _status = OperatorText.Say("Learning, changes wait for the next pass");
                return true;
            }
            if (ApplyHeldUndo()) return true;
        }
        if (!_trial.Active) return false;
        var v = _trial.Evaluate(_t, out double beforeCm, out double afterCm);
        if (v == ChangeVerdict.Pending)
        {
            _status = OperatorText.Say("Checking the last change:").Then(TuneTexts.Name(_trialOf));
            return true;
        }
        bool takeOvers = _trial.TakeOversRose;
        // It was losing the line before: a longer look-ahead is the cure, and the figures of a tractor swinging that wide
        // change by chance from one pass to the next. Kept while not much worse.
        if (v == ChangeVerdict.Worse && !takeOvers && _trialSteadies && (beforeCm > LostLineRaises.LostLineCm || _trialLosingLine)
            && LostLineRaises.KeepDespiteWorse(beforeCm, afterCm)) v = ChangeVerdict.Same;
        if (v == ChangeVerdict.Worse && _trialBefore != null && !UndoMayApply(_trialOf))
        {
            // the undo of a sensor's zero or scale moves the line under the tractor as the change did: at the next pass change
            _heldOf = _trialOf;
            _heldUndo.Hold(_trialOf.ToString(), SensorChange(_trialOf) ?? HeldValue.WasZero, _trialBefore, SteerBaseline.From(_store), Profile, beforeCm, afterCm, takeOvers);
            ForgetTrial();
            _status = OperatorText.Say("Learning, changes wait for the next pass");
            return true;
        }
        Finish(v, _trialOf, beforeCm, afterCm, takeOvers);
        return true;
    }

    private void SettleHeldUndo(bool force)
    {
        if (!_heldUndo.Held || (!force && (WizardOpen || !UndoMayApply(_heldOf)))) return;
        ApplyHeldUndo();
        Report();
    }

    private bool ApplyHeldUndo()
    {
        double beforeCm = _heldUndo.BeforeCm, afterCm = _heldUndo.AfterCm;
        bool takeOvers = _heldUndo.TakeOvers;
        var undo = _heldUndo.Take(Profile, SteerBaseline.From(_store));
        if (undo == null) return false;   // the zero moved since: it is no longer the one judged
        _trialBefore = undo;
        Finish(ChangeVerdict.Worse, _heldOf, beforeCm, afterCm, takeOvers);
        return true;
    }

    private void Finish(ChangeVerdict v, Tuned what, double beforeCm, double afterCm, bool takeOvers)
    {
        OperatorText Figures(OperatorText text) => double.IsNaN(beforeCm) || double.IsNaN(afterCm) ? text
            : text.ThenSay("({old} → {new} cm)", Words("old", TuneTexts.F(beforeCm, 1)), Words("new", TuneTexts.F(afterCm, 1)));
        OperatorText said;
        if (v == ChangeVerdict.Worse && _trialBefore != null)
        {
            _trialBefore.RollZero = _store.Ahrs.RollZero;   // on its own way (StepRollZero), and no part of what was tried
            Write(_trialBefore);
            bool lookAhead = what == Tuned.LookAhead;
            ResetAll(keepLostLine: !lookAhead, keepLearnGate: true);
            _undoneUntil[what.ToString()] = _t + RetryUndoneS;
            // both come from the same measurement: the one undone, the other would be tried a minute later
            if (SensorChange(what) == HeldValue.WasScale)
                _undoneUntil[nameof(Tuned.CountsPerDegree)] = _undoneUntil[nameof(Tuned.Ackermann)] = _t + RetryUndoneS;
            // two tuners set the minimum PWM: what the one had to take back the other does not try either
            if (what is Tuned.MinPwm or Tuned.Motor)
                _undoneUntil[nameof(Tuned.MinPwm)] = _undoneUntil[nameof(Tuned.Motor)] = _t + RetryUndoneS;
            _lostLineRaises.Undone(lookAhead);
            said = Figures((takeOvers ? OperatorText.Say("Undone, the driver took over more often:") : OperatorText.Say("Undone, it steered worse:")).Then(TuneTexts.Name(what)));
            Changed?.Invoke(said);
        }
        else if (v == ChangeVerdict.Unclear) said = OperatorText.Say("Kept, too little comparable driving to check:").Then(TuneTexts.Name(what));
        else said = Figures(OperatorText.Say("Checked, kept:").Then(TuneTexts.Name(what)));
        ForgetTrial();
        _lastApplyT = _t;
        Note(said);
        _status = said;
    }

    private void ForgetTrial()
    {
        _trial.Forget();
        _trialBefore = null;
    }

    // ---- the model steering's own settings, two values taking turns pass by pass ----

    private sealed record Turns(Tuned What, string Key, double Old, double New) { public double Now { get; set; } = Old; }
    private Turns? _turns;
    private readonly TurnsTrial _turnsTrial = new();
    private readonly Dictionary<Tuned, int> _turnsWay = new();
    private int _turnsNext;
    private readonly MethodUse _mpcUse = new();
    private SteerMethod? _useOf;
    private double _deadTimeS;

    /// <summary>Whether the step changes anything while the line is held as lately (the hybrid's LQR holds it there).</summary>
    private bool HasSay(Tuned what, double now, double next) => what == Tuned.Horizon
        ? _mpcUse.Matters
        : (Smart.Method != SteerMethod.Lqr && _mpcUse.Matters)
            || (Smart.Method != SteerMethod.Mpc && MethodUse.StyleMovesLqr((int)Math.Round(now), (int)Math.Round(next),
                Smart.Method is SteerMethod.Hybrid or SteerMethod.Ilqr or SteerMethod.Auto, Math.Round(_deadTimeS, 1)));

    private double Get(Tuned what) => what == Tuned.Style ? Smart.Calm : Smart.HorizonS;
    private void Set(Tuned what, double v)
    {
        if (what == Tuned.Style) Smart.Calm = (int)Math.Round(v);
        else Smart.HorizonS = v;
    }

    private void BeginTurns()
    {
        if (_turns != null || _store.Guidance.IsStanley || Smart.Method == SteerMethod.PurePursuit) return;
        Tuned[] all = Smart.Method == SteerMethod.Lqr ? new[] { Tuned.Style } : new[] { Tuned.Style, Tuned.Horizon };
        for (int i = 0; i < all.Length; i++)
        {
            var what = all[_turnsNext++ % all.Length];
            (double min, double max, double step) = what == Tuned.Style ? (1.0, 10.0, 1.0) : (2.0, 5.0, 0.5);
            int way = _turnsWay.GetValueOrDefault(what, 1);
            for (int n = 0; n < 2; n++, way = -way)
            {
                string key = what + (way > 0 ? "+" : "-");
                double old = Get(what), next = Math.Clamp(old + way * step, min, max);
                if (RecentlyUndone(key) || Math.Abs(next - old) < 1e-9 || !HasSay(what, old, next)) continue;
                _turnsWay[what] = way;
                _turnsTrial.Begin();
                _turns = new Turns(what, key, old, next);
                Note(OperatorText.Say("Trying in turns, pass by pass:").Then(TuneTexts.Change(what, TuneTexts.F(old, 1), TuneTexts.F(next, 1))));
                return;   // nothing changed yet: the pass now is the old value's
            }
        }
    }

    private void TurnsPass(PassResult pass)
    {
        if (_turns is not { } turns) return;
        if (Math.Abs(Get(turns.What) - turns.Now) > 1e-9) { DropTurns(); return; }   // changed by hand: the operator's value stays
        double cm = pass.LengthM < TurnsTrial.MinPassM ? double.NaN : TurnsTrial.HeldRmsCm(pass.Track);
        if (double.IsNaN(cm)) return;   // the same value's turn again
        var v = _turnsTrial.Add(cm);
        if (v == TurnsVerdict.Pending)
        {
            SetTurns(turns, _turnsTrial.NewsTurn ? turns.New : turns.Old);
            return;
        }
        bool better = v == TurnsVerdict.Better;
        SetTurns(turns, better ? turns.New : turns.Old);
        DropTurns();
        if (better) _save();
        else
        {
            _undoneUntil[turns.Key] = _t + TurnsRestS;
            _turnsWay[turns.What] = -_turnsWay[turns.What];
        }
        Note((better ? OperatorText.Say("Better, kept:") : OperatorText.Say("No better, left as it was:"))
            .Then(TuneTexts.Change(turns.What, TuneTexts.F(turns.Old, 1), TuneTexts.F(turns.New, 1)))
            .ThenSay("({old} → {new} cm)", Words("old", TuneTexts.F(_turnsTrial.OldCm, 1)), Words("new", TuneTexts.F(_turnsTrial.NewCm, 1))));
    }

    // (not saved while they take turns, whatever else saves the profile: a tablet losing its power would keep the value being
    // tried for good. Only the outcome is saved)
    private void SetTurns(Turns turns, double value)
    {
        Set(turns.What, value);
        Smart.Trial = new SteerTrial(turns.What == Tuned.Style, value, turns.Old);
        turns.Now = value;
        _seen = SeenNow();   // its own change, not one by hand
    }

    private void EndTurns(bool restore)
    {
        if (_turns is { } turns && restore && Math.Abs(Get(turns.What) - turns.Now) < 1e-9) Set(turns.What, turns.Old);
        DropTurns();
    }

    private void DropTurns()
    {
        _turns = null;
        Smart.Trial = null;
    }

    // ---- values ----

    private void Write(SteerBaseline v)
    {
        v.WriteTo(_store);
        _seen = SeenNow();
        _save();
    }

    // the tuned values and what their data rests on: anything else than the tuner last wrote is a change by hand
    private string SeenNow()
    {
        var v = _store.Vehicle;
        var m = Smart;
        return SteerBaseline.From(_store).Save() + "|" + FormattableString.Invariant(
            $"{v.Wheelbase};{v.AntennaHeight};{v.AntennaPivot};{v.AntennaOffset};{v.MaxSteerAngle};{_store.Ahrs.IsRollInvert};{_store.AutoSteer.InvertWas};{_store.AutoSteer.MaxPwm};{_store.Guidance.IsStanley};{m.Method};{m.Calm};{m.HorizonS};{m.AdaptiveLookAhead}");
    }

    private bool ChangedByHand()
    {
        string now = SeenNow();
        bool changed = _seen != null && now != _seen;
        _seen = now;
        int? was = _lastZero;
        _lastZero = _store.AutoSteer.WasOffset;
        if (!changed) return false;
        _rollZeroGoal = double.NaN;
        EndTurns(true);
        // the sensor turned or fitted anew: the starting values must not bring its old place's zero back, nor limit the new one
        if (Baseline is { } start && was is { } old && Math.Abs(_store.AutoSteer.WasOffset - old) > SteerOffset.SensorMovedDeg * Math.Max(1, _store.AutoSteer.CountsPerDegree * _wasScale))
        {
            start.WasOffset = _store.AutoSteer.WasOffset;
            start.LinMiddle = start.LinBig = 1;   // measured on the old place of its arm
            Smart.TuneBaseline = start.Save();
            _wasWarned = null;
        }
        ResetAll();
        ForgetMotorLimits();
        _held.Clear();
        _lastApplyT = _t;
        _status = OperatorText.Say("Changed by hand, the tuner starts again");
        Note(_status);
        return true;
    }

    // how the line was held so far belongs to the old zero or geometry
    private void ResetLineTuners()
    {
        _fusion.Reset();
        _integral.Reset();
        _lookAhead.Reset();
        _lookAheadSpeed.Reset();
    }

    private void ResetAll(bool keepLostLine = false, bool keepLearnGate = false)
    {
        ForgetTrial();
        _was.Reset();
        _geometry.Reset();
        _motor.ResetAll();
        _motorFast.ResetAll();
        _deadZone.Reset();
        if (keepLostLine) _lookAhead.ResetKeepingLostLine();
        else _lookAhead.Reset();
        _lookAheadSpeed.Reset();
        _sideHill.Reset();
        // (the roll zero keeps what it collected: it takes a changed zero into account itself)
        _acquire.Reset();
        _integral.Reset();
        _uTurn.Reset();
        _fusion.Reset();
        if (!keepLearnGate) _motorGate.Reset();
    }

    // the Kp found swinging belongs to the values it swung with
    private void ForgetMotorLimits()
    {
        _motor.ForgetKpLimit();
        _deadZone.ForgetDelayLimit();
        _motorFast.ForgetKpLimit();
        _lostLineRaises.Reset();
    }

    // ---- the panel ----

    private void Note(OperatorText text)
    {
        _log.Insert(0, DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture) + "\t" + text.Wire);
        if (_log.Count > LogLines) _log.RemoveAt(_log.Count - 1);
        Noted?.Invoke(text);
    }

    /// <summary>A new line of the log, for the app's own log.</summary>
    public event Action<OperatorText>? Noted;

    private void Report()
    {
        var old = Smart.TuneReport;
        string status = _status?.Wire ?? string.Empty;
        if (old.Status == status && old.Log.SequenceEqual(_log) && old.Held.SequenceEqual(_held.Values)) return;
        Smart.TuneReport = new SteerTuneReport(status, _log.ToArray(), _held.Values.ToArray());
    }
}
