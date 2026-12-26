// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// The RTK bridge in the GPS cycle (<see cref="SmartSteeringConfig.RtkBridge"/>): with the RTK fix lost, the antenna's
/// position is carried on from the last RTK one by dead reckoning, or by the movement measured in the receiver's raw data
/// (TDCP) once that has shown it is better. In the background it examines itself while RTK is good: an outage played on a
/// second bridge, compared with the real position. Switched off, the position passes through untouched.
/// <para><b>Thread.</b> The GPS cycle's worker, as part of its pose step.</para>
/// </summary>
internal sealed class RtkBridgeStep
{
    public const string TdcpMethod = "TDCP";
    /// <summary>A bridge or exam that had the measured movement on fewer steps than this is no TDCP result.</summary>
    public const double MinTdcpShare = 0.9;
    public const double ExamIntervalS = 300;
    /// <summary>A shorter loss is not worth a message (a tree, a bridge).</summary>
    public const double TellAfterS = 3;

    public static readonly string BridgingNotice = OperatorText.Say("RTK fix lost: the RTK bridge carries the position on").Wire;
    public static readonly string EndedNotice = OperatorText.Say("The RTK bridge ended: without RTK the position can be off by 10-50 cm").Wire;

    private readonly ConfigurationStore _store;
    private readonly SteerMemory _memory;
    private readonly RtkBridge _bridge = new();
    private readonly Exam _exam = new(), _tdcpExam = new();
    private long _start;
    private string _source = "", _method = "", _profile = "";
    private bool _usesTdcp, _told;

    public RtkBridgeStep(ConfigurationStore store, SteerMemory memory)
    {
        _store = store;
        _memory = memory;
    }

    private sealed class Exam
    {
        public RtkBridge? Bridge;
        public string Method = "";
        public double StartS, LastEndS = -1e9;
        public int Next;

        public void Drop(double t)
        {
            Bridge = null;
            LastEndS = t;
        }
    }

    /// <summary>The position is carried by the bridge now.</summary>
    public bool Active => _bridge.Active;
    /// <summary>How far off the bridged position may be by now (cm).</summary>
    public double ErrorCm => _bridge.ErrorCm;
    /// <summary>For tests.</summary>
    internal RtkBridge Bridge => _bridge;
    internal bool ExamRunning => _exam.Bridge != null;

    /// <summary>After a bridge that ran out, the position goes over to the receiver's as slowly as this (s); 0: not now.</summary>
    public double SlowTauS(int fixQuality) => _bridge.Now != RtkBridge.Phase.Expired ? 0
        : fixQuality == 5 ? RtkBridge.FloatBlendS : RtkBridge.OtherBlendS;

    /// <summary>What to tell the operator, once; null: nothing.</summary>
    public string? Notice { get; set; }

    /// <summary>Another local plane: the positions kept are in the old one. What was learnt stays.</summary>
    public void NewPlane()
    {
        _bridge.ResetPosition();
        _exam.Bridge = _tdcpExam.Bridge = null;
    }

    /// <summary>The IMU counts from a new zero (ImuWatch): what was learnt of the old one goes, the exams with it.</summary>
    public void SensorRestarted(double imuHeadingDeg)
    {
        _bridge.SensorRestarted(imuHeadingDeg);
        _exam.Bridge = _tdcpExam.Bridge = null;
    }

