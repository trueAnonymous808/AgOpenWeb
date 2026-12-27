// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Base;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Geometry;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Pipeline;

/// <summary>
/// The GPS cycle's rules that stop AutoSteer or tell the machine to, with what each keeps from
/// one fix to the next: out of bounds (#494, PGN 239's geoStop), the steering speed limits
/// (#106) and the RTK fix alarm (#106). One of the cycle's steps (Plans/
/// Completed/MAINVIEWMODEL_REFACTOR_PLAN.md item 8); its state is its own.
///
/// <para><b>Thread.</b> The GPS cycle's worker only. <see cref="NowMs"/> is set by tests before
/// the cycle runs.</para>
///
/// <para><b>Reads from the cycle:</b> the pivot, the boundary and turn line, U-turns on, a turn
/// under way, the speed and the fix quality, as arguments.</para>
/// </summary>
internal sealed class AutoSteerRules
{
    private readonly ConfigurationStore _configStore;
    private readonly IAudioService _audioService;

    public AutoSteerRules(ConfigurationStore configStore, IAudioService audioService)
    {
        _configStore = configStore;
        _audioService = audioService;
    }

    private readonly PolygonIndexCache _turnLineIndex = new(); // the out-of-bounds test's turn area

    // Out of bounds (#494): the pivot outside the field. Kept between cycles: during a U-turn
    // outside the turn area it holds its last value, as AgOpenGPS's mc.isOutOfBounds does.
    private bool _isOutOfBounds;

    // ── RTK quality tracking ────────────────────────────────────────────
    private int _previousFixQuality;

    /// <summary>Out of bounds as last worked out (<see cref="UpdateOutOfBounds"/>), for PGN 239 and the snapshot.</summary>
    public bool IsOutOfBounds => _isOutOfBounds;

    /// <summary>Work out out of bounds for this fix (<see cref="OutOfBounds"/>) and keep it.</summary>
    public bool UpdateOutOfBounds(Boundary? boundary, List<Vec3>? turnLine, bool youTurnArea, bool turnUnderWay,
        double easting, double northing) =>
        _isOutOfBounds = OutOfBounds(boundary, turnLine, youTurnArea, turnUnderWay, easting, northing);

    /// <summary>Not steering on a receiver this fix: the below-minimum-speed wait starts again.</summary>
    public void NotSteering() => _belowMinSteerSpeedSinceMs = null;

    /// <summary>
    /// Is the pivot out of bounds (#494)? AgOpenGPS mc.isOutOfBounds (CFence.IsPointInsideFenceArea):
    /// outside the outer boundary or inside any inner one, drive-through or not (an inner boundary
    /// is an obstacle: a creek, a wet hole, a pylon); no boundary, never. With automatic U-turns on,
    /// inside the turn area (the turn line: the fence moved in by the U-turn distance) is in bounds, and outside it the test is made only
    /// when no turn is under way: a turn reaching past the turn line keeps the last answer.
    /// Inside an inner boundary is out of bounds whatever U-turns are doing (#611): AgOpenGPS
    /// counts it as turn area with U-turns on (IsPointInsideTurnArea != -1), so a tractor in a
    /// ditch sent no geoStop there; an inner boundary is never driven through.
    /// </summary>
    private bool OutOfBounds(Boundary? boundary, List<Vec3>? turnLine, bool youTurnArea, bool turnUnderWay,
        double easting, double northing)
    {
        if (boundary?.OuterBoundary is not { IsValid: true }) return false;
        foreach (var inner in boundary.InnerBoundaries)
            if (inner.IsPointInside(easting, northing)) return true;
        if (youTurnArea)
        {
            if (_turnLineIndex.Contains(turnLine!, easting, northing)) return false;
            if (turnUnderWay) return _isOutOfBounds;
        }
        return !boundary.OuterBoundary.IsPointInside(easting, northing);
    }

