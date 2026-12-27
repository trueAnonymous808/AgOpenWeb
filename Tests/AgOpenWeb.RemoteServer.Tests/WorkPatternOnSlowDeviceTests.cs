// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The work on the map keeps its pattern on a slow or hot device (<c>js/ground-look.js</c>, run in node on a stand-in of CanvasKit
/// that takes down what the shader is given): the map spares itself by leaving out the ground's grain (<c>MapLoad.bare</c>, js/frame.js).
/// It went over to the coverage's even colour in the middle of a field, and that looked like a fault (reported 2026-12-27). The even
/// colour is the operator's own choice only: Realistic Work off.
/// </summary>
[TestFixture]
public class WorkPatternOnSlowDeviceTests
{
    [TestCase(false, true, 0, 0)]
    [TestCase(true, true, 1, 0)]
    [TestCase(false, false, 0, 1)]
    [TestCase(true, false, 1, 1)]
    public void The_pattern_goes_only_when_the_operator_turns_it_off(bool slow, bool realistic, int bare, int even)
    {
        string got = Run(slow, realistic);
        Assert.That(got, Is.EqualTo($"bare={bare} even={even} all=true"));
    }

    /// <summary>One fault of the graphics took the pattern away until the page was loaded again.</summary>
    [TestCase(1, "false true")]
    [TestCase(5, "false false")]
    public void After_one_fault_the_pattern_comes_back(int faults, string drawn)
    {
        string got = Run(false, true, $$"""
            const real = GroundLook.coverage; let now = performance.now(); performance.now = () => now; console.error = () => {};
            const good = cov.skImg; let first;
            for (let i = 0; i < {{faults}}; i++) { cov.skImg = { makeShaderOptions() { throw new Error('lost'); } }; now += 3000; first = real(canvas); }
            cov.skImg = good; now += 3000;
            process.stdout.write(first + ' ' + real(canvas) + '\n');
            """);
        Assert.That(got.Split('\n')[0], Is.EqualTo(drawn));
    }

    private static string Run(bool slow, bool realistic, string before = "") => Node($$"""
        const calls = [], thing = () => new Proxy(function () {}, { get: (t, k) => k === Symbol.toPrimitive ? () => 1 : k === 'then' ? undefined : thing(), apply: () => thing() });
        // each effect takes down its uniforms by the names its own text gives them, in order
        const SIZE = { float: 1, float2: 2, float3: 3, float4: 4, float3x3: 9 };
        const CK = new Proxy({ RuntimeEffect: { Make: text => {
          const names = [...text.matchAll(/uniform (float\w*) (\w+);/g)].map(m => [m[2], SIZE[m[1]]]);
          return { makeShaderWithChildren(values) {
            const u = {}; let at = 0;
            for (const [n, s] of names) { u[n] = values.slice(at, at + s); at += s; }
            calls.push({ work: /uniform shader cov/.test(text), u, all: at === values.length && values.every(Number.isFinite) });
            return { delete() {} };
          }, makeShader: () => ({ delete() {} }) };
        } } }, { get: (t, k) => k in t ? t[k] : k === 'Paint' ? function () { return { setAntiAlias() {}, setShader() {}, setBlendMode() {} }; } : thing() });
        const MapLoad = { bare: () => {{(slow ? "true" : "false")}} }, implementKind = () => 'general', grCtx = null, mapIsDay = true;
        const vw = 800, vh = 600, dpr = 1, pxPerM = 10, pitch = 0, camE = 0, camN = 0, scene = { boundaries: [] }, tick = null;
        const perspM = [10, 0, 0, 400, 0, -10, 0, 300, 0, 0, 1, 0, 0, 0, 0, 1], drawnPts = r => r;
        const config = { display: { realisticWork: {{(realistic ? "true" : "false")}} }, vehicle: { trackWidth: 1.8 }, tool: {} };
        const cov = { originE: -20, originN: -20, width: 400, height: 400, cellSize: 0.1, skImg: thing() };
        const canvas = { drawRect() {}, drawPath() {} };
        {{File.ReadAllText(Path.Combine(WwwRoot(), "js", "ground-look.js"))}}
        {{before}}
        GroundLook.ground(canvas);
        const drawn = GroundLook.coverage(canvas), work = calls.find(c => c.work);
        process.stdout.write(!drawn || !work ? 'nothing drawn' : 'bare=' + work.u.bare[0] + ' even=' + (work.u.plain[0] > 0 ? 1 : 0) + ' all=' + (calls.length > 1 && calls.every(c => c.all)));
        """);

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-work-pattern-" + Guid.NewGuid().ToString("N") + ".js");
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
