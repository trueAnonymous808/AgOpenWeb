// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The line the turns keep to (<c>js/ab-draw.js</c>, run in node): the one ahead of the tractor is found, whose distance the two
/// buttons beside the U-turn indicator set; the Draw AB window moves it in or out as it lies.
/// </summary>
[TestFixture]
public class TurnLineButtonsTests
{
    // A field 120 by 300 m with a line 40 m from the north end, one 20 m from the south end, and one along the passes.
    private const string Field = """
        const ring = [[-60,-60],[60,-60],[60,240],[-60,240]].map(p => ({ e: p[0], n: p[1] }));
        const line = (a, b, c, d) => turnLimitAcross(ring, { e: a, n: b }, { e: c, n: d });
        const lines = [line(-60, 200, 60, 200), line(60, -40, -60, -40), line(50, -60, 50, 240)];
        """;

    [TestCase(0, 0, 0, 0)]
    [TestCase(0, 0, 180, 1)]
    [TestCase(0, 0, 70, 2)]      // over to the side: the line there
    [TestCase(0, 210, 0, -1)]    // past the line
    [TestCase(0, 0, 100, 2)]
    [TestCase(0, 0, 270, -1)]    // no line that way
    public void The_line_ahead_of_the_tractor_is_found(double e, double n, double heading, int index) =>
        Assert.That(Js(Field + $"process.stdout.write('' + turnLimitAhead(lines, {{ e: {e}, n: {n} }}, {heading} * Math.PI / 180));"), Is.EqualTo(index.ToString()));

    [Test]
    public void It_is_moved_in_and_out_as_it_lies_and_not_out_of_the_field()
    {
        string got = Js(Field + """
            const out = turnLimitMoved(ring, lines[0], 0.5), inn = turnLimitMoved(ring, lines[0], -0.5);
            const say = x => x ? [x.a.n, x.b.n, turnLimitFromEdge(ring, x)].map(v => v.toFixed(1)).join(' ') : 'none';
            process.stdout.write([say(lines[0]), say(out), say(inn), say(turnLimitMoved(ring, lines[0], 41)), say(turnLimitMoved(ring, lines[1], 0.5))].join(' | '));
            """);
        Assert.That(got, Is.EqualTo("200.0 200.0 40.0 | 200.5 200.5 39.5 | 199.5 199.5 40.5 | none | -40.5 -40.5 19.5"));
    }

    [Test]
    public void A_lines_own_distance_goes_to_the_host_with_it_and_none_where_it_has_none() =>
        Assert.That(Js(Field + "lines[1].own = -4.5; lines[2].own = 0; process.stdout.write(turnLimitsJson(lines));"),
            Is.EqualTo("[[-60,200,60,200],[60,-40,-60,-40,-4.5],[50,-60,50,240,0]]"));

    private static string Js(string script)
    {
        var js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "ab-draw.js"));
        return Node(js[..js.IndexOf("const AbDraw =", StringComparison.Ordinal)] + script);
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-turn-line-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result + stderr;
        }
        finally { File.Delete(path); }
    }

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "the repo root (AgOpenWeb.sln) above the test's folder");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
