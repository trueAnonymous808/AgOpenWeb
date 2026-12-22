// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Storage;
using Microsoft.Extensions.Logging;
using static AgOpenWeb.Models.OperatorText;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// Watches the work and tells the operator what they cannot see; it changes nothing in the steering. The tractor check (a part
/// of the steering that looks wrong), another RTK base than the field was last worked with, and a curve or boundary being
/// recorded without a steady RTK fix.
/// <para><b>Threads.</b> The GPS cycle only queues its fix; the timer reads the queue on the host loop.</para>
/// </summary>
public sealed class WorkWatchService
{
    public static readonly TimeSpan Every = TimeSpan.FromMilliseconds(500);
    /// <summary>Corrections older than this: no telling which base the receiver goes by.</summary>
    public const double BaseFreshS = 60;
    private const int MaxQueued = 600;
    public const string BaseFileName = "RtkBase.txt";

    private readonly ConfigurationStore _store;
    private readonly IGpsPipelineService _pipeline;
    private readonly INtripClientService _ntrip;
    private readonly ILogger<WorkWatchService> _logger;
    private readonly IUiTimer _timer;
    private readonly ConcurrentQueue<SteerSample> _queue = new();
    private bool _running, _failed;

    private readonly TractorHealth _health = new();
    private readonly HealthMessages _messages = new();
    private readonly BaseWatch _base = new();
    private readonly WeakRecording _weak = new();
    private string? _profile;
    private (int, double, int) _sensor;
    private bool _moduleBefore, _rtkSeen;
    private double _checkedT = -1e9, _baseT = -1e9, _zeroSum, _zeroS, _zeroT = double.NaN, _play = double.NaN;

    /// <summary>Something to tell the operator (<see cref="OperatorText.Wire"/>).</summary>
    public event Action<string>? Told;
    /// <summary>A curve or a boundary is being recorded now (set by the wiring).</summary>
    public Func<bool>? Recording { get; set; }
    /// <summary>The open field's folder, null when none (set by the wiring).</summary>
    public Func<string?>? FieldFolder { get; set; }

    public WorkWatchService(ConfigurationStore store, IGpsPipelineService pipeline, INtripClientService ntrip, IUiTimerFactory timers, ILogger<WorkWatchService> logger)
    {
        _store = store;
        _pipeline = pipeline;
        _ntrip = ntrip;
        _logger = logger;
        _timer = timers.Create();
        _timer.Interval = Every;
        _timer.Tick += (_, _) => Drain();
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        _pipeline.CycleCompleted += OnCycle;
        _timer.Start();
    }

    public void Stop()
    {
        if (!_running) return;
        _running = false;
        _pipeline.CycleCompleted -= OnCycle;
        _timer.Stop();
    }

    private void OnCycle(GpsCycleResult result)
    {
        if (result.Steer is { } sample && _queue.Count < MaxQueued) _queue.Enqueue(sample);
    }