    // ── Leaving the field while coming onto a line ──────────────────────
    private const double LeavingS = 4, LeavingLeastM = 6, LeavingAtStopS = 1.5, LeavingAtStopLeastM = 3, OffLineM = 1, OffLineAtStopM = 0.25, AtStop = 0.85, LeavingClearS = 3;
    private bool _leavingTold;
    private double _leavingClearT;

    /// <summary>
    /// AutoSteer is swinging the tractor onto a line that is more than a metre away and there is no room for it: with the
    /// wheels as they stand and as they are asked, the tractor crosses the boundary or drives into an obstacle in 4 s. Said once,
    /// with the alarm; again after 3 s without the danger. AutoSteer stays on, as in AgOpenGPS (switching it off would let the
    /// tractor drive straight out). With the wheels all but at their stop it is said from 25 cm off: a contour's or a route's
    /// corner tighter than the tractor turns (a metre off, it was over the fence already); only 1.5 s ahead then, it straightens out after. Close to the line the end of the pass is the U-turn's to tell, and one being driven checks itself.
    /// Along a contour or a route (<paramref name="way"/>: its line) the tractor is driven along it ahead of time, as fast as its
    /// wheels turn: told at the stop only, in a corner at 14 km/h, it was 7 to 12 m out of the field before anybody could take over.
    /// </summary>
    public string? LeavingField(Boundary? boundary, SteerSample s, double wheelbaseM, IReadOnlyList<Vec3>? line = null, double rateDegS = 15)
    {
        bool atStop = Math.Min(Math.Abs(s.WheelsDeg), Math.Abs(s.SentDeg)) > AtStop * Math.Abs(_configStore.Vehicle.MaxSteerAngle);
        double off = Math.Abs(s.OffLineM), v = s.SpeedKmh / 3.6;
        if (s.T - _aheadT is < 0 or >= AheadEveryS)
        {
            _aheadT = s.T;
            _runsWide = line is { Count: > 4 } && s.Engaged && !s.InUTurn && !s.Reverse && !s.FreeDrive && s.SpeedKmh > 1 && !double.IsNaN(off)
                && boundary?.OuterBoundary is { IsValid: true } && !Outside(boundary, s.Easting, s.Northing)
                && RunsWide(boundary, line, s, wheelbaseM, _configStore.Vehicle.MaxSteerAngle, rateDegS);
        }
        double way = off > OffLineM ? Math.Max(LeavingLeastM, LeavingS * v) : Math.Max(LeavingAtStopLeastM, LeavingAtStopS * v);
        bool leaving = s.Engaged && !s.InUTurn && !s.Reverse && !s.FreeDrive && s.SpeedKmh > 1
            && off > (atStop ? OffLineAtStopM : OffLineM)
            && boundary?.OuterBoundary is { IsValid: true }
            && !Outside(boundary, s.Easting, s.Northing)
            && RunsOut(boundary, s, s.WheelsDeg, wheelbaseM, way) && RunsOut(boundary, s, s.SentDeg, wheelbaseM, way);
        if (!leaving && !_runsWide)
        {
            if (_leavingTold && s.T - _leavingClearT > LeavingClearS) _leavingTold = false;
            return null;
        }
        _leavingClearT = s.T;
        if (_leavingTold) return null;
        _leavingTold = true;
        _audioService.Play(SoundEffect.BoundaryAlarm);
        return OperatorText.Say("No room to come onto the line here: the tractor is about to leave the field. Take over.").Wire;
    }

    // ── Steering on outside the field ───────────────────────────────────
    private const double OutLeastM = 30, OutAgainS = 10;
    private double _outM = double.NaN, _outT, _outToldT = double.NaN;   // driven since the boundary; NaN: not come from inside

