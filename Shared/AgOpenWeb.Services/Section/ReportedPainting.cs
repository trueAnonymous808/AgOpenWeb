// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using Microsoft.Extensions.Logging;

namespace AgOpenWeb.Services.Section;

/// <summary>
/// What the map may paint by what those that do the work say, and what the operator is told of them: the machine module, the
/// ISOBUS implement and an implement's terminal on a serial cable. Before, a module lost in the middle of a job only changed
/// its dot in the status bar, while the map went on painting: 495 m² in 28 s with the valves shut, 772 m² no ISOBUS
/// implement was told about (MODULE-LOST-SILENT, ISOBUS-TC-LOST-SILENT).
/// <list type="bullet">
/// <item><b>Machine module</b> (one that answered since the app started, while it is ticked in Network IO): the map stops
/// painting (<see cref="ISectionControlService.HoldPainting"/>) until it answers again, and the operator is told once, with a
/// sound, while sections are in use. The sections keep their state: the module shuts its valves by itself when it hears nothing
/// and opens them again when it does, and the map follows it.</item>
/// <item><b>ISOBUS implement</b>: the map paints what it reports, and nothing while it is gone (<see cref="IsobusPainting"/>).</item>
/// <item><b>An implement's terminal</b> (<see cref="IImplementTerminal"/>), as long as the operator has it switched on: the map
/// paints what it reports, by the same rules. A section the driver shuts there goes off here too, and comes back as it was when it
/// is opened there again; a section button, a master or the field's end in between keeps what it did. While nothing is known of it
/// (the cable pulled, no answer), nothing is painted, and the operator is told once: at once when it was there before, else when
/// the first section goes on. Another number of sections than the implement has here is told, and so is a terminal that says
/// nothing of its sections: then the map paints what is switched here, and the operator knows it.</item>
/// </list>
/// Called every 100 ms on the host loop; its state belongs to that thread. Each call is handed what tells the operator.
/// </summary>
public sealed class ReportedPainting
{
    /// <summary>How many looks (of 100 ms) something at the terminal has to last before it is told.</summary>
    public const int TellTicks = 50;
    private const int CountTicks = 10;   // 1 s: the implement being changed here settles in that time

    private readonly ISectionControlService _sections;
    private readonly IAudioService _audio;
    private readonly ILogger _logger;
    private readonly IImplementTerminal? _terminal;

    private bool _machineHeard;        // the machine module answered since the app started
    private bool _machineLost;         // ... and has stopped answering
    private bool _machineLostTold;     // the operator was told of this loss

    private readonly IsobusPainting _isobusPainting = new();
    private bool _isobusHeld;          // the implement is gone: nothing is painted

    private IsobusPainting _terminalPainting = new();
    private bool _terminalOn, _terminalHeld;   // switched on; nothing is painted
    private bool _heard, _silentTold;          // it answered since then; the operator knows that it does not
    private int _silent, _mute, _other;        // looks without an answer; without a word of its sections; with another number of them
    private (int There, int Here) _countTold;
    private readonly SectionButtonState?[] _shutThere = new SectionButtonState?[64];   // what a section shut at the terminal was before
    private (bool Auto, bool Manual) _shutThereUnder;   // the masters then

    public ReportedPainting(ISectionControlService sections, IAudioService audio, ILogger logger, IImplementTerminal? terminal = null)
    {
        _sections = sections;
        _audio = audio;
        _logger = logger;
        _terminal = terminal;
    }