    /// <summary>One fix: the antenna's position in the local plane, carried on while the RTK fix is lost.</summary>
    /// <param name="speedMs">Along the way the tractor points, negative in reverse.</param>
    /// <param name="headingRad">The heading of the fix before.</param>
    /// <param name="gpsHeadingRad">The heading from the positions alone, of the fix before.</param>
    /// <param name="steerDeg">The wheels' angle; NaN without a steer module.</param>
    public void Apply(bool simulator, GpsData data, double speedMs, double headingRad, double gpsHeadingRad, double steerDeg,
        ref double easting, ref double northing)
    {
        var config = _store.SmartSteering;
        if (simulator || !config.RtkBridge)
        {
            if (_bridge.Now != RtkBridge.Phase.Idle) _bridge.Reset();
            _exam.Bridge = _tdcpExam.Bridge = null;
            return;
        }
        long now = Clock.Current.GetTimestamp();
        if (_start == 0) _start = now;
        double t = Clock.Current.ElapsedSeconds(_start, now);
        bool reverse = speedMs < 0, rtkGood = data.FixQuality == 4 && data.DifferentialAge <= FixSmoothing.OldCorrectionS;

        // the heading sensor: a dual antenna (needs no corrections), an IMU, or none
        string source = data.HasDualHeading ? "Dual" : data.ImuValid ? "IMU" : "";
        double sensorDeg = data.HasDualHeading ? data.CurrentPosition.Heading : data.ImuValid ? data.ImuHeading : double.NaN;
        string profile = _store.ActiveVehicleProfileName ?? "";
        if ((source != _source || profile != _profile) && !_bridge.Active)
        {
            _bridge.ResetLearning();   // what was learnt belongs to the other sensor
            if (profile != _profile) _bridge.ForgetVehicle();
            _exam.Bridge = _tdcpExam.Bridge = null;
            _source = source;
            _profile = profile;
        }
        if (rtkGood && !double.IsNaN(sensorDeg) && speedMs * 3.6 > 2) _bridge.Learn(t, gpsHeadingRad, sensorDeg);
        string method = source.Length > 0 ? "DR-" + source : double.IsNaN(steerDeg) ? "" : "DR-Steer";
        if (!_bridge.Active) _method = method;

        var tdcp = _memory.Tdcp;
        tdcp.SetPosition(data.CurrentPosition.Latitude, data.CurrentPosition.Longitude, data.CurrentPosition.Altitude);
        tdcp.Take(out double moveE, out double moveN, out bool moved, out bool waiting);
        var exams = _memory.Exams;
        // which method carries it: decided when it starts, kept while it runs
        if (!_bridge.Active) _usesTdcp = TdcpTrusted(method);
        string used = _usesTdcp ? TdcpMethod : _method;

        double wheelbase = _store.Vehicle.Wheelbase, ahead = _store.Vehicle.AntennaPivot;
        _bridge.UseExternal = _usesTdcp;
        _bridge.SetExternalStep(moveE, moveN, moved, waiting);
        _bridge.LearnedRateCmPerS = used.Length > 0 ? exams.RateCmPerS(used) : double.NaN;
        _bridge.AntennaAheadM = ahead;
        _bridge.MaxSeconds = config.BridgeMaxS;
        _bridge.MaxErrorCm = config.BridgeMaxCm;

        // outages played in the background, only while RTK is good; they never touch the position
        double rawE = easting, rawN = northing;
        bool mayExam = rtkGood && !_bridge.Active && !reverse;
        RunExam(_exam, method, method.Length > 0, false);
        RunExam(_tdcpExam, TdcpMethod, tdcp.Alive, true);

        bool wasActive = _bridge.Active;
        _bridge.Step(t, rtkGood, data.FixQuality, rawE, rawN, speedMs, headingRad, sensorDeg, steerDeg, wheelbase, out double e, out double n);
        if (double.IsFinite(e) && double.IsFinite(n))
        {
            easting = e;
            northing = n;
        }
        if (_bridge.Active && !_told && _bridge.Seconds >= TellAfterS)
        {
            _told = true;
            Notice = BridgingNotice;
        }
        if (!wasActive || _bridge.Active) return;
        _told = false;
        if (!rtkGood) Notice = EndedNotice;
        else if (used.Length > 0 && (!_usesTdcp || _bridge.ExternalShare >= MinTdcpShare) && _bridge.LastBridgeS >= BridgeExams.Checkpoints[0])
            exams.AddReal(used, _bridge.LastBridgeS, _bridge.LastErrorAtEndCm);   // a real outage is the best exam of all

        void RunExam(Exam x, string name, bool can, bool byTdcp)
        {
            if (!can)
            {
                x.Bridge = null;
                return;
            }
            if (x.Bridge != null && (!mayExam || name != x.Method))
            {
                x.Drop(t);   // a real outage or another sensor: this exam says nothing any more
                return;
            }
            if (x.Bridge == null)
            {
                if (!mayExam || speedMs * 3.6 < 2 || t - x.LastEndS < ExamIntervalS) return;
                // on a fix without a new epoch only from a known anchor (else the next fix starts it)
                if (byTdcp && !RtkBridge.CanStartTdcpExam(_bridge, waiting)) return;
                x.Bridge = new RtkBridge { BlendGnss = false, MaxSeconds = 1e9, MaxErrorCm = 1e9, UseExternal = byTdcp, AntennaAheadM = ahead };
                x.Bridge.CopyLearningFrom(_bridge);
                if (byTdcp) x.Bridge.SetExternalStep(moveE, moveN, moved, waiting);
                x.Bridge.Step(t, true, 4, rawE, rawN, speedMs, headingRad, sensorDeg, steerDeg, wheelbase, out _, out _);
                if (byTdcp && waiting) x.Bridge.CopyAnchorFrom(_bridge);
                x.Method = name;
                x.StartS = t;
                x.Next = 0;
                return;
            }
            if (byTdcp) x.Bridge.SetExternalStep(moveE, moveN, moved, waiting);
            x.Bridge.Step(t, false, 5, rawE, rawN, speedMs, headingRad, sensorDeg, steerDeg, wheelbase, out double se, out double sn);
            if (!x.Bridge.Active)
            {
                x.Drop(t);
                return;
            }
            if (t - x.StartS < BridgeExams.Checkpoints[x.Next]) return;
            if (byTdcp && x.Bridge.ExternalShare < MinTdcpShare)
            {
                x.Drop(t);   // mostly dead reckoning: no TDCP result
                return;
            }
            exams.Add(name, x.Next, Math.Sqrt((se - rawE) * (se - rawE) + (sn - rawN) * (sn - rawN)) * 100);
            if (++x.Next >= BridgeExams.Checkpoints.Length) x.Drop(t);
        }
    }

    // the raw data is alive, examined often enough, and better than dead reckoning
    private bool TdcpTrusted(string method)
    {
        var exams = _memory.Exams;
        if (!_memory.Tdcp.Alive || exams.Count(TdcpMethod) < BridgeExams.MinExams) return false;
        double own = exams.RateCmPerS(TdcpMethod), other = method.Length > 0 ? exams.RateCmPerS(method) : double.NaN;
        return !double.IsNaN(own) && (double.IsNaN(other) || own < other);
    }
}
