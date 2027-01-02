// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.WebClientScenarios.Tests;

/// <summary>
/// X: the section bar and the section master buttons the operator's way, read where a machine
/// module reads them (the section bits of PGN 254): one section's button tapped round Off, Auto,
/// On, Off at 8 km/h; the master Auto on fresh ground and back over the strip it just covered;
/// Manual over the same strip. The careless operator puts a section On by hand and then switches
/// the master off.
/// </summary>
public static class SectionBarFlows
{
    public const string Group = "X: section bar";
    private const int Slot = 6;
    private const string Field = "Flows Sections";

    public static async Task RunAsync(Run run)
    {
        await Flow(run, "X1", "One section's button", "Careful operator at 8 km/h, master off: section 3's button tapped once (Auto), again (On), again (Off).", OneSectionAsync);
        await Flow(run, "X2", "Auto on fresh ground and over the strip it covered", "Master Auto, 40 m at 8 km/h; then back to the start of that strip and over it again.", AutoOverlapAsync);
        await Flow(run, "X3", "Manual over covered ground", "Master Manual over the covered strip, then Manual off.", ManualAsync);
        await Flow(run, "X4", "A section On by hand, then the master off", "Careless operator at 8 km/h: master Auto, section 5 tapped to On by hand, then master Auto off.", MasterOffAsync);
        await Flow(run, "X5", "An implement's terminal on a cable", "The terminal's port picked and switched on under COM ports; section 3 on, shut at the terminal and opened there again; the cable pulled and plugged in; the line switched off.", TerminalAsync);
        await Flow(run, "X6", "The rate at an implement's terminal", "A terminal that takes a rate picked under COM ports; its rate shown, another one typed in, one far off asked about first, one it does not take told.", RateAsync);
        await Flow(run, "X7", "The implement's own window", "The terminal and its port found by themselves; its window opened, the rate stepped up with a few taps, a section tapped, Auto and Stop, and the window on a tablet, a phone upright and a phone lying down in two languages.", WindowAsync);
    }

    private static Task Flow(Run run, string code, string title, string story, Func<FlowOp, Task> body)
        => run.ScenarioAsync(Group, code, title, story, async s =>
        {
            await using var op = await FlowOp.OpenAsync(run, s);
            if (op == null) return;
            if (!await FlowFields.EnsureOpenAsync(op, Slot, Field)) { s.Harness("the section field could not be opened"); return; }
            await op.ToldAsync(); op.HostSaid();
            await body(op);
            await op.StopAsync();
            await op.Rig.RunAsync(() =>
            {
                var vm = op.Rig.Vm;
                if (vm.IsAutoSteerEngaged) vm.ToggleAutoSteerCommand?.Execute("scenario end");
                if (vm.IsSectionMasterOn) vm.ToggleSectionMasterCommand?.Execute(null);
                if (vm.IsManualSectionMode) vm.ToggleManualModeCommand?.Execute(null);
                op.Rig.Sections.SetAllSections(SectionButtonState.Off);
            });
        }, onTheRunsLine: false);

    // ------------------------------------------------------------------ X5

