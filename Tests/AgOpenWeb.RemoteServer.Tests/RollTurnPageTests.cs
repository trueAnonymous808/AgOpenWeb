// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The roll zero by turning round (js/roll-turn.js), run under node: a tractor with a sensor mounted out of level stands on
/// sloping ground, is turned round, and stands on the same spot again. Whatever the slope, the zero is what the sensor is
/// out by; a tractor that moved, did not turn, or stands on another spot is told so and nothing is set. An antenna set
/// wrong puts the spot elsewhere as well: by how much says where the antenna stands.
/// </summary>
[TestFixture]
public class RollTurnPageTests
{
    /// <summary>The host's side of it: the position is the antenna's less the roll it takes as real (PoseStep).</summary>
    private const string Tractor = """
        function stand({ out, slope, h, right = 0, ahead = 0, side = 0, front = 0, beside = 0, zero = 0, height = 3, sway = 0.05, kmh = 0, fix = 4, silent = false, t0 = 0, count = 100 }) {
          const list = [];
          for (let i = 0; i < count; i++) {
            const real = slope + sway * Math.sin(i * 1.7), raw = real + out, used = raw - zero;
            const lean = height * (Math.sin(real * Math.PI / 180) - Math.sin(used * Math.PI / 180));
            list.push({ t: t0 + i * 100, raw: silent ? zero : raw, silent, kmh, fix, h,
              e: 1000 + right + (lean + side + beside) * Math.cos(h) + (front + kmh / 3.6 * i * 0.1) * Math.sin(h),
              n: 2000 + ahead - (lean + side + beside) * Math.sin(h) + (front + kmh / 3.6 * i * 0.1) * Math.cos(h) });
          }
          return list;
        }
        const both = (a, b, zero = 0, height = 3) => rollZeroOfTurn(rollWay(stand({ zero, height, ...a })), rollWay(stand({ zero, height, t0: 120000, ...b })), zero, height);
        const say = r => r.why || r.zero.toFixed(2) + ' slope ' + r.slope.toFixed(1) + (r.checked ? '' : ' unchecked');

        """;

    [TestCase(1.4, 0.0, 0.0)]
    [TestCase(-0.7, 2.2, 0.3)]
    [TestCase(3.0, -4.0, 2.1)]       // three degrees out: the place itself reads 30 cm away until that is taken out
    [TestCase(-6.0, 1.0, 5.0)]
    [TestCase(0.0, 5.0, 4.0)]
    public void Whatever_the_slope_the_zero_is_what_the_sensor_is_out_by(double out_, double slope, double heading)
    {
        string run = Run(FormattableString.Invariant(
            $"console.log(say(both({{ out: {out_}, slope: {slope}, h: {heading} }}, {{ out: {out_}, slope: {-slope}, h: {heading} + Math.PI }})));"));
        var words = run.Split(' ');
        Assert.That(double.Parse(words[0], CultureInfo.InvariantCulture), Is.EqualTo(out_).Within(0.02), run);
        Assert.That(double.Parse(words[2], CultureInfo.InvariantCulture), Is.EqualTo(slope).Within(0.11), run);
    }

    [Test]
    public void A_zero_already_set_does_not_come_in_twice() =>
        Assert.That(Run("console.log(say(both({ out: 2, slope: 1, h: 1 }, { out: 2, slope: -1, h: 1 + Math.PI }, 1.5)));"), Is.EqualTo("2.00 slope 1.0"));

    /// <summary>The antenna's place set wrong counts twice in where the spot is seen. The card used to refuse it from 7.5 cm to the
    /// side on: such a tractor never got its zero.</summary>
    [TestCase(0.12, 0.0, 0.0, 0.0, 0.0)]
    [TestCase(-0.25, 0.3, 0.0, 2.0, 0.0)]
    [TestCase(0.04, -0.1, 0.05, 4.0, 0.0)]
    [TestCase(0.04, -0.1, -0.12, 1.0, 3.0)]     // (three degrees out as well)
    [TestCase(0.0, 0.0, 0.03, 5.5, -1.0)]
    public void Where_the_antenna_stands_comes_out_of_the_same_turn(double side, double front, double beside, double heading, double out_)
    {
        string wrong = FormattableString.Invariant($"side: {side}, front: {front}, out: {out_}");
        string run = Run(FormattableString.Invariant($$"""
            const r = both({ {{wrong}}, slope: 2, h: {{heading}} }, { {{wrong}}, slope: -2, beside: {{beside}}, h: {{heading}} + Math.PI + 0.05 });
            const a = r.why ? null : r.antenna({{beside}});
            console.log(r.why || [r.zero, a.right, a.ahead].map(v => v.toFixed(3)).join(' '));
            """));
        var words = run.Split(' ').Select(w => double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToArray();
        Assert.That(words, Has.Length.EqualTo(3), run);
        Assert.That(words, Is.EqualTo(new[] { out_, side, front }).Within(0.011), run);
    }

    [TestCase("{ kmh: 1 }", "{}", "moved")]
    [TestCase("{}", "{ kmh: 1 }", "moved")]
    [TestCase("{ sway: 1 }", "{}", "shaky")]
    [TestCase("{ silent: true }", "{}", "none")]
    [TestCase("{ count: 20 }", "{}", "few")]
    [TestCase("{}", "{ h: 1 }", "turn")]
    [TestCase("{}", "{ h: 1 + Math.PI + 0.12 }", "turn")]
    [TestCase("{}", "{ right: 1.2 }", "spot")]
    [TestCase("{}", "{ ahead: 1.6 }", "spot")]
    [TestCase("{}", "{ right: 1.2, fix: 5 }", "1.00 slope 1.0 unchecked")]
    [TestCase("{}", "{ t0: 3600000 }", "late")]
    [TestCase("{ out: 25 }", "{ out: 25 }", "most")]
    public void What_would_spoil_the_zero_is_told(string first, string second, string told) =>
        Assert.That(Run($"console.log(say(both({{ out: 1, slope: 1, h: 1, ...{first} }}, {{ out: 1, slope: -1, h: 1 + Math.PI, ...{second} }})));"), Is.EqualTo(told));

    private static string Run(string script)
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        var js = File.ReadAllText(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", "roll-turn.js"));
        var file = Path.Combine(Path.GetTempPath(), $"roll-turn-{Guid.NewGuid():N}.js");
        File.WriteAllText(file, js + "\n" + Tractor + script);
        try
        {
            var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add(file);
            Process p;
            try { p = Process.Start(psi)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.That(p.ExitCode, Is.Zero, error);
            return output.Trim();
        }
        finally { File.Delete(file); }
    }
}
