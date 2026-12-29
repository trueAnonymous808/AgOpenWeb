// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using SharpIsoTerm;
using SharpIsoTerm.Interop;
using static AgOpenWeb.VirtualTerminal.Tests.TerminalWithImplement;

namespace AgOpenWeb.VirtualTerminal.Tests;

/// <summary>The terminal's real library: what the project file puts right in it is right.</summary>
[NonParallelizable] // the library allows one terminal stack in a process
public class VirtualTerminalLibraryTests
{
    [Test]
    [Platform(Exclude = "MacOsX", Reason = "its library is signed and stays as it is; VirtualTerminalService takes no numbers there")]
    public void An_input_fields_scale_arrives_in_full_and_the_number_entered_is_the_one_the_implement_gets()
    {
        float[] scales = [0.025f, 0.001f, 0.0036f, 0.0001f, 0.1f, 1f, 12.5f];
        using var t = new TerminalWithImplement(scales);
        Assert.Multiple(() =>
        {
            for (int i = 0; i < scales.Length; i++)
            {
                var edit = t.Edit((ushort)(FirstNumber + i));
                double scale = edit.GetProperty("scale").GetDouble(), shown = 1600 * (double)scales[i];
                Assert.That(scale, Is.EqualTo((double)scales[i]).Within(1e-9 + 1e-7 * scales[i]), $"the scale {scales[i]}");
                // As js/vt.js works out what it sends (renderEdit).
                Assert.That(scale > 0 ? Math.Round(shown / scale) : 0, Is.EqualTo(1600), $"raw for {shown} at a scale of {scales[i]}");
                t.Terminal.EscapeAsync().GetAwaiter().GetResult();
            }
        });
    }

    // The task controller AgOpenWeb runs has pages of its own, and the library shows whose pages were ready first.
    [TestCase(0)]
    [TestCase(1)]
    public void The_implement_is_shown_before_a_task_controllers_own_pages_unless_the_operator_chose_those(int controller)
    {
        using var t = new TerminalWithImplement(implements: 2, controller);
        Until(() => t.Connected.Count(w => w.State == PoolState.Ready) == 2, "both are ready");
        ulong tc = t.Connected.Single(w => ImplementFirst.IsTaskController(w.Name)).Name;
        ulong implement = t.Connected.Single(w => w.Name != tc).Name;
        Until(() => t.Shown == implement, "the implement is shown");
        Thread.Sleep(300);
        Assert.That(t.Shown, Is.EqualTo(implement), "and stays");

        t.First.Chosen(0, tc);
        t.Terminal.ActivateAsync(tc).GetAwaiter().GetResult();
        Until(() => t.Shown == tc, "the one chosen is shown");
        t.On(() => IsoShim.isoshim_test_show(0, Other));
        t.On(() => IsoShim.isoshim_test_show(1, Other));
        Thread.Sleep(300);
        Assert.That(t.Shown, Is.EqualTo(tc), "and stays");
    }
}
