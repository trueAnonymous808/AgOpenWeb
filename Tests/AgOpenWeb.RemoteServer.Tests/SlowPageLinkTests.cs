// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// A page that stands still for some seconds (a weak tablet while its operator types a name): its timers and the host's
/// frames wait. Its watchdog ran first, took its own standstill for a dead link and gave a sound one up, and what had been
/// typed went nowhere without a word (web client harness on a slow machine, X1 to X4: "Create Field" made no field). The
/// deadman had tripped too, with the operator at the keys (R1, B5: a name and a width the host did not take).
/// </summary>
[TestFixture]
public class SlowPageLinkTests
{
    private const string World = """
        let now = 1000; Date.now = () => now;
        const intervals = [], timeouts = [], said = [], listeners = {};
        globalThis.setInterval = f => { intervals.push(f); };
        globalThis.setTimeout = (f, ms) => { timeouts.push(f); };
        globalThis.window = globalThis; globalThis.location = { protocol: 'http:', host: 'x' };
        globalThis.document = { hidden: false, addEventListener() {} };
        globalThis.addEventListener = (type, f) => (listeners[type] ??= []).push(f);
        globalThis.sessionStorage = { getItem: () => 'screen', setItem() {} };
        class Sock { constructor() { this.readyState = 1; this.sent = []; Sock.last = this; Sock.made = (Sock.made || 0) + 1; }
          send(t) { this.sent.push(t); } close() { this.readyState = 3; } }
        Sock.OPEN = 1; Sock.CONNECTING = 0; globalThis.WebSocket = Sock;
        const tickFrame = () => ({ data: new Uint8Array([2]).buffer });
        """;

    private static readonly string Link = World + "\n" + Read("transport.js") + """

        const link = RemoteTransport.create({ onNotSent: cmd => said.push('not sent ' + cmd) });
        link.start();
        const sock = Sock.last, watch = () => intervals.forEach(f => f());
        const pass = ms => { for (let end = now + ms; now < end;) { now += 200; watch(); } };
        sock.onopen(); sock.onmessage(tickFrame()); watch();
        """;

    [Test]
    public void A_page_that_stood_still_reads_what_waits_before_it_judges_the_link()
    {
        Assert.That(RunNode(Link + """
            now += 5300; watch();                                   // the page's own pause
            sock.onmessage(tickFrame()); now += 200; watch();       // what the host sent meanwhile
            link.send('field.create');
            process.stdout.write(`${sock.readyState} ${sock.sent.at(-1)} ${said.length}`);
            """), Is.EqualTo("1 field.create 0"));
    }

    /// <summary>A pause right after another, with the host heard between them: the link was proven sound, and the second
    /// pause is spared as well (R6 on a slow machine: a typed name went nowhere, with nothing wrong with the link).</summary>
    [Test]
    public void A_second_pause_right_after_the_first_gives_no_sound_link_up()
    {
        Assert.That(RunNode(Link + """
            now += 1300; watch(); now += 100; sock.onmessage(tickFrame());
            now += 5300; watch(); now += 100; sock.onmessage(tickFrame());
            now += 5300; watch(); now += 100; sock.onmessage(tickFrame()); now += 100; watch();
            link.send('track.rename|0,East');
            process.stdout.write(`${sock.readyState} ${sock.sent.at(-1)} ${said.length}`);
            """), Is.EqualTo("1 track.rename|0,East 0"));
    }

    [Test]
    public void A_dead_link_is_given_up_as_before([Values] bool afterAPause)
    {
        Assert.That(RunNode(Link + (afterAPause ? "now += 5300; watch(); now += 200; watch();" : "pass(2400); const before = sock.readyState; pass(400);") + """

            link.send('field.create');
            process.stdout.write(`${sock.readyState} ${said}`);
            """), Is.EqualTo("3 not sent field.create"));
    }

    /// <summary>So slow that every look comes late: a dead link is still found, at the second look.</summary>
    [Test]
    public void A_page_that_is_always_late_still_finds_a_dead_link()
    {
        Assert.That(RunNode(Link + "for (let i = 0; i < 4; i++) { now += 1500; watch(); } process.stdout.write(String(sock.readyState));"), Is.EqualTo("3"));
    }

    [Test]
    public void Every_key_and_press_tells_the_host_somebody_is_there_and_what_cannot_be_sent_is_said()
    {
        var presence = Regex.Match(Read("js", "control.js"), @"\nlet presenceSentAt = 0;.*?\nfunction sayNotSent.*?\n\}\n", RegexOptions.Singleline);
        Assert.That(presence.Success, Is.True);
        Assert.That(RunNode(World + """

            let iHoldControl = true; const sent = [];
            const transport = { send: cmd => sent.push(cmd) };
            const tr = (s, v) => v?.reason ? s.replace('{reason}', v.reason) : s, showToast = m => said.push(m);
            """ + presence.Value + """
            for (let i = 0; i < 10; i++) { now += 450; listeners.keydown.forEach(f => f()); }   // 4.5 s of typing, no timer ran
            const typed = sent.length;
            sayNotSent('control.presence'); sayNotSent('track.rename|0,North');
            now += 5000; sayNotSent('sim.speed|3');                                               // nobody pressed anything
            process.stdout.write(`${typed} ${sent[0]} | ${said}`);
            """), Is.EqualTo("10 control.presence | Not sent: No connection to AgOpenWeb"));
    }

    private static string RunNode(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-slowpage-" + Guid.NewGuid().ToString("N") + ".js");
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
