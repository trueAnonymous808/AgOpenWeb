// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services.Isobus;

/// <summary>
/// What the map paints behind an ISOBUS implement: what the implement itself says it has open, as AgOpenGPS does
/// (OpenGL.Designer.cs, "Check ISOBUS for actual section states"). By the program's own sections it painted 78 m² behind a
/// valve that stayed shut and 1276 m² after the implement was put to manual at its own terminal (AgOpenOS trial with a real
/// task controller, 2026-12-28).
/// <list type="bullet">
/// <item><b>Manual</b>: every section as the implement reports it.</item>
/// <item><b>Automatic</b>: the program's own sections, whose painting has the valves' delays in it, but for one whose report
/// has been another than what was commanded for <see cref="Lag"/>: that one as reported, until the two agree again.</item>
/// <item><b>Gone</b> (its cable or the CAN adapter pulled, the task controller stopped): nobody knows what it does, and one that
/// keeps to ISO 11783-10 stops by itself when it hears no task controller for 6 s. Nothing is painted, as with a lost machine module
/// (<see cref="ISectionControlService.HoldPainting"/>), until it is back or the operator has had all sections off, to go on
/// without it.</item>
/// <item>Another number of sections than the program has: its states say nothing about the program's sections, which paint as
/// they are (the operator is told of the difference elsewhere).</item>
/// </list>
/// Called every 100 ms on the host loop; the task controller reports as often.
/// </summary>
public sealed class IsobusPainting
{
    /// <summary>How long a report may be behind the command: the way there and back is some 0.3 s, a valve needs a while.</summary>
    public static readonly TimeSpan Lag = TimeSpan.FromSeconds(1);
    /// <summary>Without an implement for so long, it is gone.</summary>
    public static readonly TimeSpan GoneAfter = TimeSpan.FromSeconds(1);
    /// <summary>A section the implement keeps shut for so long is told.</summary>
    public static readonly TimeSpan TellAfter = TimeSpan.FromSeconds(3);

    /// <param name="Sections">The sections painted as the implement reports them; null: none.</param>
    /// <param name="Hold">Nothing is to be painted.</param>
    /// <param name="Tell">What the operator is to be told now.</param>
    /// <param name="Alarm">Told with a sound.</param>
    public readonly record struct Decision(ImplementSections? Sections, bool Hold, string? Tell, bool Alarm);

    private readonly DateTime?[] _differs = new DateTime?[64];   // since when a section's report is not what was commanded
    private DateTime? _seen;        // when an implement was there last; null: none was, or the operator goes on without it
    private bool _gone, _held;
    private ulong _told;

    /// <param name="commanded">The program's sections as they go to the task controller, section 1 in bit 0.</param>
    /// <param name="inUse">Not every section button is off.</param>
    public Decision Step(IsobusStatus status, int sections, ulong commanded, bool inUse, DateTime now)
    {
        if (!status.IsAlive || status.SectionCount == 0) return Without(status, inUse, now);

        bool back = _gone && _held, first = _seen == null || _gone;
        _seen = now;
        _gone = _held = false;
        string? tell = back ? OperatorText.Say("The ISOBUS implement is back: the map paints again").Wire : null;
        if (status.SectionCount != sections || sections > 64)
        {
            Array.Clear(_differs);
            return new Decision(null, false, tell, false);
        }

        ulong follow = 0, shut = 0;
        for (int i = 0; i < sections; i++)
        {
            ulong bit = 1UL << i;
            if (((status.ReportedSections ^ commanded) & bit) == 0)
            {
                _differs[i] = null;
                _told &= ~bit;
                if (!status.SectionControlEnabled) follow |= bit;
                continue;
            }
            // What it did before the program commanded it is no answer that is late.
            if (!status.SectionControlEnabled || first) _differs[i] = DateTime.MinValue;
            var since = _differs[i] ??= now;
            if (now - since >= Lag) follow |= bit;
            if (status.SectionControlEnabled && since != DateTime.MinValue && now - since >= TellAfter && (commanded & bit) != 0) shut |= bit;
        }
        bool alarm = false;
        if ((shut & ~_told) != 0)
        {
            _told |= shut;
            alarm = true;
            tell = OperatorText.Say("The ISOBUS implement keeps section {n} shut: the map does not paint it", OperatorText.Words("n", Numbers(shut))).Wire;
        }
        return new Decision(follow == 0 ? null : new ImplementSections(follow, status.ReportedSections & follow), false, tell, alarm);
    }

    private Decision Without(IsobusStatus status, bool inUse, DateTime now)
    {
        if (_seen is not { } seen) return default;
        Array.Clear(_differs);
        _told = 0;
        if (!inUse)
        {
            // All sections off: nothing to paint, and from here on the operator works without it.
            _seen = null;
            _gone = _held = false;
            return default;
        }
        string? tell = null;
        if (!_gone && (!status.IsAlive || now - seen >= GoneAfter))
        {
            _gone = _held = true;
            tell = status.IsAlive
                ? OperatorText.Say("The ISOBUS implement is gone: the map stops painting until it is back, or until you switch the sections off and on").Wire
                : OperatorText.Say("ISOBUS task controller not answering: the map stops painting until it answers again, or until you switch the sections off and on").Wire;
        }
        return new Decision(null, _held, tell, tell != null);
    }

    private static string Numbers(ulong bits)
    {
        var list = new List<int>();
        for (int i = 0; i < 64; i++) if ((bits >> i & 1) != 0) list.Add(i + 1);
        return string.Join(", ", list);
    }
}
