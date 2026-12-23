// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The track gap wizard's sum (js/track-gap.js), run under node: whatever puts the tractor beside its line, the
/// gap measured after a drive both ways gives the antenna offset that puts it on the line.
/// </summary>
[TestFixture]
public class TrackGapPageTests
{
    // The host takes the offset to the right off the antenna's place (AntennaToPivotTransform), and AutoSteer keeps
    // the result on the line: the middle of the tractor then runs (set - real) to the right of it, both ways.
    [TestCase(0.0, 0.12)]
    [TestCase(0.0, -0.12)]
    [TestCase(0.30, 0.25)]
    [TestCase(-0.50, 0.02)]
    [TestCase(0.05, 0.05)]
    public void The_gap_of_a_drive_both_ways_gives_the_real_offset(double set, double real)
    {
        double right = set - real;
        double mark = right, hitchBack = -right;       // north, then south: across the line, east positive
        double gapCm = Math.Abs(mark - hitchBack) * 100;
        bool markLeft = mark > hitchBack;              // looking south, east is on the left
        Assert.That(Offset(set, gapCm, markLeft), Is.EqualTo(real).Within(0.0011));
    }

    private static double Offset(double set, double gapCm, bool markLeft)
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        var js = File.ReadAllText(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", "track-gap.js"));
        var file = Path.Combine(Path.GetTempPath(), $"track-gap-{Guid.NewGuid():N}.js");
        File.WriteAllText(file, js + FormattableString.Invariant($"\nprocess.stdout.write(String(trackGapOffset({set}, {gapCm}, {(markLeft ? "true" : "false")})));"));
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
            return double.Parse(output, CultureInfo.InvariantCulture);
        }
        finally { File.Delete(file); }
    }
}