    /// <summary>
    /// AutoSteer has taken the tractor out of the field and steers on: nobody took over at the end of the last pass (a simulated
    /// tractor went 3.7 km on with one message at the boundary). Said with the alarm 30 m out; with automatic U-turns on again
    /// every 10 s, until the operator takes over or it is back in the field. AutoSteer stays on, as in AgOpenGPS.
    /// </summary>
    public string? SteeringOutside(Boundary? boundary, SteerSample s, bool uTurnsOn)
    {
        double dt = s.T - _outT;
        _outT = s.T;
        if (!s.Engaged || s.FreeDrive || boundary?.OuterBoundary is not { IsValid: true }) { _outM = _outToldT = double.NaN; return null; }
        if (boundary.OuterBoundary.IsPointInside(s.Easting, s.Northing)) { _outM = 0; _outToldT = double.NaN; return null; }
        if (s.InUTurn || s.Reverse || s.SpeedKmh < 1) return null;
        if (dt is > 0 and < 2) _outM += s.SpeedKmh / 3.6 * dt;
        if (!(_outM > OutLeastM) || (!double.IsNaN(_outToldT) && (!uTurnsOn || s.T - _outToldT < OutAgainS))) return null;
        _outToldT = s.T;
        _audioService.Play(SoundEffect.BoundaryAlarm);
        return OperatorText.Say("The tractor has left the field and AutoSteer is still steering. Take over.").Wire;
    }

    private static bool Outside(Boundary boundary, double easting, double northing)
    {
        if (!boundary.OuterBoundary!.IsPointInside(easting, northing)) return true;
        foreach (var inner in boundary.InnerBoundaries)
            if (!inner.IsDriveThrough && inner.IsPointInside(easting, northing)) return true;
        return false;
    }

    private const double AheadEveryS = 0.3, AheadS = 5, AheadStepS = 0.1, OutM = 1;
    private double _aheadT = double.NegativeInfinity;
    private bool _runsWide;

    // Driven along the line for the next seconds, the wheels no faster and no further than they go: more than a metre's way outside?
    private static bool RunsWide(Boundary boundary, IReadOnlyList<Vec3> line, SteerSample s, double wheelbaseM, double maxDeg, double rateDegS)
    {
        const double R = Math.PI / 180;
        double Sq(int i, double e, double n) => (line[i].Easting - e) * (line[i].Easting - e) + (line[i].Northing - n) * (line[i].Northing - n);
        double e = s.Easting, n = s.Northing, h = s.HeadingRad, wheels = double.IsNaN(s.WheelsDeg) ? 0 : s.WheelsDeg, v = s.SpeedKmh / 3.6;
        int at = 0;
        for (int i = 1; i < line.Count; i++) if (Sq(i, e, n) < Sq(at, e, n)) at = i;
        int j = Math.Min(at + 1, line.Count - 1), k = Math.Max(at - 1, 0);
        int step = (line[j].Easting - line[k].Easting) * Math.Sin(h) + (line[j].Northing - line[k].Northing) * Math.Cos(h) < 0 ? -1 : 1;
        double ahead = Math.Max(3, 1.2 * v), outside = 0;
        for (double t = 0; t < AheadS; t += AheadStepS)
        {
            while (at + step >= 0 && at + step < line.Count && Sq(at + step, e, n) <= Sq(at, e, n)) at += step;
            int goal = at;
            double to = 0;
            for (; to < ahead && goal + step >= 0 && goal + step < line.Count; goal += step) to += Math.Sqrt(Sq(goal, line[goal + step].Easting, line[goal + step].Northing));
            if (to < ahead / 2) return false;   // the end of the line is told apart
            double away = Math.Sqrt(Sq(goal, e, n));
            double side = Math.Atan2(line[goal].Easting - e, line[goal].Northing - n) - h;
            double want = Math.Atan(2 * wheelbaseM * Math.Sin(side) / Math.Max(1, away)) / R;
            wheels = Math.Clamp(wheels + Math.Clamp(want - wheels, -rateDegS * AheadStepS, rateDegS * AheadStepS), -maxDeg, maxDeg);
            h += v * Math.Tan(wheels * R) / Math.Max(1, wheelbaseM) * AheadStepS;
            e += v * Math.Sin(h) * AheadStepS;
            n += v * Math.Cos(h) * AheadStepS;
            if (Outside(boundary, e, n)) { outside += v * AheadStepS; if (outside > OutM) return true; }
        }
        return false;
    }

