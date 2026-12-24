// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>
/// Which way the front is at the start, with a single antenna: known from where the tractor was left (<see cref="ForwardMemory"/>),
/// and if it was moved meanwhile, whether the first move is forwards or backwards by the jolt the IMU feels
/// (<see cref="StartDirection"/>). Knowing neither, the first move is forwards, as before; "Reset Direction" always asks for that.
/// <para><b>Thread.</b> The GPS cycle's worker, as part of its pose step.</para>
/// </summary>
internal sealed class ForwardMemoryStep
{
    /// <summary>How far the tractor may seem from where it was left: until RTK is fixed the position may be metres off.</summary>
    public const double RadiusM = 10;
    /// <summary>So long is waited for the module's own time, which comes just before each fix.</summary>
    public const double WaitForModuleS = 0.3;

    private readonly ConfigurationStore _store;
    private readonly SteerMemory _memory;
    private readonly IGpsHeadingFusionService _fusion;
    private readonly StartDirection _start = new();
    private ForwardMemory? _loaded;
    private long _clockStart;
    private double _firstTryT = double.NaN, _notedT = -1e9;
    private bool _moved;

    public ForwardMemoryStep(ConfigurationStore store, SteerMemory memory, IGpsHeadingFusionService fusion)
    {
        _store = store;
        _memory = memory;
        _fusion = fusion;
    }

    internal StartDirection Start => _start;

    private double Now()
    {
        long now = Clock.Current.GetTimestamp();
        if (_clockStart == 0) _clockStart = now;
        return Clock.Current.ElapsedSeconds(_clockStart, now);
    }

    private static double UtcNowS() => (Clock.Current.UtcNow - DateTime.UnixEpoch).TotalSeconds;

    /// <summary>One fix, before its heading is worked out.</summary>
    public void Before(bool simulator, GpsData data, double speedMs, double easting, double northing)
    {
        // (null until the profile's memory is read: then the tractor may still be where it was left)
        if (simulator || _memory.Forward is not { } memory) return;
        double t = Now();
        if (!ReferenceEquals(memory, _loaded))
        {
            _loaded = memory;
            var a = memory.Axis;
            _start.Load(a.X, a.Y, a.Z, a.Weight);
            _moved = false;
        }
        bool acc = data.ImuValid && data.ImuSummaryAgeS < ImuSummary.FreshS;
        _start.Feed(t, Math.Abs(speedMs) * 3.6, acc ? data.ImuAccX : double.NaN, acc ? data.ImuAccY : double.NaN, acc ? data.ImuAccZ : double.NaN,
            _fusion.IsHeadingKnown, _fusion.IsReverse);
        if (_store.Connections.IsDualGps || _fusion.IsHeadingKnown) return;
        _fusion.SetFirstMove(_start.FirstMove(t));
        if (_fusion.WasResetByHand || data.FixQuality <= 0 || memory.Left is not { } left) return;
        if (double.IsNaN(_firstTryT)) _firstTryT = t;
        if (double.IsNaN(data.ImuSummaryAgeS) && t - _firstTryT < WaitForModuleS) return;

        double heading = ForwardCarry.HeadingDeg(left.HeadingDeg, left.ImuDeg, left.ModuleMs, left.SavedUtcS,
            data.ImuValid ? data.ImuHeading : double.NaN, data.ModuleUptimeMs, UtcNowS());
        if (double.IsNaN(heading))
        {
            // the module was off meanwhile: only where the tractor was left
            if (!(Apart(left, data.CurrentPosition) <= RadiusM)) return;
            heading = left.HeadingDeg;
        }
        _fusion.RestoreHeading(heading, data.ImuValid ? data.ImuHeading : double.NaN, easting, northing);
    }

    /// <summary>One fix, its heading known: noted where it stands, to be kept when it stops.</summary>
    public void After(bool simulator, GpsData data, double headingDeg)
    {
        if (simulator || _loaded is not { } memory || _store.Connections.IsDualGps || !_fusion.IsHeadingKnown || data.FixQuality <= 0) return;
        double t = Now();
        bool stands = Math.Abs(data.CurrentPosition.Speed) * 3.6 <= 0.5;
        if (!stands) _moved = true;
        // (nothing new while it stands; moving, once a second, for a program closed on the way)
        if (!_moved || t - _notedT < (stands ? 0 : 1)) return;
        _notedT = t;
        if (stands) _moved = false;
        var here = data.CurrentPosition;
        memory.Note(new LeftAt(Math.Round(headingDeg, 2), here.Latitude, here.Longitude, data.ImuValid ? data.ImuHeading : -1, data.ModuleUptimeMs, Math.Round(UtcNowS())),
            new ImuAxis(_start.SumX, _start.SumY, _start.SumZ, _start.Weight), stands);
    }

    private static double Apart(LeftAt a, Position b)
    {
        const double metres = 111_320;
        double n = (b.Latitude - a.Latitude) * metres, e = (b.Longitude - a.Longitude) * metres * Math.Cos(a.Latitude * Math.PI / 180);
        return Math.Sqrt(e * e + n * n);
    }
}
