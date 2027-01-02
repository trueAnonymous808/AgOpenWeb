// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Threading.Tasks;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services.Serial;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Serial;

/// <summary>What was filled into the implement is known again after the program was started anew (<see cref="KeptHopper"/>).</summary>
[TestFixture]
public class KeptHopperTests
{
    private string _dir = "";

    [SetUp] public void Begin() => _dir = Directory.CreateTempSubdirectory("hopper").FullName;
    [TearDown] public void End() => Directory.Delete(_dir, true);

    private (ImplementTerminal Terminal, KeptHopper Kept, PersistentAppState State) Start()
    {
        var state = new PersistentStateService(new PersistentAppState(), _dir);
        state.Load();
        var terminal = new ImplementTerminal();
        return (terminal, new KeptHopper(terminal, state), state.State);
    }

    [Test]
    public async Task What_is_left_is_known_after_a_start_and_forgotten_when_told_so()
    {
        var (terminal, kept, _) = Start();
        Assert.That(terminal.Status.Hopper, Is.Null);
        terminal.Fill(1200);
        await kept.Keep();

        (terminal, kept, _) = Start();
        Assert.That(terminal.Status.Hopper, Is.EqualTo(new AgOpenWeb.Services.Interfaces.HopperContents(1200, false, 1200)));
        terminal.Fill(100, 1200);
        await kept.Keep();

        (terminal, kept, _) = Start();
        Assert.That(terminal.Status.Hopper, Is.EqualTo(new AgOpenWeb.Services.Interfaces.HopperContents(100, false, 1200)));
        Assert.That(terminal.Status.Hopper!.Value.Low, Is.True);
        terminal.Fill(null);
        await kept.Keep();
        Assert.That(Start().Terminal.Status.Hopper, Is.Null);
    }

    [Test]
    public async Task Nothing_is_written_while_nothing_changes()
    {
        var (terminal, kept, state) = Start();
        terminal.Fill(1200);
        await kept.Keep();
        string file = Path.Combine(_dir, "appstate.json");
        Assert.That(File.Exists(file), Is.True);
        File.Delete(file);
        await kept.Keep();
        Assert.That(File.Exists(file), Is.False);
        Assert.That(state.HopperKg, Is.EqualTo(1200));
    }
}