    private static async Task TerminalAsync(FlowOp op)
    {
        var q = WebClientRig.Terminal;
        const string Row = "[...document.querySelectorAll('#am-rows .am-row')].find(r => r.classList.contains('wide'))";
        const string Cells = "document.querySelector('#sectionbar .sec-iso[data-of=terminal]')";

        async Task<bool> ComPortsAsync()
        {
            await op.CloseAllAsync();
            return await op.OpenMenuAsync("ln-network", "networkio", "AgIO") && await op.TapAsync("#nio-com", "COM ports")
                && await op.SeeAsync($"!!{Row}") && await op.PageAsync<bool>($"() => {{ {Row}.id = 'x5row'; [{Row}.querySelectorAll('select')[0].id, {Row}.querySelectorAll('select')[1].id] = ['x5kind', 'x5port']; return true; }}");
        }
        async Task Check(bool ok, string tag, string good, string bad)
        {
            if (ok) { op.S.Ok(good); return; }
            op.S.Step($"the terminal: {q.Sections}, orders {string.Join(" ", q.Orders.TakeLast(4))}; the buttons {string.Join(",", await HostButtonsAsync(op))}; said: {string.Join(" | ", op.HostSaid())}");
            op.S.Problem(Severity.Bug, tag, bad);
        }

        if (!await OnLineAsync(op, 60, 0)) return;
        await Check(q.Opened == 0, "TERMINAL-UNASKED", "nobody has touched the port", "the implement's port was opened before it was picked");
        if (!await ComPortsAsync()) { op.S.Problem(Severity.Bug, "TERMINAL-NO-LINE", "COM ports has no line for the implement's terminal"); return; }
        if (!await op.SelectAsync("#x5kind", "Rauch QUANTRON-E2 (TUVR) – seen working by others", "the terminal") || !await op.SelectAsync("#x5port", "COM7", "the implement's port") || !await op.TapAsync("#x5row button", "On")) return;
        await Check(await op.SeeAsync($"{Row}.querySelector('.nio-dot').style.background.replace(/ /g, '') === 'rgb(34,197,94)'", 6000), "TERMINAL-NOT-GREEN", "the line is green", "the implement's line does not turn green");
        await op.CloseAllAsync();

        await op.Rig.SetSpeedAsync(8);
        if (!await TapSectionAsync(op, 2, SectionButtonState.Auto, "section 3's button") || !await TapSectionAsync(op, 2, SectionButtonState.On, "section 3's button again")) return;
        await Check(await op.HostAsync(() => q.Sections == "00100000"), "TERMINAL-NOT-OPEN", "the implement opens section 3", "section 3 is on and the implement does not open it, and no other");
        await Check(await op.SeeAsync($"(c => !!c && !c.classList.contains('silent') && [...c.querySelectorAll('.sec-iso-cell')].map(x => +x.classList.contains('on')).join('') === '00100000')({Cells})"),
            "TERMINAL-ROW-WRONG", "the row under the buttons shows it", "the row under the section buttons does not show what the implement has open");
        await Task.Delay(1500);
        var (mm, valid) = q.Speeds[^1];
        await Check(valid == 1 && Math.Abs(mm - 2222.0) < 60, "TERMINAL-SPEED", $"it is told {mm} mm/s at 8 km/h", $"it is told {mm} mm/s (valid: {valid}) at 8 km/h");
        await Check(await op.SeeAsync("(document.querySelector('#sectionbar .sec-rate') || {}).textContent === '200 kg/ha'", 4000) && q.Rates.Length == 0, "TERMINAL-RATE-HIDDEN", "the rate set there is shown, and left alone", "the terminal says its rate and it is not shown");

        q.Hand(3, false);
        await Check(await op.HostAsync(() => op.Rig.Sections.SectionStates[2].ButtonState == SectionButtonState.Off), "TERMINAL-HAND-SHUT", "shut at the terminal it is off here", "section 3 shut at the terminal stays on here");
        await Task.Delay(700);
        q.Hand(3, true);
        await Check(await op.HostAsync(() => op.Rig.Sections.SectionStates[2].ButtonState == SectionButtonState.On), "TERMINAL-HAND-OPEN", "opened there again it is on here", "section 3 opened at the terminal again stays off here");

        q.Unplugged = true;
        await Check(await op.SeeAsync($"(c => !!c && c.classList.contains('silent') && [...c.querySelectorAll('.sec-iso-cell')].every(x => getComputedStyle(x).backgroundColor === 'rgb(255, 59, 48)'))({Cells})", 5000), "TERMINAL-LOST-HIDDEN", "the cable pulled: the row is red", "the cable is pulled and the row does not turn red");
        await Check(await op.HostAsync(() => op.Rig.Sections.HoldPainting), "TERMINAL-LOST-PAINTED", "nothing is painted", "the cable is pulled and the map paints on");
        q.Unplugged = false;
        await Check(await op.HostAsync(() => !op.Rig.Sections.HoldPainting && q.Sections == "00100000", 8000), "TERMINAL-NOT-BACK", "plugged in again it works on", "plugged in again the implement does not work on");
        var said = op.HostSaid();
        await Check(said.Any(t => t.Contains("The implement's terminal is not answering", StringComparison.Ordinal)) && said.Any(t => t.Contains("The implement's terminal answers again", StringComparison.Ordinal)),
            "TERMINAL-UNTOLD", "both are told", "the operator is not told of the cable: " + string.Join(" | ", said));

        if (!await ComPortsAsync() || !await op.TapAsync("#x5row button", "Off")) return;
        await Check(await op.HostAsync(() => q.Sections == "00000000" && q.OpenNow == 0), "TERMINAL-LEFT-OPEN", "switched off, the implement is shut first", "the line is switched off and the implement stays open");
        await Check(await op.SeeAsync($"!{Cells}"), "TERMINAL-ROW-LEFT", "the row is gone", "the row of an implement that is switched off stays");
        await op.CloseAllAsync();
    }

    // ------------------------------------------------------------------ X6

    private static async Task RateAsync(FlowOp op)
    {
        var q = WebClientRig.RateTerminal;
        const string Row = "[...document.querySelectorAll('#am-rows .am-row')].find(r => r.classList.contains('wide'))";
        const string Shown = "(document.querySelector('#sectionbar .sec-rate') || {}).textContent";
        void Check(bool ok, string tag, string good, string bad)
        {
            if (ok) op.S.Ok(good);
            else op.S.Problem(Severity.Bug, tag, bad + "; the terminal: " + q.Rate + ", written " + string.Join(" ", q.Rates) + "; said: " + string.Join(" | ", op.HostSaid()));
        }
        async Task<bool> ComPortsAsync()
        {
            await op.CloseAllAsync();
            return await op.OpenMenuAsync("ln-network", "networkio", "AgIO") && await op.TapAsync("#nio-com", "COM ports")
                && await op.SeeAsync($"!!{Row}") && await op.PageAsync<bool>($"() => {{ {Row}.id = 'x5row'; [{Row}.querySelectorAll('select')[0].id, {Row}.querySelectorAll('select')[1].id] = ['x5kind', 'x5port']; return true; }}");
        }
        async Task<bool> TypeAsync(string rate) =>
            await op.TapAsync("#sectionbar .sec-rate", "the rate") && await op.TypeAsync("#dlgr-in", rate, "the new rate") && await op.TapAsync("#dlgr-ok", "Set");

        if (!await OnLineAsync(op, 60, 0) || !await ComPortsAsync()) return;
        if (!await op.SelectAsync("#x5kind", "Rauch QUANTRON-E2 (GPS Control) – seen working by others", "the terminal") || !await op.SelectAsync("#x5port", "COM8", "the implement's port") || !await op.TapAsync("#x5row button", "On")) return;
        await op.CloseAllAsync();
        Check(await op.SeeAsync($"{Shown} === '200 kg/ha'", 6000), "RATE-NOT-SHOWN", "the rate set at the terminal is shown", "the terminal's rate is not under the section buttons");
        if (!await TapSectionAsync(op, 2, SectionButtonState.Auto, "section 3's button") || !await TapSectionAsync(op, 2, SectionButtonState.On, "section 3's button again")) return;
        Check(await op.HostAsync(() => q.Sections.StartsWith("00100000", StringComparison.Ordinal)), "TERMINAL-NOT-OPEN", "the implement opens section 3", "section 3 is on and the implement does not open it");

        if (!await TypeAsync("250")) return;
        Check(await op.SeeAsync($"{Shown} === '250 kg/ha'", 6000) && q.Rate == 250 && q.Rates.Length == 1, "RATE-NOT-SET", "typed in here it is set there", "250 typed in is not what the terminal has");

        if (!await TypeAsync("2500")) return;
        Check(await op.SeeAsync("document.getElementById('dlg-confirm').classList.contains('open')") && q.Rates.Length == 1, "RATE-UNASKED", "ten times as much is asked about first", "2500 in the place of 250 goes out unasked");
        if (!await op.TapAsync("#dlgc-cancel", "Cancel")) return;

        q.Takes = r => Math.Min(r, 300);
        op.HostSaid();
        if (!await TypeAsync("400")) return;
        Check(await op.SeeAsync($"{Shown} === '300 kg/ha'", 12_000), "RATE-HIDDEN", "what the terminal has is shown", "the page does not show what the terminal has");
        await Task.Delay(500);
        Check(op.HostSaid().Any(t => AgOpenWeb.Models.OperatorText.English(t).Contains("did not take the rate 400 kg/ha: it says 300 kg/ha", StringComparison.Ordinal)), "RATE-UNTOLD", "and the operator is told", "400 was not taken and nobody says so");
        q.Takes = Math.Round;

        if (!await ComPortsAsync() || !await op.TapAsync("#x5row button", "Off")) return;
        Check(await op.HostAsync(() => !q.Sections.Contains('1') && q.OpenNow == 0), "TERMINAL-LEFT-OPEN", "switched off, the implement is shut first", "the line is switched off and the implement stays open");
        await op.CloseAllAsync();
    }

