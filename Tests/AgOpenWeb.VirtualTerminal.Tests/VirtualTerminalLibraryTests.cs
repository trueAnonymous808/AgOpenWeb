// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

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
}
