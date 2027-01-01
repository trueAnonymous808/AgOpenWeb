// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgOpenWeb.Models.Configuration;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The machines on the tilted map (js/machines.js), run under node (Fixtures/machines-test.js): every vehicle, make, kind
/// of implement and heading is drawn whole and where the flat picture lies; seen from above, without a machine's sizes and
/// after an error the flat drawing goes on; make and kind come from the profile, else from its name.
/// </summary>
[TestFixture]
public class MachinesPageTests
{
    private static readonly string Repo = Find();

    [Test]
    public void The_machines_are_drawn_whole_and_the_flat_drawing_stands_in()
    {
        var psi = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(Repo, "Tests", "AgOpenWeb.RemoteServer.Tests", "Fixtures", "machines-test.js"));
        psi.ArgumentList.Add(Path.Combine(Repo, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js", "machines.js"));
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
        string output = p.StandardOutput.ReadToEnd(), error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.That(p.ExitCode, Is.Zero, error);

        var r = JsonDocument.Parse(output).RootElement;
        string[] List(string name) => r.GetProperty(name).EnumerateArray().Select(x => x.GetString()!).ToArray();
        const string flat = "hitch,foot,vehicle,arrow";
        Assert.Multiple(() =>
        {
            Assert.That(List("bad"), Is.EqualTo(new[] { "solid Error: broken" }), "only the error the test makes itself");
            Assert.That(List("ways"), Is.EqualTo(new[] { "tram,sky,arrow,solid" }));
            Assert.That(r.GetProperty("many").GetBoolean(), Is.True);
            Assert.That(List("names"), Is.EqualTo(new[] { "fendt,plough", "johndeere,sprayer", "newholland,seeder", "aog,general", "case,disc", "steyr,cultivator", "steyr,spreader", "steyr,corn", "steyr,powerharrow",
                "steyr,subsoiler", "steyr,planter", "steyr,mulcher", "claas,header", "selfsprayer,sprayer", "selfsprayer,sprayer", "claas,header",
                "valtra,mower", "fendt,plough" }));
            Assert.That(List("makes"), Is.EqualTo(MachineLooks.Vehicles), "the host knows the page's makes");
            Assert.That(List("kinds"), Is.EqualTo(MachineLooks.Tools), "the host knows the page's kinds");
            Assert.That(r.GetProperty("flat").GetString(), Is.EqualTo("tram," + flat));
            Assert.That(r.GetProperty("seen").GetString(), Is.EqualTo("tram,sky,arrow,solid,tool,solid"), "the implement's own opacity");
            Assert.That(r.GetProperty("seenFlat").GetString(), Is.EqualTo("tram,sky,tool,hitch,tool,foot,vehicle,arrow"));
            Assert.That(r.GetProperty("alike").GetString(), Is.EqualTo("tram,sky,arrow,solid,solid"));
            Assert.That(r.GetProperty("unknown").GetString(), Is.EqualTo("tram,sky," + flat));
            Assert.That(r.GetProperty("after").GetString(), Is.EqualTo("tram," + flat));
        });
    }

    // The page's functions are replaced by name: one that is renamed would leave the flat picture under the solid one.
    [Test]
    public void The_drawing_functions_it_replaces_are_there_before_it()
    {
        string www = Path.Combine(Repo, "Shared", "AgOpenWeb.RemoteServer", "wwwroot"), index = File.ReadAllText(Path.Combine(www, "index.html"));
        foreach (var (file, name) in new[] { ("projection", "buildScreenMatrix"), ("projection", "s2w"), ("map-draw", "drawTramLinesSk"), ("map-draw", "drawGroundTextureSk"),
                     ("map-draw", "drawHitchSk"), ("map-draw", "svennArrowSk"), ("map-draw", "vehicleSk"), ("map-layers", "toolFootprintSk") })
        {
            Assert.That(Regex.IsMatch(File.ReadAllText(Path.Combine(www, "js", file + ".js")), $@"^function {name}\(", RegexOptions.Multiline), Is.True, name);
            Assert.That(index.IndexOf($"/js/{file}.js"), Is.InRange(0, index.IndexOf("/js/machines.js")), file);
        }
    }

    private static string Find()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        return dir!.FullName;
    }
}