    // ------------------------------------------------------------------ X7

    private static async Task WindowAsync(FlowOp op)
    {
        var q = WebClientRig.RateTerminal;
        const string Row = "[...document.querySelectorAll('#am-rows .am-row')].find(r => r.classList.contains('wide'))";
        string Text(string id) => $"document.getElementById('{id}').textContent";
        void Check(bool ok, string tag, string good, string bad)
        {
            if (ok) op.S.Ok(good);
            else op.S.Problem(Severity.Bug, tag, bad + "; the terminal: " + q.Rate + " " + q.Sections + ", written " + string.Join(" ", q.Rates.TakeLast(5)));
        }
        async Task<bool> ComPortsAsync()
        {
            await op.CloseAllAsync();
            return await op.OpenMenuAsync("ln-network", "networkio", "AgIO") && await op.TapAsync("#nio-com", "COM ports")
                && await op.SeeAsync($"!!{Row}") && await op.PageAsync<bool>($"() => {{ {Row}.id = 'x5row'; [{Row}.querySelectorAll('select')[0].id, {Row}.querySelectorAll('select')[1].id] = ['x5kind', 'x5port']; return true; }}");
        }

        q.Dial(200);
        WebClientRig.Terminal.Mute = true;   // the other one is not there this time
        if (!await OnLineAsync(op, 60, 0) || !await ComPortsAsync()) return;
        if (!await op.SelectAsync("#x5kind", "Automatic", "nothing of the terminal") || !await op.SelectAsync("#x5port", "Automatic", "nor of its port") || !await op.TapAsync("#x5row button", "On")) return;
        Check(await op.SeeAsync($"{Row}.querySelector('small').textContent.includes('COM8 · GPS Control')", 25_000), "TERMINAL-NOT-FOUND", "its port and itself found, and named", "the terminal is not found by itself: " + await op.PageAsync<string>($"() => {Row}.querySelector('small').textContent"));
        await op.CloseAllAsync();
        if (!await op.TapAsync("#ln-vt", "the virtual terminal's button")) return;
        Check(await op.SeeAsync($"document.querySelector('#vt-card-0 .vt-name').textContent.endsWith('GPS Control') && document.querySelector('#sectionbar .sec-iso-label').textContent === 'GPS Control' && {Text("ct-rate-v")} === '200' && {Text("ct-rate-u")} === 'kg/ha' && {Text("ct-rate-a")}.includes('190 kg/ha') && {Text("ct-width")}.includes('18 / ') && {Text("ct-speed")}.includes('11.5 km/h') && {Text("ct-area")}.includes('0.84 ha') && {Text("ct-area")}.includes('3.2 km')", 6000),
            "WINDOW-NUMBERS", "the window shows all that the terminal says", "the window does not show what the terminal says: " + await op.PageAsync<string>("() => document.querySelector('.ct-tiles').innerText.replace(/\\n/g, ' ')"));

        foreach (var (look, part, unit) in new[] { ("sprayer", "#ct-pic [fill='url(#ip-liquid)']", "l/ha"), ("seeder", "#ct-pic .ip-hose", "kg/ha"), ("cultivator", "#ct-pic .ip-lift .ip-share", "kg/ha"), ("spreader", "#ct-pic ellipse", "kg/ha") })
        {
            await op.Rig.ReadAsync(() => op.Rig.Store.Tool.Look = look);
            Check(await op.SeeAsync($"!!document.querySelector(\"{part}\") && {Text("ct-rate-u")} === '{unit}' && document.querySelector('#sectionbar .sec-rate').textContent === '200 {unit}'", 5000), "WINDOW-PICTURE", $"the picture is a {look}", $"set here as a {look} it is not drawn as one");
        }

        int before = q.Rates.Length;
        for (int i = 0; i < 3; i++) if (!await op.TapAsync("#ct-up", "+10")) return;
        Check(await op.SeeAsync($"{Text("ct-rate-v")} === '230'"), "RATE-STEP-LATE", "three taps show at once", "the number does not follow the taps");
        Check(await op.SeeAsync($"!document.getElementById('ct-rate').classList.contains('waits')", 6000) && q.Rate == 230 && q.Rates.Length == before + 1, "RATE-STEP-WRONG", "and go out as one order, which the terminal confirms", "three taps of +10 did not make one order for 230");

        await op.Rig.SetSpeedAsync(8);
        if (!await op.TapAsync("#ct-pic g[data-i='4'] .ip-sec", "section 5 in the picture")) return;
        Check(await op.HostAsync(() => op.Rig.Sections.SectionStates[4].ButtonState == SectionButtonState.Auto), "WINDOW-SECTION-DEAD", "a section in the picture is its button", "a tap on section 5 in the picture does nothing");
        if (!await op.TapAsync("#ct-auto", "Auto")) return;
        Check(await op.HostAsync(() => q.Sections.StartsWith("11111111", StringComparison.Ordinal), 6000) && await op.SeeAsync("document.querySelectorAll('#ct-pic g.on').length === 8 && document.getElementById('ct-auto').classList.contains('on')"), "WINDOW-AUTO", "Auto opens them, and the picture shows it", "Auto in the window does not open the sections, or the picture does not show it");
        // What was filled into it goes down by what is spread.
        if (!await op.TapAsync("#ct-amount", "the hopper") || !await op.TypeAsync("#dlgh-in", "1200", "1200 kg filled") || !await op.TapAsync("#dlgh-ok", "Set")) return;
        Check(await op.SeeAsync("/^\u2248 1[12]\\d\\d kg$/.test(document.querySelector('#ct-amount b').textContent) && /\\d ha/.test(document.querySelector('#ct-amount small').textContent)", 5000), "HOPPER-NOT-SHOWN", "what is in the hopper and how far it goes", "what was filled does not show: " + await op.PageAsync<string>("() => document.getElementById('ct-amount').innerText"));
        Check(await op.SeeAsync("statusBar.terminal.hopper < 1199 && statusBar.terminal.hopper > 1100 && !statusBar.terminal.hopperSaid", 15_000), "HOPPER-STANDS", "it goes down", "what is in the hopper does not go down while it spreads");
        await ShapesAsync(op, Check);
        if (!await op.TapAsync("#ct-stop", "Stop")) return;
        Check(await op.HostAsync(() => !q.Sections.Contains('1') && !op.Rig.Vm.IsSectionMasterOn && op.Rig.Sections.SectionStates.All(s => s.ButtonState == SectionButtonState.Off)), "WINDOW-STOP", "Stop shuts every one", "Stop leaves sections on");
        if (!await op.TapAsync("#ct-stop", "Stop again")) return;
        await Task.Delay(700);
        Check(await op.HostAsync(() => !q.Sections.Contains('1') && !op.Rig.Vm.IsSectionMasterOn && !op.Rig.Vm.IsManualSectionMode), "WINDOW-STOP-TWICE", "and a second one too", "a second Stop switches the sections on");

        await BesideIsobusAsync(op, Check);

        await op.Rig.ReadAsync(() => op.Rig.Store.Tool.Look = "");
        if (!await ComPortsAsync() || !await op.TapAsync("#x5row button", "Off")) return;
        WebClientRig.Terminal.Mute = false;
        // Without it the implement on the program's own module has the same window: what is ordered, and no rate.
        Check(await op.SeeAsync("TerminalCard.here() && document.getElementById('term-page').classList.contains('own') && document.getElementById('ln-vt').style.display !== 'none'", 5000), "PLAIN-NO-WINDOW", "without the terminal the implement on our own module has the window", "switched off, nothing of the implement is shown");
        await op.CloseAllAsync();
        await op.PageAsync<bool>("() => { Vt.openSerial(); return true; }");
        Check(await op.SeeAsync("['ct-rate', 'ct-amount', 'ct-up', 'ct-type'].every(id => !document.getElementById(id).getBoundingClientRect().width) && ['ct-speed', 'ct-width', 'ct-area', 'ct-stop'].every(id => document.getElementById(id).getBoundingClientRect().width > 0)", 4000), "PLAIN-WRONG", "no rate and no keys for one", "the window without a terminal shows what nobody says");
        if (!await op.TapAsync("#ct-auto", "Auto")) return;
        Check(await op.SeeAsync("document.querySelectorAll('#ct-pic g.on:not(.guess)').length === 8", 6000), "PLAIN-SECTIONS", "its sections show as they are ordered", "the sections of the implement on our own module do not show");
        await ShapesAsync(op, Check, "plain-");
        if (!await op.TapAsync("#ct-stop", "Stop")) return;
        Check(await op.SeeAsync("document.querySelectorAll('#ct-pic g.on').length === 0", 5000), "PLAIN-STOP", "and Stop shuts them", "Stop does not show");
        await op.CloseAllAsync();
    }

