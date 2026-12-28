// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.Json;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The report of a fault goes to the program's own page on GitHub, which anybody can read (<c>js/app-menu.js</c>, run in node): the
/// form's address holds what was typed, the version and the machine, nothing of where it is or who drives it, and is never
/// longer than GitHub and a phone's camera can take. The QR code (<c>js/qr.js</c>) is the one another program makes.
/// </summary>
[TestFixture]
public class BugReportPageTests
{
    private const string Page = """
        const el = { 'br-title': { value: 'Áttekerés a táblavégen' }, 'br-desc': { value: 'A forduló után\nnem állt vissza a nyomra & 100% + #1 "idézet"' } };
        const document = { getElementById: id => el[id] }, tr = (k, p) => k.replace(/{(\w+)}/g, (_, n) => p[n]), innerWidth = 1280, innerHeight = 800;
        const appInfo = { version: '26.12.28.2', gitHash: '2209c3f3', system: 'Debian GNU/Linux 13 X64', currentLanguage: 'hu',
          directories: [{ name: 'Fields', path: '/home/SECRET/Fields' }], logs: [{ message: 'SECRET' }] };
        let config = { vehicle: { name: 'SECRET', type: 0, wheelbase: 2.5, antennaPivot: 0.6, antennaHeight: 3, antennaOffset: -0.05 }, gps: { ntripUser: 'SECRET' },
          tool: { totalWidth: 6, isSectionsNotZones: true, numSections: 4, zones: 0, offset: 0 }, uturn: { radius: 8, distanceFromBoundary: -2 },
          autosteer: { steerMethod: 6, autoTune: true, proportionalGain: 40, minPwm: 10, maxPwm: 200, countsPerDegree: 100 } };
        const fill = most => { const { url, whole } = brUrl(most), q = new URL(url).searchParams;
          return { host: new URL(url).host + new URL(url).pathname, length: url.length, whole, title: q.get('title'), description: q.get('description'), details: q.get('details'), all: decodeURIComponent(url) }; };
        const out = x => process.stdout.write(JSON.stringify(x));
        """;

    [Test]
    public void The_form_is_filled_in_with_what_was_typed_and_the_machine_and_nothing_else()
    {
        var got = Js("out(fill(4500));");
        Assert.Multiple(() =>
        {
            Assert.That(got.GetProperty("host").GetString(), Is.EqualTo("github.com/trueAnonymous808/AgOpenWeb/issues/new"));
            Assert.That(got.GetProperty("title").GetString(), Is.EqualTo("Áttekerés a táblavégen"));
            Assert.That(got.GetProperty("description").GetString(), Is.EqualTo("A forduló után\nnem állt vissza a nyomra & 100% + #1 \"idézet\""));
            Assert.That(got.GetProperty("details").GetString()!.Split('\n'), Is.EqualTo(new[]
            {
                "Program: 26.12.28.2 (2209c3f3)", "System: Debian GNU/Linux 13 X64", "Language: hu", "Screen: 1280 x 800",
                "Machine: tractor, wheelbase 2.5 m, antenna 0.6 m ahead, 3 m high, -0.05 m aside",
                "Implement: 6 m, 4 sections, offset 0 m",
                "Steering: Automatic, automatic tuning, gain 40, PWM 10 to 200, counts per degree 100",
                "U-turn: radius 8 m, distance from boundary -2 m",
            }));
            Assert.That(got.GetProperty("all").GetString(), Does.Not.Contain("SECRET"));
        });
    }

    [TestCase(1273)]
    [TestCase(4500)]
    public void A_long_description_is_cut_where_it_no_longer_fits(int most)
    {
        var got = Js($"el['br-title'].value = 'ű'.repeat(400); el['br-desc'].value = '🚜 őrült '.repeat(2000); config = null; out(fill({most} + 720));");
        Assert.Multiple(() =>
        {
            Assert.That(got.GetProperty("length").GetInt32(), Is.InRange(most + 720 - 13, most + 720));
            Assert.That(got.GetProperty("whole").GetBoolean(), Is.False);
            Assert.That(got.GetProperty("description").GetString(), Does.StartWith("🚜 őrült 🚜").And.EndsWith(" [...]").And.Not.Contain("\uFFFD"));
        });
    }

    [Test]
    public void The_longest_machine_and_title_leave_the_code_room_for_a_description()
    {
        var got = Js("el['br-title'].value = 'A'.repeat(60); el['br-desc'].value = 'x'.repeat(3000); out(fill(QR_MOST_BYTES));");
        Assert.That(got.GetProperty("description").GetString()!.Length, Is.GreaterThan(250));
        Assert.That(got.GetProperty("length").GetInt32(), Is.LessThanOrEqualTo(1273));
    }

    // The squares' SHA-256: equal to those of the qrcode-terminal package for these texts and masks (all versions and masks compared 2026-12-28).
    [TestCase(1, 0, 21, "849e2ea9796dc54d")]
    [TestCase(17, 1, 21, "a0bd27b80ad3136c")]
    [TestCase(100, 2, 37, "6f6a2320d245a504")]
    [TestCase(106, 3, 37, "b2107f59a25dd1f4")]
    [TestCase(300, 4, 61, "f49d599b196c8c00")]
    [TestCase(858, 5, 97, "2fea04a54e26fb9d")]
    [TestCase(1000, 6, 105, "d92309839d51b346")]
    [TestCase(1273, 7, 117, "b66da8c48c5417b8")]
    public void The_code_is_the_standards(int length, int mask, int size, string squares)
    {
        var got = Js($$"""
            const t = [...Array({{length}})].map((_, i) => String.fromCharCode(33 + (i * i * 7 + i * 13) % 90)).join(''), q = qrModules(t, {{mask}});
            out({ size: q.length, squares: require('crypto').createHash('sha256').update(q.map(r => r.join('')).join('/')).digest('hex').slice(0, 16) });
            """);
        Assert.That((got.GetProperty("size").GetInt32(), got.GetProperty("squares").GetString()), Is.EqualTo((size, squares)));
    }

    [Test]
    public void A_text_too_long_for_the_code_gives_none() =>
        Assert.That(Js("out({ none: qrModules('x'.repeat(QR_MOST_BYTES + 1)) === null });").GetProperty("none").GetBoolean());

    private static JsonElement Js(string script)
    {
        string js = File.ReadAllText(Path.Combine(WwwRoot(), "js", "app-menu.js")).ReplaceLineEndings("\n");
        int from = js.IndexOf("const BR_ISSUES", StringComparison.Ordinal), to = js.IndexOf("let brQrTimer", StringComparison.Ordinal);
        return JsonDocument.Parse(Node(File.ReadAllText(Path.Combine(WwwRoot(), "js", "qr.js")) + Page + "\n" + js[from..to] + script)).RootElement;
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-bug-report-" + Guid.NewGuid().ToString("N") + ".js");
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
