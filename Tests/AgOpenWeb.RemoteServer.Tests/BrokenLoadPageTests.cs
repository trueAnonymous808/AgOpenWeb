// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The page loads some 300 files, 7 MB of them the map drawer's. With the WiFi gone for three seconds meanwhile the map
/// stayed black for good (the buttons worked), or the page without half of its scripts, and pictures were missing until somebody
/// loaded it again. Now what broke off is asked for again. The page's own scripts run in node, their waits written down.
/// </summary>
[TestFixture]
public class BrokenLoadPageTests
{
    private const string Waits = """
        const said = [], waits = [], real = setTimeout;
        globalThis.setTimeout = (f, ms, ...a) => { waits.push(ms); return real(f, 0, ...a); };
        const settle = () => new Promise(r => real(r, 600));

        """;

    // The page's first script, and what it finds: a program that answers after two refusals, and the browser's own things.
    private static string Page() => Waits + """
        const on = {}, kept = {};
        globalThis.addEventListener = (type, f) => { on[type] = f; };
        globalThis.document = { readyState: 'loading' };
        globalThis.location = { reload() { said.push('loaded anew'); } };
        globalThis.sessionStorage = { getItem: k => kept[k] ?? null, setItem(k, v) { kept[k] = String(v); } };
        let refusals = 2;
        globalThis.fetch = async () => { if (refusals-- > 0) throw new TypeError('Failed to fetch'); return { ok: true }; };
        const broke = (tagName, more) => on.error({ target: { tagName, getAttribute() { return this.src; }, ...more } });

        """ + Regex.Match(Read("index.html"), @"<script>\n(.*?)</script>", RegexOptions.Singleline).Groups[1].Value;

    [Test]
    public void Without_one_of_its_scripts_the_page_is_loaded_anew_once_the_program_answers()
    {
        Assert.That(Node(Page() + """

            (async () => { broke('SCRIPT', { src: '/js/bars.js' }); broke('SCRIPT', { src: '/js/tracks.js' }); await settle(); console.log(said.join(), waits.join(), kept.anew); })();
            """), Is.EqualTo("loaded anew 1000,1000 1"));
        Assert.That(Node(Page() + """

            (async () => { broke('LINK', { rel: 'stylesheet' }); await settle(); console.log(said.join()); })();
            """), Is.EqualTo("loaded anew"));
    }

    [Test]
    public void It_is_not_loaded_anew_for_ever_nor_for_anything_else()
    {
        Assert.That(Node(Page() + """

            (async () => {
              kept.anew = '10'; broke('SCRIPT', {}); await settle();                       // something keeps that file out
              kept.anew = '0'; broke('LINK', { rel: 'manifest' }); on.error({ target: globalThis }); await settle();
              document.readyState = 'complete'; broke('SCRIPT', {}); await settle();       // somebody is working with it
              kept.anew = '3'; on.load(); console.log(said.length, kept.anew);
              sessionStorage.getItem = () => { throw new Error('no storage'); }; document.readyState = 'loading'; broke('SCRIPT', {}); await settle();
              console.log(said.length);
            })();
            """), Is.EqualTo("0 0\n0"));
    }

    [Test]
    public void A_picture_that_broke_off_is_asked_for_again_ever_more_seldom()
    {
        Assert.That(Node(Page() + """

            (async () => {
              const asked = [], img = { tagName: 'IMG', at: '/icons/Menu.png', getAttribute() { return this.at; }, set src(v) { asked.push(v); if (asked.length < 8) on.error({ target: img }); } };
              on.error({ target: img }); await settle();
              const n = asked.length; img.at = '/icons/Other.png'; on.error({ target: img }); img.at = '/icons/Third.png'; await settle();   // another one by then
              broke('IMG', { src: '/backpic.png' }); await settle();
              console.log(n, asked.length, waits.join());
            })();
            """), Is.EqualTo("8 8 1000,2000,4000,8000,16000,30000,30000,30000,30000"));
    }

    [Test]
    public void The_map_drawer_is_loaded_again_until_it_is_there()
    {
        string load = Regex.Match(Read("js", "frame.js"), @"const CK_FILE = .*?\n\}\n", RegexOptions.Singleline).Value;
        Assert.That(load, Does.Contain("function loadCanvasKit"));
        Assert.That(Node(Waits + """
            let CK, skSurface, ckStatus, left = 6;
            const buildSkPaints = () => said.push('paints'), recreateSkSurface = () => { skSurface = {}; };
            const CanvasKitInit = o => left-- > 0 ? Promise.reject(new Error('Aborted')) : Promise.resolve({ file: o.locateFile('canvaskit.wasm') });

            """ + load + """

            (async () => { loadCanvasKit(500); await settle(); console.log(ckStatus, said.join(), CK.file.replace(/=.*/, ''), waits.join()); })();
            """), Is.EqualTo("ready (Skia WebGL) paints /vendor/canvaskit.wasm?v 500,1000,2000,4000,5000,5000"));
    }

    [Test]
    public void The_kept_map_drawer_is_named_by_its_content()
    {
        string sum = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(WwwRoot(), "vendor", "canvaskit.wasm")))).ToLowerInvariant();
        Assert.That(Read("js", "frame.js"), Does.Contain($"const CK_FILE = '?v={sum[..8]}';"),
            "another canvaskit.wasm needs its own name in js/frame.js: browsers keep the one they have");
    }

    [Test]
    public void The_words_of_the_language_are_asked_for_again()
    {
        Assert.That(Node(Waits + """
            globalThis.Node = { TEXT_NODE: 3, ELEMENT_NODE: 1 }; globalThis.NodeFilter = { SHOW_TEXT: 4, SHOW_ELEMENT: 1 };
            globalThis.localStorage = { getItem: () => null, setItem() {} }; globalThis.dispatchEvent = () => {}; globalThis.Event = class {};
            globalThis.MutationObserver = class { observe() {} disconnect() {} };
            globalThis.document = { documentElement: {}, body: { nodeType: 1, tagName: 'BODY', getAttribute: () => null, closest: () => null }, createTreeWalker: () => ({ nextNode: () => null }) };
            let refusals = 2;
            globalThis.fetch = async () => { if (refusals-- > 0) throw new TypeError('Failed to fetch'); return { ok: true, json: async () => ({ Save: 'Speichern' }) }; };

            """ + Read("i18n.js") + """

            (async () => { await I18n.setLanguage('de'); console.log(I18n.text('Save'), waits.join()); })();
            """), Is.EqualTo("Speichern 1000,1000"));
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-load-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            start.ArgumentList.Add(path);
            Process p;
            try { p = Process.Start(start)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Ignore("node is not installed"); throw; }
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEnd();
            Assert.That(p.WaitForExit(30_000), Is.True, "node did not finish");
            Assert.That(p.ExitCode, Is.Zero, stderr);
            return stdout.Result.Trim();
        }
        finally { File.Delete(path); }
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([WwwRoot(), .. parts])).Replace("\r\n", "\n");

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