    // An ISOBUS implement on the same terminal: both are in the box on top, each with its own screen, and an alarm of the
    // one that is not shown is told. (The bus's own messages, given to the page as the host would send them.)
    private static async Task BesideIsobusAsync(FlowOp op, Action<bool, string, string, string> check)
    {
        const string Card = "document.getElementById('vt-card-0')", Box = Card + ".querySelector('.vt-ws')";
        static string Shows(bool serial) => $"(getComputedStyle({Card}.querySelector('.vt-mask')).display === 'none') === {(serial ? "true" : "false")} && (getComputedStyle(document.getElementById('term-page')).display === 'none') === {(serial ? "false" : "true")}";
        await op.PageAsync<bool>(@"() => {
            Vt.message({ type: 'link', session: 7, state: 'connected', gateway: '192.168.1.10', name: 'Gateway', count: 1 }, -1);
            Vt.message({ type: 'workingSets', active: 'a00082000c000001', list: [{ name: 'a00082000c000001', address: 128, state: 'ready' }] }, 0);
            Vt.message({ type: 'screen', ws: 'a00082000c000001', kind: 'data', mask: 1, w: 480, h: 480, bg: '#123456', items: [], keys: { w: 80, h: 80, bg: '#808080', keys: [] } }, 0);
            return true; }");
        check(await op.SeeAsync($"{Box}.options.length === 2 && {Box}.value === 'serial' && {Box}.style.display !== 'none' && {Shows(true)}", 3000), "BOTH-NOT-THERE", "an ISOBUS implement beside it: both are in the box, and the one shown stays", "the box does not hold both: " + await op.PageAsync<string>($"() => {Box}.innerText + ' ' + {Box}.value"));
        if (Environment.GetEnvironmentVariable("X7_SHOTS") is { } dir) await op.Screen.ShotAsync($"{dir}/both.png");
        await op.PageAsync<bool>($"() => {{ {Box}.selectedIndex = 0; {Box}.dispatchEvent(new Event('change')); return true; }}");
        check(await op.SeeAsync($"{Shows(false)} && !{Card}.querySelector('.vt-name').textContent.includes('GPS Control')", 3000), "ISOBUS-NOT-SHOWN", "chosen, the ISOBUS implement's own screen is there", "the ISOBUS implement chosen, its screen is not shown");
        await op.PageAsync<bool>($"() => {{ {Box}.value = 'serial'; {Box}.dispatchEvent(new Event('change')); return true; }}");
        check(await op.SeeAsync($"{Shows(true)} && document.getElementById('ct-rate-v').textContent !== ''", 3000), "SERIAL-NOT-BACK", "and back", "chosen again, the serial one is not shown");
        await op.PageAsync<bool>("() => { Vt.message({ type: 'alarms', list: [{ ws: 'a00082000c000001', mask: 9, address: 128 }] }, 0); return true; }");
        check(await op.SeeAsync($"{Card}.querySelector('.vt-alarm').classList.contains('show')", 3000), "ALARM-HIDDEN", "an alarm of the ISOBUS implement is told beside it", "an alarm of the ISOBUS implement is not seen behind the serial one");
        if (!await op.TapAsync("#vt-card-0 .vt-alarm-show", "Show")) return;
        check(await op.SeeAsync(Shows(false), 3000), "ALARM-NOT-SHOWN", "and shown by a tap", "Show does not bring the alarm");
        await op.PageAsync<bool>("() => { Vt.message({ type: 'alarms', list: [] }, 0); Vt.message({ type: 'workingSets', active: null, list: [] }, 0); Vt.message({ type: 'link', session: 8, state: 'off', gateways: [], count: 1 }, -1); TerminalCard.open(); return true; }");
        check(await op.SeeAsync($"{Shows(true)} && {Box}.style.display === 'none'", 3000), "SERIAL-ALONE", "without ISOBUS the serial one is alone again", "without ISOBUS the box still asks");
    }

