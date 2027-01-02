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
/// is another than what was commanded: that one as reported, until the two agree again. For <see cref="Lag"/> after a new
/// command such a report is the answer that has yet to come. Without one it is the implement's own doing: waited for all the
/// same, 29.5 m² behind one lifted by its own work switch were painted and not sprayed.</item>
/// <item><b>Gone</b> (its cable or the CAN adapter pulled): the task controller drops it once it has heard nothing of it for 6 s,
/// and one that keeps to ISO 11783-10 has stopped by itself by then, as it has heard no task controller for as long. Nothing is
/// painted, as with a lost machine module (<see cref="ISectionControlService.HoldPainting"/>), until it is back or the operator
/// has had all sections off, to go on without it.</item>
/// <item><b>The task controller silent</b> (stopped, or its computer): the implement works on with what it was told last, for those
/// 6 s. So long it is painted as it was reported last, whatever the buttons say, for no command reaches it; then as above. Held at
/// once, 166 m² that had been sprayed were not on the map, to be sprayed twice. An implement that shuts at once is painted some
/// seconds too long: the standard decides which of the two it is to be.</item>
/// <item>Another number of sections than the program has: its states say nothing about the program's sections, which paint as
/// they are (the operator is told of the difference elsewhere).</item>
/// </list>
/// Called every 100 ms on the host loop; the task controller reports as often.
/// </summary>
public sealed class IsobusPainting
{
    /// <summary>How long a report may be behind a new command: the way there and back is some 0.3 s, a valve needs a while.</summary>
    public static readonly TimeSpan Lag = TimeSpan.FromSeconds(1);
    /// <summary>The task controller answering and without an implement for so long, it is gone (each further second painted 31 m²).</summary>
    public static readonly TimeSpan GoneAfter = TimeSpan.FromSeconds(0.3);
    /// <summary>How long an implement works on without a word of the task controller (ISO 11783-10).</summary>
    public static readonly TimeSpan WorksOn = TimeSpan.FromSeconds(6);
    /// <summary>A section the implement keeps shut for so long is told.</summary>
    public static readonly TimeSpan TellAfter = TimeSpan.FromSeconds(3);

    /// <param name="Sections">The sections painted as the implement reports them; null: none.</param>
    /// <param name="Hold">Nothing is to be painted.</param>
    /// <param name="Tell">What the operator is to be told now.</param>
    /// <param name="Alarm">Told with a sound.</param>
    /// <param name="Shut">The sections told of now as kept shut, section 1 in bit 0.</param>
    public readonly record struct Decision(ImplementSections? Sections, bool Hold, string? Tell, bool Alarm, ulong Shut = 0);

    private readonly DateTime?[] _differs = new DateTime?[64];   // since when a section's report is not what was commanded
    private readonly DateTime[] _anew = new DateTime[64];        // when it was commanded something else last
    private ulong _commanded;
    private DateTime? _seen;        // when an implement was there last; null: none was, or the operator goes on without it
    private bool _gone, _held;      // told so; nothing is painted
    private bool _silent, _released;   // since then: the task controller did not answer; the operator had all sections off
    private ImplementSections? _last;  // as reported last; null: another number of sections than the program's
    private ulong _told;

    /// <param name="commanded">The program's sections as they go to the task controller, section 1 in bit 0.</param>
    /// <param name="inUse">Not every section button is off.</param>
    /// <param name="stopped">The implement says that it is stopped: no answer to a command is to come, what it reports is so at once.</param>
    public Decision Step(IsobusStatus status, int sections, ulong commanded, bool inUse, DateTime now, bool stopped = false)
    {
        if (!status.IsAlive || status.SectionCount == 0) return Without(status, inUse, now);

        bool back = _gone, first = _seen == null || _gone;
        _seen = now;
        _gone = _held = _silent = _released = false;
        _last = null;
        for (int i = 0; i < 64 && !first; i++) if (((commanded ^ _commanded) >> i & 1) != 0) _anew[i] = now;
        _commanded = commanded;
        string? tell = back ? OperatorText.Say("The ISOBUS implement is back: the map paints again").Wire : null;
        if (status.SectionCount != sections || sections > 64)
        {
            Array.Clear(_differs);
            return new Decision(null, false, tell, false);
        }

        ulong all = sections == 64 ? ulong.MaxValue : (1UL << sections) - 1;
        _last = new ImplementSections(all, status.ReportedSections & all);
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
            if (stopped || since == DateTime.MinValue || now - _anew[i] >= Lag) follow |= bit;
            if (status.SectionControlEnabled && since != DateTime.MinValue && now - since >= TellAfter && (commanded & bit) != 0) shut |= bit;
        }
        bool alarm = false;
        if ((shut & ~_told) == 0) shut = 0;
        else
        {
            _told |= shut;
            alarm = true;
            tell = OperatorText.Say("The ISOBUS implement keeps section {n} shut: the map does not paint it", OperatorText.Words("n", Numbers(shut))).Wire;
        }
        return new Decision(follow == 0 ? null : new ImplementSections(follow, status.ReportedSections & follow), false, tell, alarm, shut);
    }

    private Decision Without(IsobusStatus status, bool inUse, DateTime now)
    {
        if (_seen is not { } seen) return default;
        Array.Clear(_differs);
        _told = 0;
        _silent |= !status.IsAlive;
        _released |= !inUse;
        // (seen last up to the timeout after the task controller's last word)
        bool over = _held || now - seen >= (_silent ? WorksOn - IsobusTaskControllerService.AliveTimeout : GoneAfter);
        if (_released && (over || !_silent))
        {
            // All sections off: nothing to paint, and from here on the operator works without it.
            _seen = null;
            _gone = _held = _silent = _released = false;
            return default;
        }
        _held = over;
        string? tell = null;
        if (!_gone && !_released && (_silent || over))
        {
            _gone = true;
            tell = status.IsAlive
                ? OperatorText.Say("The ISOBUS implement is gone: the map stops painting until it is back, or until you switch the sections off and on").Wire
                : OperatorText.Say("ISOBUS task controller not answering: the map stops painting until it answers again, or until you switch the sections off and on").Wire;
        }
        return new Decision(_silent && !_held ? _last : null, _held, tell, tell != null);
    }

    /// <summary>The sections as people number them: "1, 2, 5".</summary>
    public static string Numbers(ulong bits)
    {
        var list = new List<int>();
        for (int i = 0; i < 64; i++) if ((bits >> i & 1) != 0) list.Add(i + 1);
        return string.Join(", ", list);
    }
}
