// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The steer wizard the host closed under the screens (the screen in control went,
/// MainViewModel.SteerWizardClosedByHost) is said in the Wizard frame, so a screen that comes back
/// with the wizard on it shows that, not buttons that reach no wizard (a tester's tractor,
/// 18 Nov 2026).
/// </summary>
[TestFixture]
public class WizardFrameTests
{
    private static readonly WizardDto Live = WizardDto.ClosedByHost with { Closed = false, TotalSteps = 15, StepKind = "welcome" };

    [Test]
    public void The_closed_flag_is_the_frame_s_last_byte()
    {
        Assert.Multiple(() =>
        {
            Assert.That(WireCodec.EncodeWizard(WizardDto.ClosedByHost)[^1], Is.EqualTo(1), "closed");
            Assert.That(WireCodec.EncodeWizard(Live)[^1], Is.EqualTo(0), "a live wizard");
        });
    }

    /// <summary>
    /// The link was lost and the sections turned off: the notice was up for four seconds, and the machine went on for 27 minutes
    /// without working (the VM's 8 hour run). It stays until it is tapped; another notice in between does not take it away.
    /// </summary>
    [Test]
    public void What_was_turned_off_with_the_screen_lost_stays_on_the_screen_until_it_is_tapped()
    {
        Assert.That(WireCodec.EncodeToast("x", stays: true)[^1], Is.EqualTo(1));
        Assert.That(WireCodec.EncodeToast("x")[^1], Is.EqualTo(0));

        string js = File.ReadAllText(Path.Combine(Js(), "alerts.js"));
        int from = js.IndexOf("let toastMsg = ", StringComparison.Ordinal), to = js.IndexOf("// ---- Alert sounds", StringComparison.Ordinal);
        string output = Node($$"""
            let toastTimer = null, later = null, tap = null; const addEventListener = () => {};
            const set = new Set(), el = { textContent: '', classList: { add: c => set.add(c), remove: c => set.delete(c), toggle: (c, on) => on ? set.add(c) : set.delete(c) }, addEventListener: (_, f) => { tap = f; } };
            const document = { getElementById: () => el }, setTimeout = f => { later = f; return 1; }, clearTimeout = () => { later = null; };
            {{js[from..to]}}
            const seen = [], look = () => seen.push(set.has('show') ? el.textContent : '-');
            showToast('short'); look(); later(); look();
            showToast('sections off', Infinity); look(); if (later) later(); look();
            showToast('short'); look(); later(); look();
            tap({ stopPropagation() {} }); look();
            process.stdout.write(seen.join('|'));
            """);
        Assert.That(output, Is.EqualTo("short|-|sections off|sections off|short|sections off|-"));
    }

    private static string Js()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js");
    }

    private static string Node(string script)
    {
        var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
        string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.That(error, Is.Empty);
        return output;
    }

    /// <summary>The host takes no wizard.open from a screen that only watches: the wizard opened there all black, with nothing in it.</summary>
    [TestCase(false, "shut,said")]
    [TestCase(true, "open,sent")]
    public void The_wizard_opens_only_on_the_screen_in_control(bool control, string expected)
    {
        string js = File.ReadAllText(Path.Combine(Js(), "wizards.js")).Replace("\r\n", "\n");
        int from = js.IndexOf("function openSteerWizard(", StringComparison.Ordinal);
        string open = js[from..js.IndexOf("\n// Close on", from, StringComparison.Ordinal)];
        string output = Node($$"""
            let _wzKey, wizard, opened = 'shut', told = '', lastTick = null;
            const iHoldControl = {{(control ? "true" : "false")}}, tr = s => s, showToast = () => { told = 'said'; }, wzGoneReset = () => {};
            const transport = { send() { told = 'sent'; } }, wzOverlay = { classList: { add() { opened = 'open'; } } };
            {{open}}
            openSteerWizard();
            process.stdout.write(opened + ',' + told);
            """);
        Assert.That(output, Is.EqualTo(expected));
    }

    [Test]
    public void A_live_wizard_goes_out_every_tick_and_a_closed_one_once()
    {
        bool closedSent = false;
        WizardDto? Tick(WizardDto? fromHost) => MapBroadcaster.WizardToSend(fromHost, ref closedSent);

        Assert.Multiple(() =>
        {
            Assert.That(Tick(Live), Is.SameAs(Live));
            Assert.That(Tick(Live), Is.SameAs(Live), "live: every tick");
            Assert.That(Tick(WizardDto.ClosedByHost), Is.SameAs(WizardDto.ClosedByHost), "closed: said");
            Assert.That(Tick(WizardDto.ClosedByHost), Is.Null, "once");
            Assert.That(Tick(WizardDto.ClosedByHost), Is.Null, "once");
            Assert.That(Tick(null), Is.Null, "no wizard");
            Assert.That(Tick(Live), Is.SameAs(Live), "opened again");
            Assert.That(Tick(WizardDto.ClosedByHost), Is.SameAs(WizardDto.ClosedByHost), "closed again: said again");
        });
    }
}
