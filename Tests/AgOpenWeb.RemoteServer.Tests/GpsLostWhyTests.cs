// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.State;
using AgOpenWeb.Services;
using AgOpenWeb.Services.Interfaces;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// "GPS data lost" says why: the receiver sends nothing, or it is heard and sees no satellites. Told that it sends nothing,
/// the operator would look at the wrong cable.
/// </summary>
[TestFixture]
public class GpsLostWhyTests
{
    [TestCase(false, false, "false The receiver sends nothing: check its cable. Autosteer and sections are off.")]
    [TestCase(true, false, "true The receiver sends nothing: check its cable. Autosteer and sections are off.")]
    [TestCase(true, true, "true The receiver sees no satellites: check its antenna. Autosteer and sections are off.")]
    public void The_bar_says_whether_the_receiver_is_heard(bool lost, bool heard, string shown)
    {
        Assert.That(Bar(lost, heard), Is.EqualTo(shown));
    }

    // The host's Status frame, read by the page's transport.js, and what its syncGpsLost then shows.
    private static string Bar(bool lost, bool heard)
    {
        var state = new ApplicationState();
        state.Connections.IsGpsLost = state.Connections.IsReceiverLost = lost;
        state.Connections.IsReceiverWithoutPosition = heard;
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings { FieldsDirectory = "" });
        var persist = Substitute.For<IPersistentStateService>();
        persist.State.Returns(new PersistentAppState());
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.GetLocalIpAddresses().Returns(new[] { "192.168.5.10" });
        var projector = new SceneProjector(state, Substitute.For<ISectionControlService>(), Substitute.For<IToolPositionService>(),
            new ConfigurationStore(), Substitute.For<ICoverageMapService>(), Substitute.For<IJobService>(),
            Substitute.For<IConfigurationService>(), Substitute.For<IAutoSteerService>(), Substitute.For<ISmartWasCalibrationService>(), udp,
            Substitute.For<INtripProfileService>(), Substitute.For<IFieldService>(), settings,
            Substitute.For<IVehicleProfileService>(), persist);
        byte[] frame = WireCodec.EncodeStatus(projector.BuildStatus());

        var alerts = File.ReadAllText(Path.Combine(WwwRoot(), "js", "alerts.js")).Replace("\r\n", "\n");
        int from = alerts.IndexOf("function syncGpsLost(", StringComparison.Ordinal);
        Assert.That(from, Is.GreaterThanOrEqualTo(0), "syncGpsLost in alerts.js");
        var function = alerts[from..(alerts.IndexOf("\n}\n", from, StringComparison.Ordinal) + 3)];
        return Node("""
            const sockets = [], els = {}, tr = t => t;
            globalThis.window = { addEventListener() {} };
            globalThis.document = { hidden: false, addEventListener() {},
              getElementById: id => els[id] ??= { body: { textContent: '' }, querySelector() { return this.body; }, classList: { toggle(c, on) { els[id].on = on; } } } };
            globalThis.location = { protocol: 'http:', host: 'host', reload() {} };
            globalThis.setInterval = () => 0;
            globalThis.setTimeout = () => 0;
            class FakeSocket {
              constructor() { this.readyState = 0; sockets.push(this); }
              send() {}
              close() {}
            }
            FakeSocket.CONNECTING = 0; FakeSocket.OPEN = 1;
            globalThis.WebSocket = FakeSocket;

            """ + File.ReadAllText(Path.Combine(WwwRoot(), "transport.js")) + "\n" + $$"""
            {{function}}
            const b = Buffer.from('{{Convert.ToBase64String(frame)}}', 'base64');
            window.RemoteTransport.create({ onStatusBar: s => { syncGpsLost(s); process.stdout.write(els.gpslost.on + ' ' + els.gpslost.body.textContent); } }).start();
            sockets[0].readyState = 1; sockets[0].onopen();
            sockets[0].onmessage({ data: b.buffer.slice(b.byteOffset, b.byteOffset + b.length) });
            """);
    }

    private static string Node(string script)
    {
        var path = Path.Combine(Path.GetTempPath(), "aow-gpslost-" + Guid.NewGuid().ToString("N") + ".js");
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

    private static string WwwRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        Assert.That(dir, Is.Not.Null, "Could not locate repo root (AgOpenWeb.sln) from test base dir.");
        return Path.Combine(dir!.FullName, "Shared", "AgOpenWeb.RemoteServer", "wwwroot");
    }
}