    /// <summary>The machine module, and whether it is ticked in Network IO.</summary>
    public void Machine(bool machineOk, bool configured, Action<string> tell)
    {
        if (machineOk)
        {
            _machineHeard = true;
            if (!_machineLost) return;
            _machineLost = false;
            ApplyPaintingHold();
            _logger.LogInformation("[Sections] Machine module answering again: painting resumes");
            if (_machineLostTold)
                tell("Machine module answering again: the map paints again");
            _machineLostTold = false;
            return;
        }

        bool expected = _machineHeard && configured;
        if (!_machineLost)
        {
            if (!expected) return;
            _machineLost = true;
            ApplyPaintingHold();
            _logger.LogWarning("[Sections] Machine module not answering: the map stops painting");
        }
        else if (!expected)
        {
            // Unticked in Network IO: the operator works without it, and the map paints again.
            _machineLost = _machineLostTold = false;
            ApplyPaintingHold();
            _logger.LogInformation("[Sections] Machine module unticked in Network IO: painting resumes");
            return;
        }

        if (!_machineLostTold && _sections.IsAnySectionOn)
        {
            _machineLostTold = true;
            _audio.Play(SoundEffect.SectionOff);
            tell("Machine module not answering: its valves close by themselves, and the map stops painting until it answers again");
        }
    }

    /// <summary>The task controller's state.</summary>
    public void Isobus(IsobusStatus status, int here, bool fieldOpen, Action<string> tell)
    {
        var decision = _isobusPainting.Step(status, here, _sections.GetSectionBits64(),
            _sections.SectionStates.Any(s => s.ButtonState != SectionButtonState.Off), Clock.Current.Now);
        if (!_terminalOn) _sections.PaintAsReported = fieldOpen ? decision.Sections : null;
        if (_isobusHeld != decision.Hold)
        {
            _isobusHeld = decision.Hold;
            ApplyPaintingHold();
        }
        if (decision.Tell == null) return;
        if (decision.Alarm) _audio.Play(SoundEffect.SectionOff);
        tell(decision.Tell);
    }

    /// <summary>The implement's terminal. <paramref name="here"/>: how many sections the implement has in the program;
    /// <paramref name="masters"/>: how the section masters stand; <paramref name="worked"/>: the ground worked on the field, m².</summary>
    public void Terminal(int here, bool fieldOpen, (bool Auto, bool Manual) masters, Action<string> tell, double worked = 0)
    {
        if (_terminal is null) return;
        var s = _terminal.Status;
        if (s.On != _terminalOn) BeginOrEnd(s.On);
        if (!s.On) return;
        _terminal.Worked(fieldOpen ? worked : null);

        var (shut, opened) = _terminal.TakeByHand();
        TakeOver(shut, opened, masters, tell);
        if (_terminal.TakeRefusedRate() is { } refused) TellRate(refused, tell);

        bool unknown = !s.Answers || s.Quiet;
        if (unknown != _terminalHeld)
        {
            _terminalHeld = unknown;
            ApplyPaintingHold();
        }
        if (!s.Answers)
        {
            _sections.PaintAsReported = null;
            _terminalPainting = new();
            bool working = fieldOpen && _sections.IsAnySectionOn;
            if (_silentTold || !(_heard || ++_silent >= TellTicks && working)) return;
            _silentTold = true;
            _logger.LogWarning("[Terminal] The terminal is not answering: the map stops painting");
            _audio.Play(SoundEffect.SectionOff);
            tell(OperatorText.Say("The implement's terminal is not answering: the map stops painting until it answers again.")
                .ThenSay("Check its cable and that it is switched on. To work without it, switch it off under COM ports.").Wire);
            return;
        }

        _heard = true;
        _silent = 0;
        if (_silentTold)
        {
            _silentTold = false;
            tell("The implement's terminal answers again: the map paints again");
        }
        if (s.Sections == 0)
        {
            _sections.PaintAsReported = null;
            if (++_mute == TellTicks)
                tell("The implement's terminal answers but does not say which sections are open: the map paints what is switched here. Check that section control is allowed at the terminal");
            return;
        }
        _mute = 0;

        // Sections it does not have are none that are open.
        var decision = _terminalPainting.Step(new IsobusStatus(true, true, here, 1, s.Open), here, s.Ordered, true, Clock.Current.Now, s.Stopped);
        _sections.PaintAsReported = fieldOpen ? decision.Sections : null;
        if (TellCount(s.Sections, here, tell) || decision.Shut == 0) return;
        _audio.Play(SoundEffect.SectionOff);
        tell(OperatorText.Say("The implement keeps section {n} shut: the map does not paint it. Check that it is started at its terminal",
            OperatorText.Words("n", IsobusPainting.Numbers(decision.Shut))).Wire);
    }

