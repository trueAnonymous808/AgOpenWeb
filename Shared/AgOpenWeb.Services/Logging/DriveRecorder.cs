// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Channels;
using System.Threading.Tasks;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Interfaces;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Logging;

/// <summary>
/// The drive recorder: every fix while moving, into a file per session (Recordings beside Fields), in AgOpenGPS's own columns,
/// so either program's replay reads it. It stays on this device. The oldest files go when the folder holds more than the limit.
/// <para><b>Threads.</b> The GPS cycle only puts its fix in the queue; one background task writes, so a slow or a full disc
/// never holds up the steering. A file that cannot be written is given up and a new one is tried a minute later.</para>
/// </summary>
public sealed class DriveRecorder : IDisposable
{
    public const long MaxFolderBytes = 200L * 1024 * 1024;
    public const double MovingKmh = 0.5, RetryS = 60, FlushS = 5;
    /// <summary>About four hours at 10 Hz: a program left on for days does not write one endless file.</summary>
    public const int MaxLines = 150_000;

    public const string Header = "t;east;north;fix;age;kmh;reverse;gpsHeading;imuHeading;imuRoll;dualHeading;wheel;aim;sent;offLineCm;steering;method;wheelbase;imuYawRate"
        + ";routeOffCm;routeIndex;routeWork;routeToChangeM;toolEast;toolNorth;sections;smoothCm;smoothEastCm;smoothNorthCm;good;held;height;imuPitch;motorPwm";   // height: above the first fix written (m), not above the sea: that would say where it is

    private readonly ConfigurationStore _store;
    private readonly IGpsPipelineService _pipeline;
    private readonly ILogger<DriveRecorder> _logger;
    private readonly Channel<(double T, string Line)> _queue = Channel.CreateBounded<(double, string)>(
        new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private Task? _writing;

    public DriveRecorder(ConfigurationStore store, IGpsPipelineService pipeline, ILogger<DriveRecorder> logger)
    {
        _store = store;
        _pipeline = pipeline;
        _logger = logger;
    }

    public string Folder { get; init; } = Path.Combine(AppDataRoot.Documents, "Recordings");

    public void Start()
    {
        if (_writing != null) return;
        _pipeline.CycleCompleted += OnCycle;
        _writing = Task.Run(WriteAsync);
    }

    /// <summary>Ends the recording; what is queued is written first.</summary>
    public void Dispose()
    {
        _pipeline.CycleCompleted -= OnCycle;
        _queue.Writer.TryComplete();
        _writing?.Wait(TimeSpan.FromSeconds(2));   // (a disc that hangs does not hold up the exit)
    }

    // the GPS cycle's thread
    private void OnCycle(GpsCycleResult result)
    {
        if (result.Steer is not { Simulator: false } s || s.SpeedKmh < MovingKmh) return;
        if (double.IsNaN(_firstAltitude)) _firstAltitude = result.Altitude;
        _queue.Writer.TryWrite((s.T, Line(result, s, _store, result.Altitude - _firstAltitude)));
    }

    private double _firstAltitude = double.NaN;

    public static string Line(GpsCycleResult r, SteerSample s, ConfigurationStore store, double heightM)
    {
        var c = CultureInfo.InvariantCulture;
        string F(double v, string f) => double.IsFinite(v) ? v.ToString(f, c) : "";
        static double Deg(double rad) => rad * 180 / Math.PI;
        var smart = store.SmartSteering;
        string method = store.Guidance.IsStanley ? "Stanley" : smart.Method switch
        {
            SteerMethod.Mpc => "MPC",
            SteerMethod.Lqr => "LQR",
            SteerMethod.Hybrid => "Hybrid",
            SteerMethod.Ilqr => "iLQR",
            SteerMethod.Auto => "Automatic",
            _ => smart.AdaptiveLookAhead ? "Adaptive PP" : "Pure pursuit",
        };
        bool guided = r.Guidance?.HasGuidance ?? false;
        return string.Join(";", F(s.T, "0.000"), F(s.Easting, "0.000"), F(s.Northing, "0.000"), r.FixQuality.ToString(c), F(r.DifferentialAge, "0.0"),
            F(s.SpeedKmh, "0.00"), s.Reverse ? "1" : "0", F(Deg(double.IsNaN(s.GpsHeadingRad) ? s.HeadingRad : s.GpsHeadingRad), "0.000"),
            F(s.ImuHeadingDeg, "0.00"), F(s.RollDeg, "0.00"), "", F(s.WheelsDeg, "0.00"), guided ? F(r.Guidance!.SteerAngle, "0.00") : "",
            F(s.SentDeg, "0.00"), guided ? F(s.OffLineM * 100, "0.0") : "", s.Engaged ? "1" : "0", method, F(store.Vehicle.Wheelbase, "0.00"), "",
            "", "", "", "", F(r.ToolEasting, "0.000"), F(r.ToolNorthing, "0.000"), "", "", "", "", s.GoodData ? "1" : "0", "", F(heightM, "0.000"), F(s.PitchDeg, "0.00"), F(s.MotorPwm, "0"));
    }

    private async Task WriteAsync()
    {
        StreamWriter? file = null;
        int lines = 0;
        double flushedT = double.NaN, retryT = double.NegativeInfinity;
        await foreach (var (t, line) in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            if (t < retryT && retryT - t <= RetryS) continue;
            try
            {
                if (file != null && lines >= MaxLines)
                {
                    file.Dispose();
                    file = null;
                }
                if (file == null)
                {
                    Directory.CreateDirectory(Folder);
                    TrimFolder(Folder, MaxFolderBytes);
                    file = new StreamWriter(FreeName(Folder), false);
                    file.WriteLine(Header);
                    lines = 0;
                    flushedT = t;
                }
                file.WriteLine(line);
                lines++;
                // to the disc every few seconds: a tablet switched off loses only those
                if (t - flushedT > FlushS || t < flushedT)
                {
                    file.Flush();
                    flushedT = t;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "[DriveRecorder] The recording stopped, tried again in a minute");
                Close(ref file);
                retryT = t + RetryS;
            }
        }
        Close(ref file);
    }

    private static void Close(ref StreamWriter? file)
    {
        // (closing writes what is left: on a full disc that fails again)
        try { file?.Dispose(); } catch (IOException) { }
        file = null;
    }

    private static string FreeName(string folder)
    {
        string name = Path.Combine(folder, DateTime.Now.ToString("yyyy-MM-dd_HHmmss", CultureInfo.InvariantCulture));
        string path = name + ".csv";
        for (int n = 2; File.Exists(path); n++) path = $"{name}_{n.ToString(CultureInfo.InvariantCulture)}.csv";
        return path;
    }

    /// <summary>The oldest recordings go while the folder is over its limit.</summary>
    public static void TrimFolder(string folder, long maxBytes)
    {
        var files = new DirectoryInfo(folder).GetFiles("*.csv").OrderBy(f => f.LastWriteTimeUtc).ToList();
        long total = files.Sum(f => f.Length);
        foreach (var f in files)
        {
            if (total <= maxBytes) break;
            total -= f.Length;
            try { f.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
