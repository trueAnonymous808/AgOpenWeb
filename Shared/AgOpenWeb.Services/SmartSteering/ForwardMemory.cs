// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.SmartSteering;

/// <summary>Where the tractor was left and which way it faced: -1 or NaN where not known.</summary>
/// <param name="ImuDeg">The IMU's own heading then, and <paramref name="ModuleMs"/> how long its module had been on: if it ran on
/// while the tablet was off, the turns it counted carry the heading on (<see cref="ForwardCarry"/>).</param>
/// <param name="SavedUtcS">Seconds since 1970.</param>
public sealed record LeftAt(double HeadingDeg, double Latitude, double Longitude, double ImuDeg, double ModuleMs, double SavedUtcS);

/// <summary>How the IMU sits in the tractor, as <see cref="StartDirection"/> learns it.</summary>
public sealed record ImuAxis(double X, double Y, double Z, double Weight)
{
    public static readonly ImuAxis None = new(0, 0, 0, 0);
}

/// <summary>
/// The tractor's front, remembered with the vehicle profile. Immutable values, each replaced whole: the GPS cycle writes them,
/// the host loop saves them (<see cref="SteerMemoryKeeper"/>).
/// </summary>
public sealed class ForwardMemory
{
    private volatile LeftAt? _left;
    private volatile ImuAxis _axis = ImuAxis.None;
    private volatile bool _dirty;
    private LeftAt? _saved;

    public LeftAt? Left => _left;
    public ImuAxis Axis => _axis;
    /// <summary>The tractor stopped somewhere new since the last save.</summary>
    public bool Dirty => _dirty;

    public void Note(LeftAt left, ImuAxis axis, bool stopped)
    {
        _left = left;
        _axis = axis;
        _dirty |= stopped;
    }

    public static ForwardMemory Load(string file)
    {
        var memory = new ForwardMemory();
        if (!File.Exists(file)) return memory;
        var v = File.ReadAllText(file).Trim().Split(',').Select(s => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
        if (v.Length < 10) return memory;
        if (v[0] >= 0 && v[0] <= 360 && double.IsFinite(v[1]) && double.IsFinite(v[2])) memory._left = memory._saved = new LeftAt(v[0], v[1], v[2], v[3], v[4], v[5]);
        if (v.Skip(6).Take(4).All(double.IsFinite)) memory._axis = new ImuAxis(v[6], v[7], v[8], v[9]);
        return memory;
    }

    public void Save(string file)
    {
        _dirty = false;   // (first: a stop noted meanwhile is saved the next time)
        if (_left is not { } l || ReferenceEquals(l, _saved)) return;
        var a = _axis;
        AtomicJsonFile.WriteAtomic(file, string.Join(",", new[] { l.HeadingDeg, l.Latitude, l.Longitude, l.ImuDeg, l.ModuleMs, l.SavedUtcS, a.X, a.Y, a.Z, a.Weight }
            .Select(d => d.ToString("R", CultureInfo.InvariantCulture))));
        _saved = l;
    }
}