    private void BeginOrEnd(bool on)
    {
        _terminalOn = on;
        _terminalHeld = _heard = _silentTold = false;
        _silent = _mute = _other = 0;
        _countTold = default;
        _terminalPainting = new();
        Array.Clear(_shutThere);
        if (!on) _sections.PaintAsReported = null;
        ApplyPaintingHold();
    }

    private void TakeOver(ulong shut, ulong opened, (bool Auto, bool Manual) masters, Action<string> tell)
    {
        // A master switched since, or the field closed: what was before no longer counts.
        if (_shutThereUnder != masters) Array.Clear(_shutThere);
        _shutThereUnder = masters;
        if ((shut | opened) == 0) return;

        var states = _sections.SectionStates;
        ulong off = 0, back = 0;
        for (int i = 0; i < states.Count && i < 64; i++)
        {
            ulong bit = 1UL << i;
            if ((shut & bit) != 0 && states[i].ButtonState != SectionButtonState.Off)
            {
                _shutThere[i] = states[i].ButtonState;
                _sections.SetSectionState(i, SectionButtonState.Off);
                off |= bit;
            }
            else if ((opened & bit) != 0 && _shutThere[i] is { } before)
            {
                _shutThere[i] = null;
                if (states[i].ButtonState != SectionButtonState.Off) continue;   // switched on here meanwhile
                _sections.SetSectionState(i, before);
                back |= bit;
            }
        }
        if (off != 0)
        {
            _logger.LogInformation("[Terminal] Shut at the terminal: section {Sections}", IsobusPainting.Numbers(off));
            _audio.Play(SoundEffect.SectionOff);
            tell(OperatorText.Say("Shut at the implement's terminal: section {n}. It is off here too until it is switched on again there or here",
                OperatorText.Words("n", IsobusPainting.Numbers(off))).Wire);
        }
        if (back != 0)
        {
            _logger.LogInformation("[Terminal] Opened again at the terminal: section {Sections}", IsobusPainting.Numbers(back));
            _audio.Play(SoundEffect.SectionOn);
            tell(OperatorText.Say("Switched on again at the implement's terminal: section {n}", OperatorText.Words("n", IsobusPainting.Numbers(back))).Wire);
        }
    }

    private void TellRate(RateRefused refused, Action<string> tell)
    {
        bool liquid = _terminal.Status.Sort == ImplementSort.Sprayer;
        _logger.LogWarning("[Terminal] The rate {Ordered} {Unit} was not taken: the terminal says {Says}", refused.Ordered, liquid ? "l/ha" : "kg/ha", refused.Says);
        _audio.Play(SoundEffect.SectionOff);
        tell((refused.Says is { } says
            ? OperatorText.Say("The implement's terminal did not take the rate {n}: it says {m}. Set the rate at the terminal", OperatorText.RateHa("n", refused.Ordered, liquid), OperatorText.RateHa("m", says, liquid))
            : OperatorText.Say("The implement's terminal did not confirm the rate {n}: check the rate at the terminal", OperatorText.RateHa("n", refused.Ordered, liquid))).Wire);
    }

    // True while the numbers differ.
    private bool TellCount(int there, int here, Action<string> tell)
    {
        if (there == here)
        {
            _other = 0;
            _countTold = default;
            return false;
        }
        if (++_other < CountTicks || _countTold == (there, here)) return true;
        _countTold = (there, here);
        _logger.LogWarning("[Terminal] The terminal has {There} sections, the implement here {Here}", there, here);
        tell(OperatorText.Say("The implement's terminal has {n} sections and the implement here {m}: the wrong ones are switched. Set the implement here to {n} sections",
            OperatorText.Words("n", there.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            OperatorText.Words("m", here.ToString(System.Globalization.CultureInfo.InvariantCulture))).Wire);
        return true;
    }

    // Nothing is painted while one of those that do the work is gone.
    private void ApplyPaintingHold() => _sections.HoldPainting = _machineLost || _isobusHeld || _terminalHeld;
}
