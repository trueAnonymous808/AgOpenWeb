// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.SmartSteering;

public partial class RoughFieldWorkTests
{
    internal enum Fault
    {
        ImuFrozen, ImuLost, ImuHeadingJumps, ImuGarbageOnce, RollSpikeOnce, RollStuck,
        GpsJumpOnce, GpsWrongFix, GpsFloat, GpsSingle, GpsInvalid, GpsSilent, GpsNowhereOnce,
        SpeedZeroOnce, SpeedWildOnce, SensorFrozen, SensorGone, SensorSpikeOnce, ModuleSilent,
    }

    /// <summary>
    /// What goes wrong with the boxes while the tractor holds its line, one thing at a time, and what came of it on the ground:
    /// how far it left the line, the largest step of the angle sent, whether AutoSteer went off and what it said.
    /// </summary>
    internal sealed class Faults
    {
        public sealed record Outcome(Fault What, double T, double Before, double Most, double Step, string? Off, double BackS);

        public readonly List<Outcome> Seen = new();
        private readonly Random _own;
        private readonly Fault[] _order;
        private int _next;
        private double _from = -99, _to = -99, _judged = -99, _most, _step, _last, _before, _back, _side, _heldHeading, _heldRoll, _heldReading;
        private Position _heldPlace = new();
        private bool _on, _judging, _once;
        private string? _off;
        private Fault _what;

        public Faults(int seed, params Fault[] which)
        {
            _own = new Random(seed * 31 + 5);
            _order = (which.Length > 0 ? which : Enum.GetValues<Fault>()).OrderBy(_ => _own.Next()).ToArray();
        }

        public bool Now(double t) => _on && t < _to;
        public bool Silent(double t) => Now(t) && _what == Fault.GpsSilent;
        public bool ModuleSilent(double t) => Now(t) && _what == Fault.ModuleSilent;

        /// <summary>The next one, on a quiet straight or bend of the pass; and the angle and place after the last one.</summary>
        public void Step(double t, bool engaged, bool turning, double quiet, double off, double sent, string? reason)
        {
            if (_judging)
            {
                if (reason != null && _off == null) _off = reason;
                if (engaged && !turning && _off == null && !(Now(t) && _what == Fault.GpsNowhereOnce))
                {
                    _most = Math.Max(_most, Math.Abs(off));
                    _step = Math.Max(_step, Math.Abs(sent - _last));
                    if (Math.Abs(off) > 0.12) _back = t;
                }
                if (!engaged && _off == null) { _judging = _on = false; _judged = t; }   // the operator took over: nothing to be said of it
                else if (t > _to + 25 || (_off != null && t > _to) || (turning && t > _to))
                {
                    Seen.Add(new Outcome(_what, _from, _before, _most, _step, _off, Math.Max(0, _back - _to)));
                    _judging = _on = false; _judged = t;
                }
            }
            else if (engaged && !turning && quiet > 25 && t - _judged > 15 && Math.Abs(off) < 0.12)
            {
                _what = _order[_next++ % _order.Length];
                _from = t; _on = _judging = true; _once = false; _off = null; _most = _step = _back = 0; _before = Math.Abs(off);
                _side = _own.Next(2) == 0 ? 1 : -1;
                _heldHeading = double.NaN; _heldReading = double.NaN;
                _to = t + _what switch
                {
                    Fault.ImuGarbageOnce or Fault.RollSpikeOnce or Fault.GpsJumpOnce or Fault.GpsNowhereOnce or Fault.SpeedZeroOnce
                        or Fault.SpeedWildOnce or Fault.SensorSpikeOnce => 0.11,
                    Fault.GpsSilent or Fault.ModuleSilent or Fault.GpsInvalid => 4,
                    Fault.GpsFloat => 20,
                    Fault.ImuHeadingJumps => 10,
                    _ => 8,
                };
            }
            _last = sent;
        }

