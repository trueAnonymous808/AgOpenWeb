// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// Urdu is written from right to left, its numbers and units from left to right. Left to itself the browser showed the
/// change "0.10° → 0.35°" the other way round, the minus of "-0.35°" behind it and the "cm" of "12 cm" on the far side of the
/// words. The page's own i18n.js runs in node on a page of a few texts; ⟦ ⟧ stand for the marks that keep a piece in order.
/// </summary>
[TestFixture]
public class RightToLeftTextTests
{
    private const string Page = """
        const texts = {
          'Roll zero': 'رول زیرو', 'Width {w}': 'چوڑائی {w}', 'Worse in the simulation ({old} → {new} cm)': 'سمیولیشن میں بدتر ({old} → {new} cm)', 'Save': 'محفوظ کریں',
        };
        globalThis.Node = { TEXT_NODE: 3, ELEMENT_NODE: 1 };
        globalThis.NodeFilter = { SHOW_TEXT: 4, SHOW_ELEMENT: 1 };
        globalThis.localStorage = { getItem: () => null, setItem() {} };
        globalThis.dispatchEvent = () => {};
        globalThis.Event = class {};
        globalThis.fetch = async () => ({ ok: true, json: async () => texts });
        const parent = { tagName: 'DIV', closest: () => null };
        const nodes = [];
        const add = text => nodes.push({ nodeType: 3, nodeValue: text, parentElement: parent });
        globalThis.MutationObserver = class { constructor(f) { globalThis.again = () => f(nodes.map(target => ({ type: 'characterData', target }))); } observe() {} disconnect() {} };
        let at = 0;
        globalThis.document = { documentElement: {}, body: { nodeType: 1, getAttribute: () => null, tagName: 'BODY', closest: () => null },
          createTreeWalker: () => { at = 0; return { nextNode: () => nodes[at++] ?? null }; } };
        const show = () => nodes.map(n => n.nodeValue.replace(/\u2066/g, '⟦').replace(/\u2069/g, '⟧')).join('\n');

        """;

    private const string Texts = """

        add(tr('Width {w}', { w: '12 cm' }));
        add(tr('Worse in the simulation ({old} → {new} cm)', { old: '1.2', new: '3.4' }));
        add('✓ ' + texts['Roll zero'] + ': -0.35° → 0.10°   ·   ' + texts['Save'] + ' 7.5 km/h, UM982');
        add('-0.35° → 0.10°');
        add(texts['Roll zero'] + ' \u2066A → B, 5 cm\u2069');
        add('Save');

        """;

    [Test]
    public void A_measure_in_a_right_to_left_text_stays_in_order()
    {
        string run = Node(Page + I18nJs() + Texts + """
            (async () => {
              await I18n.setLanguage('ur');
              const once = show();
              again(); again();
              process.stdout.write(once + '\n' + (show() === once ? 'stays' : show()));
            })();
            """);
        Assert.That(run, Is.EqualTo("""
            چوڑائی ⟦12 cm⟧
            سمیولیشن میں بدتر (⟦1.2 → 3.4 cm⟧)
            ✓ رول زیرو: ⟦-0.35° → 0.10°⟧   ·   محفوظ کریں ⟦7.5 km/h⟧, UM982
            -0.35° → 0.10°
            رول زیرو ⟦A → B, 5 cm⟧
            محفوظ کریں
            stays
            """.Replace("\r\n", "\n")));
    }

    [Test]
    public void Other_languages_get_no_marks()
    {
        string run = Node(Page + I18nJs() + Texts + """
            (async () => { await I18n.setLanguage('de'); const own = show().replace('⟦A → B, 5 cm⟧', 'its own'); process.stdout.write(/[⟦⟧]/.test(own) || !own.includes('its own') ? own : 'none'); })();
            """);
        Assert.That(run, Is.EqualTo("none"));
    }

    private static string I18nJs()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return File.ReadAllText(Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "i18n.js"));
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-rtl-" + Guid.NewGuid().ToString("N") + ".js");
        File.WriteAllText(path, script);
        try
        {
            var start = new ProcessStartInfo("node") { RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = System.Text.Encoding.UTF8, CreateNoWindow = true };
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
}
