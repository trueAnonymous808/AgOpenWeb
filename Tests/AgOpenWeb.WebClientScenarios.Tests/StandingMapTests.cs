// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0
namespace AgOpenWeb.WebClientScenarios.Tests;

/// <summary>A machine that stands with nobody at the screen has its map drawn rarely (js/frame.js), which
/// spares a tablet's battery; a touch, another zoom and moving off bring the full rate back at once.</summary>
[TestFixture, NonParallelizable]
public class StandingMapTests
{
    [Test]
    public async Task The_map_rests_while_the_machine_stands()
    {
        await using var browsers = await Browsers.StartAsync();
        await using var rig = await WebClientRig.StartAsync(Path.Combine(Path.GetTempPath(), "aow-still-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.That(await rig.SetUpJobAsync(), Is.Null);
        var run = new Run(rig, browsers, Path.Combine(Path.GetTempPath(), "aow-still-shots"));
        await using var screen = await run.OpenAsync(new Device("d", "d", 1024, 600, true, false), "tab");
        await screen.WaitReadyAsync();
        await screen.Page.EvaluateAsync("() => { window.drawn = 0; const draw = renderSkia; renderSkia = (c, p) => { drawn++; draw(c, p); }; }");
        async Task<double> PerSecond(string first, int ms)
            => await screen.Page.EvaluateAsync<double>("async ([first, ms]) => { eval(first); drawn = 0; const t = performance.now(); await new Promise(r => setTimeout(r, ms)); return drawn * 1000 / (performance.now() - t); }",
                new object[] { first, ms });

        await Task.Delay(4000);
        double still = await PerSecond("", 3000);
        double touched = await PerSecond("dispatchEvent(new KeyboardEvent('keydown', { key: 'Shift' }))", 1000);
        await Task.Delay(3000);
        double zoomed = await PerSecond("globalThis.zoomer = setInterval(() => { pxPerM *= 1.01; }, 30)", 1000);
        await screen.Page.EvaluateAsync("() => clearInterval(zoomer)");
        double moving = await PerSecond("globalThis.rides = setInterval(() => { if (lastTick) lastTick.speed = 2; }, 5)", 1500);
        await screen.Page.EvaluateAsync("() => clearInterval(rides)");
        TestContext.Out.WriteLine($"draws a second: standing {still:0.0}, touched {touched:0.0}, zoomed {zoomed:0.0}, moving {moving:0.0}");
        Assert.That(still, Is.InRange(2, 6.5));
        foreach (double rate in new[] { touched, zoomed, moving }) Assert.That(rate, Is.GreaterThan(still * 2));
    }
}
