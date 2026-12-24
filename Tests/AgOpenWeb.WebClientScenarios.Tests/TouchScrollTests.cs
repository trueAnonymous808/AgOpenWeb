// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using Microsoft.Playwright;

namespace AgOpenWeb.WebClientScenarios.Tests;

/// <summary>A finger that drags a window to scroll it changes no setting and opens no keyboard, whatever
/// it started on; a tap still does both, and a button that repeats while held still repeats
/// (js/touch-press.js). Real touches through the browser's own input.</summary>
[TestFixture, NonParallelizable]
public class TouchScrollTests
{
    /// <summary>Every kind of thing a finger can start on in the windows that scroll, each in its middle.</summary>
    private const string Targets = @"p => { const box = document.querySelector(p), seen = {}, out = [];
        for (const el of box.querySelectorAll('button, input, select, .as-valedit, label')) {
          if (el.closest('.ln-hdr')) continue;
          const kind = el.tagName + '.' + (el.type || '') + '.' + el.className.split(' ')[0];
          if ((seen[kind] = (seen[kind] || 0) + 1) > 2) continue;
          el.scrollIntoView({ block: 'center' });
          const r = el.getBoundingClientRect(), x = r.left + r.width / 2, y = r.top + r.height / 2;
          if (!r.width || !el.contains(document.elementFromPoint(x, y))) continue;
          if (!el.id) el.id = 'tst-' + kind.replace(/\W/g, '') + out.length + p.slice(1);
          out.push(el.id); }
        return out; }";

    [Test]
    public async Task A_finger_that_scrolls_presses_nothing()
    {
        await using var browsers = await Browsers.StartAsync();
        await using var rig = await WebClientRig.StartAsync(Path.Combine(Path.GetTempPath(), "aow-touch-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.That(await rig.SetUpJobAsync(), Is.Null);
        var run = new Run(rig, browsers, Path.Combine(Path.GetTempPath(), "aow-touch-shots"));
        await using var screen = await run.OpenAsync(new Device("d", "d", 1024, 600, true, false), "tab");
        await screen.WaitReadyAsync();
        var page = screen.Page;
        var cdp = await screen.Context.NewCDPSessionAsync(page);
        async Task Touch(string type, params (double X, double Y)[] at) => await cdp.SendAsync("Input.dispatchTouchEvent",
            new Dictionary<string, object> { ["type"] = type, ["touchPoints"] = at.Select(p => new Dictionary<string, object> { ["x"] = p.X, ["y"] = p.Y }).ToArray() });
        async Task<(double X, double Y)> Middle(string id)
        {
            var r = await page.EvaluateAsync<JsonElement>(@"id => { const el = document.getElementById(id); el.scrollIntoView({ block: 'center' });
                const r = el.getBoundingClientRect(); return { x: r.left + r.width / 2, y: r.top + r.height / 2 }; }", id);
            return (r.GetProperty("x").GetDouble(), r.GetProperty("y").GetDouble());
        }

        // The on-screen keyboard on, and every command the page sends written down.
        await page.EvaluateAsync(@"() => { transport.send('config.set|display.keyboardEnabled:1');
            window.sent = []; const send = transport.send; transport.send = function (m) {
              if (!/^(control|presence|diag|client|camera|ping)/.test(String(m))) sent.push(String(m)); return send.apply(this, arguments); }; }");
        await page.WaitForFunctionAsync("() => config && config.display && config.display.keyboardEnabled");

        var wrong = new List<string>();
        int tried = 0;
        foreach (string panel in new[] { "#screenalerts", "#vehiclecfg", "#toolcfg", "#autosteercfg", "#appsettings" })
        {
            bool there = await page.EvaluateAsync<bool>("p => { lnCloseAll(); const el = document.querySelector(p); if (el) el.classList.add('open'); return !!el; }", panel);
            if (!there) { wrong.Add(panel + " is not in the page"); continue; }
            await Task.Delay(300);
            foreach (string id in await page.EvaluateAsync<string[]>(Targets, panel))
            {
                var (x, y) = await Middle(id);
                await page.EvaluateAsync("() => { sent.length = 0; }");
                await Touch("touchStart", (x, y));
                for (int i = 1; i <= 6; i++) { await Touch("touchMove", (x, y - 15 * i)); await Task.Delay(12); }
                await Touch("touchEnd");
                await Task.Delay(60);
                tried++;
                string did = await page.EvaluateAsync<string>("() => sent.join(' ') + (document.getElementById('osk').hidden ? '' : ' keyboard')");
                if (did.Trim().Length > 0) wrong.Add($"{panel} {id}: {did}");
                await page.EvaluateAsync("p => { if (document.activeElement) document.activeElement.blur(); OSK.close(); closeDialog(); document.querySelector(p).classList.add('open'); }", panel);
            }
        }
        Assert.That(wrong, Is.Empty, $"of {tried} drags");
        Assert.That(tried, Is.GreaterThan(25));

        // Taps and holds still work.
        await page.EvaluateAsync("() => { lnCloseAll(); document.getElementById('screenalerts').classList.add('open'); sent.length = 0; document.querySelector('[data-key=\"display.gridVisible\"]').id = 'tst-grid'; }");
        var g = await Middle("tst-grid");
        await Touch("touchStart", g); await Task.Delay(700); await Touch("touchEnd"); await Task.Delay(200);
        Assert.That(await page.EvaluateAsync<string>("() => sent.join(' ')"), Does.Contain("display.gridVisible"), "a slow tap on a switch");

        // The grid along the guidance line, and north again.
        foreach (string how in new[] { "line", "" })
        {
            await Touch("touchStart", await Middle("sv-grid-line")); await Task.Delay(60); await Touch("touchEnd"); await Task.Delay(200);
            Assert.That(await page.EvaluateAsync<string>("() => ScreenView.grid.how"), Is.EqualTo(how));
        }

        await page.EvaluateAsync(@"() => { lnCloseAll(); const p = document.getElementById('autosteercfg'); p.classList.add('open'); sent.length = 0;
            const s = [...p.querySelectorAll('.cfg-slider[data-fmt]')].find(e => e.offsetParent && Number(e.value) < Number(e.max) - 5 * Number(e.step || 1));
            s.nextElementSibling.id = 'tst-plus'; s.id = 'tst-slider'; window.slider = s; window.was = Number(s.value);
            p.querySelector('.cfg-ro[data-for=""' + s.dataset.key + '""]').id = 'tst-value'; }");
        await Task.Delay(300);
        var plus = await Middle("tst-plus");
        await Touch("touchStart", plus); await Task.Delay(1300); await Touch("touchEnd"); await Task.Delay(200);
        Assert.That(await page.EvaluateAsync<double>("() => (Number(slider.value) - was) / Number(slider.step || 1)"), Is.GreaterThan(2.5), "a held + keeps counting");
        Assert.That(await page.EvaluateAsync<int>("() => sent.length"), Is.EqualTo(1), "and is sent once, on release");

        await page.EvaluateAsync("() => { window.was = Number(slider.value); sent.length = 0; }");
        var sl = await Middle("tst-slider");
        await Touch("touchStart", sl);
        for (int i = 1; i <= 6; i++) { await Touch("touchMove", (sl.X + 8 * i, sl.Y)); await Task.Delay(12); }
        await Touch("touchEnd"); await Task.Delay(200);
        Assert.That(await page.EvaluateAsync<int>("() => sent.length"), Is.EqualTo(1), "a slider slid by a finger is sent");

        var v = await Middle("tst-value");
        await Touch("touchStart", v); await Task.Delay(60); await Touch("touchEnd"); await Task.Delay(300);
        Assert.That(await page.EvaluateAsync<bool>("() => !document.getElementById('osk').hidden"), Is.True, "a tap on a value opens the keyboard");
        await page.EvaluateAsync("() => transport.send('config.set|display.keyboardEnabled:0')");
    }
}