    // Driven on with the wheels held at this angle.
    private static bool RunsOut(Boundary boundary, SteerSample s, double wheelsDeg, double wheelbaseM, double way)
    {
        double perM = double.IsNaN(wheelsDeg) ? 0 : Math.Tan(wheelsDeg * Math.PI / 180) / Math.Max(1, wheelbaseM);
        double e = s.Easting, n = s.Northing, h = s.HeadingRad;
        for (double d = 1; d <= way; d++)
        {
            h += perM;
            e += Math.Sin(h);
            n += Math.Cos(h);
            if (Outside(boundary, e, n)) return true;
        }
        return false;
    }

    // Monotonic ms clock; tests substitute it to step past the below-min-speed grace period.
    public Func<long> NowMs { get; set; } = () => Environment.TickCount64;
    private long? _belowMinSteerSpeedSinceMs;
    private const long BelowMinSteerSpeedGraceMs = 8000; // AgOpenGPS: 80 frames at 10 Hz

    /// <summary>
    /// AgOpenGPS steering speed limits: above Max steer speed disengages at once; below Min
    /// steer speed for ~8 s disengages (so you can engage from a standstill and pull away).
    /// A limit of 0 is off. Returns the disengage reason, or null. The panel settings used to
    /// be read by nothing (#106).
    /// </summary>
    public string? CheckSteerSpeedLimits(double speedKmh)
    {
        var a = _configStore.AutoSteer;
        if (a.MaxSteerSpeed > 0 && speedKmh > a.MaxSteerSpeed)
        {
            _belowMinSteerSpeedSinceMs = null;
            return $"AutoSteer disengaged - above maximum steering speed ({FormatSpeed(a.MaxSteerSpeed)})";
        }
        if (a.MinSteerSpeed > 0 && speedKmh < a.MinSteerSpeed)
        {
            long now = NowMs();
            _belowMinSteerSpeedSinceMs ??= now;
            if (now - _belowMinSteerSpeedSinceMs.Value >= BelowMinSteerSpeedGraceMs)
            {
                _belowMinSteerSpeedSinceMs = null;
                return $"AutoSteer disengaged - below minimum steering speed ({FormatSpeed(a.MinSteerSpeed)})";
            }
            return null;
        }
        _belowMinSteerSpeedSinceMs = null;
        return null;
    }

    private string FormatSpeed(double kmh) =>
        _configStore.IsMetric ? $"{kmh:0.#} km/h" : $"{kmh * 0.621371:0.#} mph";

    /// <summary>
    /// RTK fix alarm, as AgOpenGPS (isRTK_AlarmOn / isRTK_KillAutosteer): only when the
    /// "RTK lost alarm" setting is on; "lost" means leaving RTK fixed (quality 4) — float
    /// counts as lost. Returns true on the lost edge when "Alarm stops AutoSteer" is set, so
    /// the caller disengages. Both settings used to be ignored (#106): the sound played
    /// regardless and autosteer never stopped.
    /// </summary>
    public bool CheckRtkQualityChange(int fixQuality)
    {
        if (fixQuality == _previousFixQuality) return false;
        bool wasRtk = _previousFixQuality == 4;
        bool isRtk = fixQuality == 4;
        _previousFixQuality = fixQuality;

        var con = _configStore.Connections;
        if (!con.RtkLostAlarm) return false;

        if (wasRtk && !isRtk)
        {
            _audioService.Play(SoundEffect.RtkLost);
            return con.RtkLostAction != 0; // web toggle "Alarm stops AutoSteer" (1 = pause AutoSteer)
        }
        if (!wasRtk && isRtk)
            _audioService.Play(SoundEffect.RtkRecovered);
        return false;
    }

}
