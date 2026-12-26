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

    /// <summary>The host takes no wizard.open from a screen that only watches: the wizard opened there all black, with nothing in it.</summary>
    [TestCase(false, "shut,said")]
    [TestCase(true, "open,sent")]
    public void The_wizard_opens_only_on_the_screen_in_control(bool control, string expected)
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        string open = File.ReadLines(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", "wizards.js")).Single(l => l.StartsWith("function openSteerWizard("));
        string script = $$"""
            let _wzKey, wizard, opened = 'shut', told = '';
            const iHoldControl = {{(control ? "true" : "false")}}, tr = s => s, showToast = () => { told = 'said'; }, wzGoneReset = () => {};
            const transport = { send() { told = 'sent'; } }, wzOverlay = { classList: { add() { opened = 'open'; } } };
            {{open}}
            openSteerWizard();
            process.stdout.write(opened + ',' + told);
            """;
        var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add("-e");
        psi.ArgumentList.Add(script);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
        string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.That(output, Is.EqualTo(expected), error);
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