    // Whole on the screen, nothing cut, every key large enough for a finger.
    private static async Task ShapesAsync(FlowOp op, Action<bool, string, string, string> check, string name = "")
    {
        const string Faults = @"() => {
            const out = [], c = document.getElementById('vt-card-0'), r = c.getBoundingClientRect();
            if (r.left < -1 || r.top < -1 || r.right > innerWidth + 1 || r.bottom > innerHeight + 1) out.push('sticks out: ' + [r.left, r.top, r.right, r.bottom].map(Math.round) + ' of ' + innerWidth + 'x' + innerHeight);
            for (const el of c.querySelectorAll('.ct-tile, .ct-key')) {
                const b = el.getBoundingClientRect();
                if (!b.width) continue;
                if (el.scrollWidth > el.clientWidth + 1 || el.scrollHeight > el.clientHeight + 1) out.push(el.id + ' is cut: ' + el.innerText.replace(/\s+/g, ' ') + ' ' + el.scrollWidth + 'x' + el.scrollHeight + ' in ' + el.clientWidth + 'x' + el.clientHeight);
                if (el.classList.contains('ct-key') && (b.height < 34 || b.width < 44)) out.push(el.id + ' is small: ' + Math.round(b.width) + 'x' + Math.round(b.height));
                for (const t of el.querySelectorAll('span, small')) if (t.textContent && parseFloat(getComputedStyle(t).fontSize) < 9) { out.push(el.id + ' has letters of ' + getComputedStyle(t).fontSize); break; }
            }
            const head = c.querySelector('.vt-title');
            if (head.scrollWidth > head.clientWidth + 1) out.push('the title is cut: ' + head.innerText);
            return out.join('; ');
        }";
        string? dir = Environment.GetEnvironmentVariable("X7_SHOTS");
        var was = op.Screen.Page.ViewportSize!;
        foreach (var (w, h) in new[] { (was.Width, was.Height), (1024, 600), (390, 780), (800, 360) })
        {
            await op.Screen.Page.SetViewportSizeAsync(w, h);
            foreach (string language in (Environment.GetEnvironmentVariable("X7_LANGUAGES") ?? "hu,de,ru,en").Split(','))
            {
                await op.PageAsync<bool>($"async () => {{ await I18n.setLanguage('{language}'); return true; }}");
                await op.SeeAsync("document.querySelector('#ct-hand b').textContent === I18n.text('Manual') && document.querySelector('#ct-rate > span').textContent === I18n.text('Application rate')");
                await Task.Delay(120);
                if (dir is not null && language is "hu") await op.Screen.ShotAsync($"{dir}/{name}{w}x{h}.png");
                string faults = await op.PageAsync<string>(Faults);
                check(faults.Length == 0, "WINDOW-SHAPE", $"whole at {w}x{h}, {language}", $"at {w}x{h}, {language}: {faults}");
            }
        }
        await op.Screen.Page.SetViewportSizeAsync(was.Width, was.Height);
        await Task.Delay(300);
        await DayAndNightAsync(op, check, dir, name);
    }

    // Its colours go with the program's day and night, and every word on it can be read in both.
    private static async Task DayAndNightAsync(FlowOp op, Action<bool, string, string, string> check, string? dir, string name)
    {
        const string Pale = @"() => {
            const rgb = c => c.match(/[\d.]+/g).map(Number);
            const light = c => { const [r, g, b] = rgb(c).map(v => { v /= 255; return v <= 0.03928 ? v / 12.92 : Math.pow((v + 0.055) / 1.055, 2.4); }); return 0.2126 * r + 0.7152 * g + 0.0722 * b; };
            const ground = el => { for (; el; el = el.parentElement) { const c = getComputedStyle(el).backgroundColor, a = rgb(c); if (a.length < 4 || a[3] > 0.99) return c; } return 'rgb(255,255,255)'; };
            const out = [];
            for (const el of document.querySelectorAll('#term-page .ct-tile > *, #term-page .ct-key > *')) {
                if (!el.textContent.trim() || !el.getBoundingClientRect().width) continue;
                const a = light(getComputedStyle(el).color), b = light(ground(el)), k = (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
                if (k < 4.5) out.push((el.id || el.parentElement.id) + ' ' + k.toFixed(1));
            }
            return light(ground(document.getElementById('term-page'))).toFixed(2) + '|' + out.join('; ');
        }";
        bool day = await op.PageAsync<string>("() => document.documentElement.dataset.theme") == "day";
        var grounds = new Dictionary<bool, double>();
        foreach (bool now in new[] { !day, day })
        {
            await op.PageAsync<bool>("() => { transport.send('display.toggleTheme'); return true; }");
            await op.SeeAsync($"document.documentElement.dataset.theme === '{(now ? "day" : "night")}'", 4000);
            await Task.Delay(400);
            if (dir is not null) await op.Screen.ShotAsync($"{dir}/{name}{(now ? "day" : "night")}.png");
            string[] said = (await op.PageAsync<string>(Pale)).Split('|');
            grounds[now] = double.Parse(said[0], System.Globalization.CultureInfo.InvariantCulture);
            check(said[1].Length == 0, "WINDOW-PALE", $"every word can be read by {(now ? "day" : "night")}", $"by {(now ? "day" : "night")} hard to read: {said[1]}");
        }
        check(grounds[true] > 0.5 && grounds[false] < 0.1, "WINDOW-THEME", "light by day and dark by night", $"the ground is {grounds[true]} by day and {grounds[false]} by night");
    }

    private static string Bits(int b) => Convert.ToString(b & 0xFF, 2).PadLeft(8, '0');

    private static Task<SectionButtonState[]> HostButtonsAsync(FlowOp op) =>
        op.Rig.ReadAsync(() => op.Rig.Sections.SectionStates.Take(op.Rig.Sections.NumSections).Select(s => s.ButtonState).ToArray());

    private static Task<int[]> ScreenCodesAsync(FlowOp op) => op.PageAsync<int[]>("() => (tick && tick.sections) ? Array.from(tick.sections) : []");

    /// <summary>The section bits the module gets over the next <paramref name="ms"/>: the union and the intersection.</summary>
    private static async Task<(int Any, int All)> SampleAsync(FlowOp op, int ms)
    {
        long from = ModuleListener.NowMs;
        await Task.Delay(ms);
        return SectionsSince(op, from);
    }

    /// <summary>The section bits the module got from <paramref name="fromMs"/> to now, the union and the
    /// intersection, from the listener's change log: the state in force at the start and every change
    /// after it, so a section asked on for one 10 ms control tick counts too. Nothing heard: (0, 0).</summary>
    private static (int Any, int All) SectionsSince(FlowOp op, long fromMs)
    {
        var states = op.Rig.Module.Since(fromMs);
        if (op.Rig.Module.First(fromMs, _ => true) is { } atStart) states.Add(atStart);
        if (states.Count == 0) return (0, 0);
        int any = 0, all = 0xFF;
        foreach (var m in states) { any |= m.Sections; all &= m.Sections; }
        return (any & 0xFF, all & 0xFF);
    }

    private static async Task<bool> TapSectionAsync(FlowOp op, int idx, SectionButtonState want, string what)
    {
        if (!await op.TapAsync($"#sectionbar button[data-idx='{idx}']", what)) return false;
        if (await op.HostAsync(() => op.Rig.Sections.SectionStates[idx].ButtonState == want, 1500)) return true;
        op.S.Problem(Severity.Bug, "SECTION-BUTTON-DEAD", $"{what}: section {idx + 1} is {(await HostButtonsAsync(op))[idx]}, {want} expected");
        return false;
    }

    /// <summary>The tractor <paramref name="n"/> m into the field, in its middle, facing north at <paramref name="kmh"/>
    /// (no line: the sections don't need one).</summary>
    private static async Task<bool> OnLineAsync(FlowOp op, double n, double kmh)
    {
        await op.CloseAllAsync();
        await op.PlaceAsync(FlowFields.At(Slot, 120, n), 0);
        await op.Rig.SetSpeedAsync(kmh);
        return true;
    }

    // ------------------------------------------------------------------ X1

    private static async Task OneSectionAsync(FlowOp op)
    {
        if (!await OnLineAsync(op, 60, 0)) return;
        await op.CloseAllAsync();
        int n = await op.PageAsync<int>("() => document.querySelectorAll('#sectionbar button[data-idx]').length");
        bool open = await op.PageAsync<bool>("() => document.getElementById('sectionbar').classList.contains('open')");
        if (open && n == 8) op.S.Ok("the section bar shows 8 buttons with the field open");
        else op.S.Problem(Severity.Bug, "SECTION-BAR-WRONG", $"the section bar: open {open}, {n} buttons for 8 sections");
        var codes = await ScreenCodesAsync(op);
        op.S.Step($"standing, master off: the screen's section codes {string.Join("", codes)}, the module gets {Bits(op.Rig.Module.Last?.Sections ?? 0)}");

        await op.Rig.SetSpeedAsync(8);
        await Task.Delay(1500);
        if (!await TapSectionAsync(op, 2, SectionButtonState.Auto, "section 3's button")) return;
        await Task.Delay(1800);
        var (any, all) = await SampleAsync(op, 1000);
        if (all == 0b100 && any == 0b100) op.S.Ok($"section 3 on Auto: the module gets {Bits(all)} (only section 3)");
        else
        {
            op.S.Step($"section 3 on Auto, over 1 s: the module got {Bits(any)} (any) / {Bits(all)} (all), {Bits(0b100)} expected");
            op.S.Problem(Severity.Bug, "SECTION-AUTO-WRONG", "section 3 tapped to Auto on fresh ground at 8 km/h: the module does not keep section 3 open and the others closed");
        }
        codes = await ScreenCodesAsync(op);
        if (codes.Length == 8 && codes[2] == 2 && codes.Where((c, i) => i != 2).All(c => c == 0)) op.S.Ok("the screen shows section 3 green (auto on), the rest red");
        else
        {
            op.S.Step($"section 3 on Auto: the screen's codes {string.Join("", codes)}");
            op.S.Problem(Severity.Inconsistency, "SECTION-BAR-STALE", "section 3 on Auto: the screen does not show section 3 green and the rest red");
        }

        if (!await TapSectionAsync(op, 2, SectionButtonState.On, "section 3's button again")) return;
        await Task.Delay(500);
        (any, all) = await SampleAsync(op, 800);
        codes = await ScreenCodesAsync(op);
        if (all == 0b100) op.S.Ok($"section 3 On: the module gets {Bits(all)}; the screen's code {codes.ElementAtOrDefault(2)} (1 = yellow, on by hand)");
        else
        {
            op.S.Step($"section 3 On, over 0.8 s: the module got {Bits(any)} (any) / {Bits(all)} (all), {Bits(0b100)} expected");
            op.S.Problem(Severity.Bug, "SECTION-ON-WRONG", "section 3 On: the module does not get section 3, and no other section, open throughout");
        }

        if (!await TapSectionAsync(op, 2, SectionButtonState.Off, "section 3's button a third time")) return;
        long t0 = ModuleListener.NowMs;
        var off = await op.Run.WaitModuleAsync(m => m.Sections == 0, t0, 2000);
        if (off is { } o) { op.S.Step($"section 3 Off: the module closed it after {o - t0} ms"); op.S.Ok("section 3 Off: the module closes it within 2 s"); }
        else
        {
            op.S.Step($"section 3 Off: 2 s later the module gets {Bits(op.Rig.Module.Last?.Sections ?? 0)}");
            op.S.Problem(Severity.Bug, "SECTION-OFF-IGNORED", "section 3 tapped Off: the module still gets sections open 2 s later");
        }
        await op.StopAsync();
    }

    // ------------------------------------------------------------------ X2, X3

    private static async Task AutoOverlapAsync(FlowOp op)
    {
        if (!await OnLineAsync(op, 100, 8)) return;
        await Task.Delay(1000);
        if (!await op.Run.TapUntilAsync(op.Screen, "#rn-auto", () => op.Rig.Vm.IsSectionMasterOn)) { op.S.Problem(Severity.Bug, "MASTER-AUTO-DEAD", "the master Auto button did nothing"); return; }
        var buttons = await HostButtonsAsync(op);
        if (buttons.All(b => b == SectionButtonState.Auto)) op.S.Ok("master Auto: all 8 sections on Auto");
        else op.S.Problem(Severity.Bug, "MASTER-AUTO-WRONG", $"master Auto: the sections are {string.Join(", ", buttons)}");
        await Task.Delay(2000);
        var (any, all) = await SampleAsync(op, 2500);
        if (all == 0xFF) op.S.Ok($"on fresh ground every section sprays ({Bits(all)})");
        else
        {
            op.S.Step($"master Auto on fresh ground, over 2.5 s: the module got {Bits(any)} (any) / {Bits(all)} (all)");
            op.S.Problem(Severity.Bug, "AUTO-FRESH-GROUND-OFF", "master Auto on fresh ground at 8 km/h: not every section stays open at the module");
        }
        await op.DriveAsync(20, 8);
        var end = await op.PoseAsync();
        await op.StopAsync();
        await Task.Delay(1500);

        // Back to 10 m into that strip, over it again: Auto keeps off what is covered. Moving the
        // tractor there switches the master off (the jump would paint), so the operator taps Auto again.
        // The tractor and its tool (rear-fixed, the default) are put down on covered ground, so
        // every section must stay closed from the tap on: no settling time. Counted from just
        // before the tap (the master is off then, so the module gets 0), over the module's change
        // log, so a section asked on for one 10 ms control tick counts too.
        await op.PlaceAsync(FlowFields.At(Slot, 120, 110), 0);
        await Task.Delay(500);
        await op.Rig.SetSpeedAsync(8);
        long tAuto = ModuleListener.NowMs;
        if (!await op.Run.TapUntilAsync(op.Screen, "#rn-auto", () => op.Rig.Vm.IsSectionMasterOn)) { op.S.Problem(Severity.Bug, "MASTER-AUTO-DEAD", "the master Auto button did nothing the second time"); return; }
        await Task.Delay(5000);
        (any, _) = SectionsSince(op, tAuto);
        var pose = await op.PoseAsync();
        buttons = await HostButtonsAsync(op);
        op.S.Step(FlowOp.F($"over the covered strip for 5 s from the Auto tap (now {pose.N - end.N:0} m from where the first run stopped), the sections {string.Join(", ", buttons.Distinct())}: the module got {Bits(any)} at most"));
        if (!buttons.All(b => b == SectionButtonState.Auto)) { op.S.Problem(Severity.Bug, "MASTER-AUTO-WRONG", $"master Auto again: the sections are {string.Join(", ", buttons)}"); return; }
        if (any == 0) op.S.Ok("over ground already covered, master Auto keeps every section closed");
        else op.S.Problem(Severity.Bug, "AUTO-SPRAYS-COVERED", "over the strip it covered a moment ago, master Auto opens sections at the module");
        // Past the end of the strip, they open again.
        var on = await op.Run.WaitModuleAsync(m => (m.Sections & 0xFF) == 0xFF, ModuleListener.NowMs, 12000);
        var p2 = await op.PoseAsync();
        op.S.Step(FlowOp.F($"past the covered strip: the antenna {p2.N - end.N:+0.0;-0.0} m from where the first run stopped, the module gets {Bits(op.Rig.Module.Last?.Sections ?? 0)}"));
        if (on != null) op.S.Ok("past the covered strip every section opens again");
        else op.S.Problem(Severity.Bug, "AUTO-NOT-BACK-ON", "past the covered strip not every section opens again");
        await op.StopAsync();
        await op.Run.TapUntilAsync(op.Screen, "#rn-auto", () => !op.Rig.Vm.IsSectionMasterOn);
        await op.Run.ShotAsync(op.S, op.Screen, "X2-auto-overlap.png");
    }

    private static async Task ManualAsync(FlowOp op)
    {
        if (!await OnLineAsync(op, 108, 8)) return;
        await Task.Delay(1000);
        if (!await op.Run.TapUntilAsync(op.Screen, "#rn-manual", () => op.Rig.Vm.IsManualSectionMode)) { op.S.Problem(Severity.Bug, "MASTER-MANUAL-DEAD", "the Manual button did nothing"); return; }
        await Task.Delay(800);
        var (any, all) = await SampleAsync(op, 2000);
        if (all == 0xFF) op.S.Ok($"Manual over covered ground: every section sprays ({Bits(all)}), as the operator asked");
        else
        {
            op.S.Step($"Manual over covered ground, over 2 s: the module got {Bits(any)} (any) / {Bits(all)} (all)");
            op.S.Problem(Severity.Bug, "MANUAL-NOT-ALL-ON", "Manual over covered ground: not every section stays open at the module");
        }
        var codes = await ScreenCodesAsync(op);
        if (codes.Length == 8 && codes.All(c => c == 1)) op.S.Ok("the screen shows all 8 yellow (on by hand)");
        else
        {
            op.S.Step($"Manual: the screen's codes {string.Join("", codes)}");
            op.S.Problem(Severity.Inconsistency, "SECTION-BAR-STALE", "Manual: the screen does not show all 8 yellow");
        }
        if (!await op.Run.TapUntilAsync(op.Screen, "#rn-manual", () => !op.Rig.Vm.IsManualSectionMode)) { op.S.Problem(Severity.Bug, "MASTER-MANUAL-DEAD", "Manual off did nothing"); return; }
        long t0 = ModuleListener.NowMs;
        var off = await op.Run.WaitModuleAsync(m => m.Sections == 0, t0, 2000);
        if (off is { } o) { op.S.Step($"Manual off: every section closed after {o - t0} ms"); op.S.Ok("Manual off: every section closes within 2 s"); }
        else
        {
            op.S.Step($"Manual off: 2 s later the module gets {Bits(op.Rig.Module.Last?.Sections ?? 0)}");
            op.S.Problem(Severity.Safety, "MANUAL-OFF-STILL-SPRAYING", "Manual off at 8 km/h: the module still gets sections open 2 s later");
        }
    }

    // ------------------------------------------------------------------ X4

    private static async Task MasterOffAsync(FlowOp op)
    {
        if (!await OnLineAsync(op, 200, 8)) return;
        await Task.Delay(1000);
        if (!await op.Run.TapUntilAsync(op.Screen, "#rn-auto", () => op.Rig.Vm.IsSectionMasterOn)) { op.S.Problem(Severity.Bug, "MASTER-AUTO-DEAD", "the master Auto button did nothing"); return; }
        await Task.Delay(1500);
        if (!await TapSectionAsync(op, 4, SectionButtonState.On, "section 5's button (Auto → On)")) return;
        await Task.Delay(800);
        op.S.Step($"master Auto with section 5 On by hand: the module gets {Bits(op.Rig.Module.Last?.Sections ?? 0)}");
        if (!await op.Run.TapUntilAsync(op.Screen, "#rn-auto", () => !op.Rig.Vm.IsSectionMasterOn)) { op.S.Problem(Severity.Bug, "MASTER-AUTO-DEAD", "master Auto off did nothing"); return; }
        long t0 = ModuleListener.NowMs;
        var off = await op.Run.WaitModuleAsync(m => m.Sections == 0, t0, 2500);
        var buttons = await HostButtonsAsync(op);
        op.S.Step($"after master off the sections are {string.Join(", ", buttons.Select(b => b.ToString()))}");
        if (off is { } o) { op.S.Step($"master off: every section closed at the module after {o - t0} ms"); op.S.Ok("master off: every section closes at the module within 2.5 s, the one On by hand too"); }
        else
        {
            op.S.Step($"master off: 2.5 s later the module gets {Bits(op.Rig.Module.Last?.Sections ?? 0)}");
            // AgOpenGPS: the master Auto button sets every section's button (Off), so one put On by hand closes too.
            op.S.Problem(Severity.Safety, "MASTER-OFF-SECTION-SPRAYS", "master Auto switched off at 8 km/h: the module still gets sections open 2.5 s later (section 5 was On by hand)");
        }
        await op.StopAsync();
    }
}
