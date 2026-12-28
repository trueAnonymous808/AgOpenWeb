// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The map turns and follows as fast on a weak tablet as on a strong one. The camera was eased once per
/// drawn frame: with three frames a second the map went on turning for ten seconds after the tractor had
/// stopped from a U-turn. js/projection.js runs here in node, with frames of the length asked for.
/// </summary>
[TestFixture]
public class CameraEasePageTests
{
    private static readonly int[] Rates = [2, 3, 5, 10, 15, 30, 60];

    [Test]
    public void After_a_turn_the_map_stands_as_soon_with_few_frames_as_with_many()
    {
        // The last 40 degrees of a turn, then the tractor stands: until the map is within a degree of its heading.
        var seconds = Run("""
            pose.heading = 0; frames(1);
            pose.heading = 40 * Math.PI / 180;
            let t = 0;
            while (Math.abs(mapRotation + pose.heading) > Math.PI / 180 && t < 30) { frames(1); t += 1 / rate; }
            return t;
            """);
        Assert.That(seconds[30], Is.InRange(0.3, 1.5), "at the normal rate");
        foreach (var rate in Rates)
            Assert.That(seconds[rate], Is.EqualTo(seconds[30]).Within(1.0 / rate + 0.05), $"at {rate} frames a second");
    }

    [Test]
    public void The_small_swinging_on_the_line_moves_the_map_as_little_at_every_rate()
    {
        // 0.3 degrees to and fro in two seconds, as AutoSteer holds a line: how far the map swings with it.
        var swing = Run("""
            pose.heading = 0; frames(1);
            let most = 0;
            for (let i = 0; i < 20 * rate; i++) {
              pose.heading = 0.3 * Math.sin(Math.PI * i / rate) * Math.PI / 180; frames(1);
              if (i > 10 * rate) most = Math.max(most, Math.abs(mapRotation) * 180 / Math.PI);
            }
            return most;
            """);
        foreach (var rate in Rates.Where(r => r >= 5))
            Assert.That(swing[rate], Is.LessThan(0.15), $"at {rate} frames a second");
    }

    [Test]
    public void The_map_kept_in_place_follows_the_tractor_as_closely_with_few_frames()
    {
        // The Map mode at 12 km/h: how far beyond the safe zone the tractor is when the map moves with it.
        var beyond = Run("""
            cameraMode = 3; pose.e = 0; frames(1);
            for (let i = 0; i < 60 * rate; i++) { pose.e += 12 / 3.6 / rate; frames(1); }
            return pose.e - camE - vw / 2 / pxPerM * AUTO_PAN_SAFE;
            """);
        foreach (var rate in Rates)
            Assert.That(beyond[rate], Is.LessThan(12 / 3.6 / rate + 0.7), $"metres at {rate} frames a second");
    }

    // The value the script returns for each rate of frames.
    private static Dictionary<int, double> Run(string measure)
    {
        string core = Read("js", "core.js"), projection = Read("js", "projection.js");
        var constants = string.Join("\n", Regex.Matches(core, @"^const (EASE_|AUTO_PAN_|ROT_SMOOTH_)[^\r\n]*", RegexOptions.Multiline).Select(m => m.Value));
        var camera = Regex.Match(projection, @"^function applyAutoPan\(.*?^function updateCamera\(.*?^\}", RegexOptions.Singleline | RegexOptions.Multiline);
        Assert.That(camera.Success, Is.True, "js/projection.js: applyAutoPan … updateCamera");
        var script = $$"""
            function measured(rate) {
              {{constants}}
              let camE = 0, camN = 0, cameraMode = 1, mapRotation = 0, viewTurn = 0, _cosRR = 1, _sinRR = 0, now = 1000;
              const vw = 1280, vh = 800, pxPerM = 10, pose = { e: 0, n: 0, heading: 0, speed: 0 };
              const renderPose = () => pose, updatePerspective = () => {};
              {{camera.Value}}
              const frames = n => { for (; n > 0; n--) { now += 1000 / rate; updateCamera(now); } };
              {{measure}}
            }
            process.stdout.write(JSON.stringify(Object.fromEntries([{{string.Join(",", Rates)}}].map(r => [r, measured(r)]))));
            """;
        var values = JsonSerializer.Deserialize<Dictionary<int, double>>(RunNode(script))!;
        TestContext.Out.WriteLine(string.Join("  ", values.Select(v => $"{v.Key}/s: {v.Value:0.00}")));
        return values;
    }

    private static string RunNode(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-camera-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result;
        }
        finally { File.Delete(path); }
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([WwwRoot(), .. parts]));

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