        public GpsData Gps(double t, GpsData d, double headingDeg)
        {
            if (!Now(t)) return d;
            if (double.IsNaN(_heldHeading)) { _heldHeading = d.ImuHeading; _heldRoll = d.ImuRoll; _heldPlace = d.CurrentPosition; }
            double rad = headingDeg * Math.PI / 180, m = 1.0 / 111_195;
            Position Beside(double by) => d.CurrentPosition with
            {
                Latitude = d.CurrentPosition.Latitude - by * Math.Sin(rad) * m,
                Longitude = d.CurrentPosition.Longitude + by * Math.Cos(rad) * m / Math.Cos(d.CurrentPosition.Latitude * Math.PI / 180),
            };
            bool once = !_once; _once = true;
            switch (_what)
            {
                case Fault.ImuFrozen: d.ImuHeading = _heldHeading; d.ImuRoll = _heldRoll; return d;
                case Fault.ImuLost: d.ImuValid = false; d.ImuRoll = 0; d.ImuHeading = 0; return d;
                case Fault.ImuHeadingJumps: d.ImuHeading = (d.ImuHeading + 15 * _side + 360) % 360; return d;
                case Fault.ImuGarbageOnce when once: d.ImuHeading = 0; d.ImuRoll = 0; return d;
                case Fault.RollSpikeOnce when once: d.ImuRoll = 35 * _side; return d;
                case Fault.RollStuck: d.ImuRoll = _heldRoll + 6 * _side; return d;
                case Fault.GpsJumpOnce when once: d.CurrentPosition = Beside(1.5 * _side); return d;
                case Fault.GpsWrongFix: d.CurrentPosition = Beside(0.6 * _side); return d;
                case Fault.GpsFloat: d.CurrentPosition = Beside(0.3 * _side); d.FixQuality = 5; return d;
                case Fault.GpsSingle: d.CurrentPosition = Beside(1.5 * _side); d.FixQuality = 1; d.DifferentialAge = 0; d.Hdop = 1.5; return d;
                // (no satellites: the sentence goes on with no position in it, or with the last one, as the box's program does it)
                case Fault.GpsInvalid:
                    d.FixQuality = 0; d.IsValid = false; d.SatellitesInUse = 0;
                    d.CurrentPosition = _side > 0 ? new Position() : _heldPlace;
                    return d;
                case Fault.GpsNowhereOnce when once: d.CurrentPosition = d.CurrentPosition with { Latitude = 0, Longitude = 0 }; return d;
                case Fault.SpeedZeroOnce when once: d.CurrentPosition = d.CurrentPosition with { Speed = 0 }; return d;
                case Fault.SpeedWildOnce when once: d.CurrentPosition = d.CurrentPosition with { Speed = 25 }; return d;
                default: return d;
            }
        }

        /// <summary>What the wheel angle sensor says; the module steers by it as well.</summary>
        public double Sensor(double t, double reading)
        {
            if (!Now(t)) return reading;
            if (double.IsNaN(_heldReading)) _heldReading = reading;
            return _what switch
            {
                Fault.SensorFrozen => _heldReading,
                Fault.SensorGone => 40 * _side,
                Fault.SensorSpikeOnce => reading + 20 * _side,
                _ => reading,
            };
        }
    }

    /// <summary>
    /// The boxes failing at work: the tractor stays near its line or AutoSteer goes off and says why. (A sensor that stood still
    /// took it up to 19 m away, and one wrong speed message switched the steering off.)
    /// </summary>
    [TestCase(3)]
    [TestCase(8)]
    [TestCase(12)]
    public void A_box_that_fails_takes_the_tractor_nowhere(int seed)
    {
        Clock.Set(_clock = new TestClock());
        var season = new Season { Ground = Ground.Good, WithImu = true, Faults = new Faults(seed, Fault.SensorFrozen, Fault.SensorGone, Fault.SpeedWildOnce, Fault.RollSpikeOnce, Fault.GpsJumpOnce, Fault.GpsInvalid) };
        Work(seed, 700, null, SteerMethod.Hybrid, Job.Lines, season);
        foreach (var o in season.Faults.Seen)
        {
            TestContext.Out.WriteLine(o);
            Assert.That(o.Most, Is.LessThan(2.1), o.What.ToString());
            if (o.What == Fault.SensorGone) Assert.That(o.Off, Does.Contain("sensor"));
            if (o.What is Fault.SpeedWildOnce or Fault.RollSpikeOnce or Fault.GpsJumpOnce) Assert.That(o.Off, Is.Null, o.What.ToString());
        }
        Assert.That(season.Faults.Seen, Has.Count.GreaterThanOrEqualTo(4));
    }

    /// <summary>What each fault did, over many machines: FAULTS=from-to, SEASON_S, SEASON_GROUND, FAULT=one of them.</summary>
    [Test, Explicit("measures, run by name")]
    public void MeasureFaults()
    {
        string Env(string name, string or) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : or;
        var range = Env("FAULTS", "1-4").Split('-').Select(int.Parse).ToArray();
        var only = Env("FAULT", "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Enum.Parse<Fault>).ToArray();
        var text = new StringBuilder();
        for (int s = range[0]; s <= range[1]; s++)
        {
            Clock.Set(_clock = new TestClock());
            var season = new Season { Ground = Enum.Parse<Ground>(Env("SEASON_GROUND", "Good")), WithImu = true, Faults = new Faults(s, only) };
            var trace = Env("SEASON_TRACE", "0") == "1" ? new StringBuilder() : null;
            var r = Work(s, double.Parse(Env("SEASON_S", "1500")), trace, SteerMethod.Hybrid, Job.Lines, season);
            if (trace != null) File.WriteAllText(Path.Combine(Env("SEASON_DIR", "."), $"fault-{s}.txt"), r.Setup + "\n" + trace);
            foreach (var o in season.Faults.Seen)
                text.Append(FormattableString.Invariant($"{s};{season.Kmh:F1};{o.What};{o.T:F0};{o.Before * 100:F0};{o.Most * 100:F0};{o.Step:F1};{o.BackS:F0};{o.Off}\n"));
        }
        File.WriteAllText(Path.Combine(Env("SEASON_DIR", TestContext.CurrentContext.WorkDirectory), $"faults-{range[0]}.txt"), text.ToString());
    }
}