    /// <summary>The fixes since the last time (called by the timer).</summary>
    public void Drain()
    {
        while (_queue.TryDequeue(out var s))
        {
            if (_failed || s.Simulator) continue;   // the simulator has no parts to wear and no base
            try
            {
                Health(s);
                Recordings(s);
                if (s.T - _baseT >= 5 || s.T < _baseT)
                {
                    _baseT = s.T;
                    Base(s);
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                _logger.LogError(ex, "[WorkWatch] Stopped after an error");
            }
        }
    }

    private void Tell(OperatorText text)
    {
        _logger.LogInformation("[WorkWatch] {Text}", text.ToString());
        Told?.Invoke(text.Wire);
    }

    // ---- the tractor check ----

    private void Health(SteerSample s)
    {
        var smart = _store.SmartSteering;
        if (_profile != _store.ActiveVehicleProfileName)
        {
            _profile = _store.ActiveVehicleProfileName;
            _health.Reset();
            _zeroSum = _zeroS = 0;
            _play = double.NaN;
        }
        if (!double.IsNaN(s.PlayDeg)) _play = s.PlayDeg;
        var a = _store.AutoSteer;
        var sensor = (a.WasOffset, a.CountsPerDegree, a.Ackermann);
        if (sensor != _sensor)
        {
            _sensor = sensor;
            _health.SensorValuesChanged(s.T);
            _zeroSum = _zeroS = 0;
        }
        if (s.ModuleHere && !_moduleBefore) _health.Pause(s.T);
        _moduleBefore = s.ModuleHere;
        if (s.ModuleHere)
        {
            bool steering = s.Engaged && s.ModuleSteers && !s.FreeDrive;
            _health.Feed(s.T, s.WheelsDeg, s.SentDeg, steering, s.SpeedKmh / 3.6, s.Reverse, s.ImuHeadingDeg, s.OffsetDeg, _store.Vehicle.Wheelbase);
            KeepZeroOfTheDay(s, steering);
        }
        if (s.T - _checkedT < 10 && s.T >= _checkedT) return;
        _checkedT = s.T;
        if (!smart.TractorCheck)
        {
            if (smart.TractorChecks.Count > 0) smart.TractorChecks = Array.Empty<TractorCheckLine>();
            return;
        }
        var gear = new GearMemory();
        gear.Load(smart.Learnt.GearDelayS, smart.Learnt.GearRightDegS, smart.Learnt.GearLeftDegS);
        var items = _health.Items(s.OffsetDeg, ZeroHistory.WanderDeg(smart.ZeroHistory, a.CountsPerDegree), _play, gear);
        var lines = items.Select(i => new TractorCheckLine(i.State, Name(i.Check).Wire, Detail(i).Wire, i.State >= HealthState.Attention ? Advice(i).Wire : "")).ToArray();
        if (!lines.SequenceEqual(smart.TractorChecks)) smart.TractorChecks = lines;
        if (_messages.Next(s.T, DateTime.Now, items) is { } tell) Tell(OperatorText.Say("Tractor check:").Then(Advice(tell)));
    }

    // where the sensor stands straight ahead, averaged over ten minutes of steering, kept for the day (in the module's counts)
    private void KeepZeroOfTheDay(SteerSample s, bool steering)
    {
        double dt = s.T - _zeroT;
        _zeroT = s.T;
        double cpd = _store.AutoSteer.CountsPerDegree;
        if (!steering || double.IsNaN(s.OffsetDeg) || !(dt > 0 && dt <= 1) || cpd <= 0) return;
        _zeroSum += s.OffsetDeg * dt;
        _zeroS += dt;
        if (_zeroS < 600) return;
        double reading = AutoTune.WasZeroMath.Unack(-_zeroSum / _zeroS, _store.AutoSteer.Ackermann);
        _zeroSum = _zeroS = 0;
        _store.SmartSteering.ZeroHistory = ZeroHistory.With(_store.SmartSteering.ZeroHistory, DateTime.Now, (int)Math.Round(reading * cpd) - _store.AutoSteer.WasOffset);
    }

    private static OperatorText Name(HealthCheck c) => c switch
    {
        HealthCheck.SensorRange => OperatorText.Say("Range of the sensor"),
        HealthCheck.SensorZero => OperatorText.Say("Steer angle sensor zero"),
        HealthCheck.ZeroWander => OperatorText.Say("Zero from day to day"),
        HealthCheck.SensorSignal => OperatorText.Say("Jumps in the sensor's signal"),
        HealthCheck.SensorAgrees => OperatorText.Say("Sensor against the IMU"),
        HealthCheck.MotorFollows => OperatorText.Say("Motor did not follow"),
        HealthCheck.MotorSpeed => OperatorText.Say("Turning speed"),
        _ => OperatorText.Say("Play"),
    };

    private static OperatorText Detail(HealthItem i)
    {
        static string Deg(double v, int digits = 0) => double.IsNaN(v) ? "—" : AutoTune.TuneTexts.F(v, digits) + "°";
        if (i.State == HealthState.Learning) return OperatorText.Say("Learning...");
        return i.Check switch
        {
            HealthCheck.SensorRange when double.IsNaN(i.A) && double.IsNaN(i.B) => OperatorText.Say("not reached"),
            HealthCheck.SensorRange => OperatorText.Say("left {left}, right {right}", Words("left", Deg(i.A)), Words("right", Deg(i.B))),
            HealthCheck.SensorZero or HealthCheck.ZeroWander or HealthCheck.Play => OperatorText.Say("{value}", Words("value", Deg(i.A, 1))),
            HealthCheck.MotorSpeed => OperatorText.Say("left {left}, right {right}", Words("left", Deg(i.A) + "/s"), Words("right", Deg(i.B) + "/s")),
            _ => OperatorText.Say("{value}", Words("value", AutoTune.TuneTexts.F(i.A, 0) + " ×")),
        };
    }

    private static OperatorText Advice(HealthItem i) => i.Check switch
    {
        HealthCheck.SensorRange => OperatorText.Say("Turn the steer angle sensor on its shaft: straight ahead should be the middle of its range"),
        HealthCheck.SensorZero => OperatorText.Say("Set the steer angle sensor's zero again (Smart WAS)"),
        HealthCheck.ZeroWander => OperatorText.Say("The sensor's zero moves from day to day: the sensor or its arm may be loose"),
        HealthCheck.SensorSignal => OperatorText.Say("The steer angle signal jumps: check the plug, the cable and the sensor"),
        HealthCheck.SensorAgrees => OperatorText.Say("The tractor turns otherwise than the steer angle sensor says: check the sensor's arm"),
        HealthCheck.MotorFollows => OperatorText.Say("The motor does not turn the wheels: check its coupling, its power and the steering oil"),
        HealthCheck.MotorSpeed when i.A > 0 && i.B > 0 && Math.Max(i.A, i.B) / Math.Min(i.A, i.B) > TractorHealth.OneSided
            => OperatorText.Say("The wheels turn much slower one way: check the hydraulics and the motor"),
        HealthCheck.MotorSpeed => OperatorText.Say("The steering answers slowly: check the hydraulics or the motor"),
        _ => OperatorText.Say("Much play: check the steering joints and the steer angle sensor's mounting"),
    };

    // ---- recording without RTK ----

    // who works without RTK hears nothing: only once a fix was seen, or while corrections are asked for
    private void Recordings(SteerSample s)
    {
        _rtkSeen |= s.RtkFixed;
        bool weak = !s.GoodData && (_rtkSeen || _ntrip.IsActive);
        if (_weak.Step(s.T, Recording?.Invoke() ?? false, weak))
            Tell(OperatorText.Say("No steady RTK fix: the part recorded now can be far off. Pause the recording and stop until the fix is back."));
    }

    // ---- the RTK base ----

    private void Base(SteerSample s)
    {
        if (!_store.SmartSteering.BaseWatch || !_ntrip.IsActive) return;
        var stream = _ntrip.GetRtcmStreamSnapshot();
        if (double.IsNaN(stream.BaseLatitude) || !stream.Types.Any(t => t.Type is 1005 or 1006 && t.SecondsSinceLast < BaseFreshS)) return;
        string? folder = FieldFolder?.Invoke();
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = null;
        string path = folder == null ? "" : Path.Combine(folder, BaseFileName);
        var r = _base.Report(stream.BaseLatitude, stream.BaseLongitude, s.RtkFixed, folder!, () => File.Exists(path) ? File.ReadAllText(path).Trim() : null!);
        if (r == BaseWatch.Result.Nothing) return;
        try
        {
            AtomicJsonFile.WriteAtomic(path, _base.Line);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[WorkWatch] The field's RTK base was not saved");
        }
        if (r == BaseWatch.Result.Changed)
            Tell(OperatorText.Say("This field was last worked with another RTK base. Check the line against the worked rows and move it over if needed."));
    }
}
