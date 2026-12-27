// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Net;
using System.Text;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Configurator;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using AgOpenWeb.Services.Network;
using NSubstitute;

namespace AgOpenWeb.Services.Tests.Configurator;

/// <summary>What stands behind AgIO's windows on the page: the module configurator's jobs, the ISOBUS program and the UDP monitor.</summary>
[TestFixture]
public class AgIoServicesTests
{
    private static readonly IPEndPoint Module = new(IPAddress.Parse("192.168.5.126"), 5126);

    private static async Task<ModuleConfigurator.State> Done(ModuleConfigurator c)
    {
        for (int i = 0; i < 400; i++)
        {
            var s = c.Look(0);
            if (s.Job.Length == 0) return s;
            await Task.Delay(25);
        }
        throw new TimeoutException("the job did not end");
    }

    private static byte[] Reply(int port, byte[] body)
    {
        var d = new byte[7 + body.Length];
        d[0] = 0x80; d[1] = 0x81; d[2] = 0x78; d[3] = 0xB0; d[4] = (byte)(1 + body.Length); d[5] = (byte)port;
        body.CopyTo(d, 6);
        return d;
    }

    // A module that hands each command to a UM982, which repeats it with "OK".
    private static IUdpCommunicationService WithUm982(List<string> sent)
    {
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.SendToModulePort(Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<IPAddress?>()).Returns(call =>
        {
            string cmd = Encoding.ASCII.GetString(call.Arg<byte[]>()).Trim();
            int port = call.Arg<int>() == 2234 ? 2 : 1;
            sent.Add(port + " " + cmd);
            _ = Task.Run(() => udp.DataReceived += Raise.EventWith(udp, new UdpDataReceivedEventArgs
            {
                Data = Reply(port, Encoding.ASCII.GetBytes("$command," + cmd + ",response: OK*00\r\n")), PGN = 0xB0, RemoteEndPoint = Module,
            }));
            return true;
        });
        return udp;
    }

    [Test]
    public async Task A_command_goes_to_the_chosen_receiver_and_its_answer_is_logged()
    {
        var sent = new List<string>();
        using var c = new ModuleConfigurator(WithUm982(sent));
        c.Start("port", "2");
        await Done(c);
        Assert.That(c.Start("command", "UNLOG"), Is.True);
        var s = await Done(c);

        Assert.That(s.Port, Is.EqualTo(2));
        Assert.That(sent, Is.EqualTo(new[] { "2 UNLOG" }));
        Assert.That(s.Log.Last(), Does.EndWith("> UNLOG  OK"));
        Assert.That(c.Look(s.Next).Log, Is.Empty, "only what is new");
    }

    [Test]
    public async Task The_baud_rate_to_the_module_is_never_sent()
    {
        var sent = new List<string>();
        using var c = new ModuleConfigurator(WithUm982(sent));
        c.Start("command", "CONFIG COM1 115200");
        await Done(c);
        Assert.That(sent, Is.Empty);
    }

    [Test]
    public async Task Nothing_is_written_while_the_tractor_works()
    {
        var sent = new List<string>();
        using var c = new ModuleConfigurator(WithUm982(sent)) { Working = () => true };
        foreach (string job in new[] { "command", "save", "preset", "net", "usb" })
        {
            c.Start(job, job == "preset" ? "UM982: TDCP raw data on" : "0");
            await Done(c);
        }
        Assert.That(sent, Is.Empty);
        Assert.That(c.Look(0).Log.Count(l => l.Contains("Not now")), Is.EqualTo(5));
    }

    [Test]
    public async Task One_job_at_a_time_and_a_silent_module_says_so()
    {
        var udp = Substitute.For<IUdpCommunicationService>();
        udp.SendToModulePort(Arg.Any<byte[]>(), Arg.Any<int>(), Arg.Any<IPAddress?>()).Returns(true);
        using var c = new ModuleConfigurator(udp);
        Assert.That(c.Start("detect", ""), Is.True);
        Assert.That(c.Start("save", ""), Is.False);
        Assert.That(c.Start("no such job", ""), Is.False);
        var s = await Done(c);
        Assert.That(s.Receiver, Is.Empty);
        Assert.That(s.Log.Last(), Does.Contain("No answer"));
    }

    [Test]
    public void The_isobus_choice_is_kept_within_what_the_adapter_has()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings());
        using var iso = new TaskControllerProcess(settings, null, new TaskControllerFiles("nowhere", "nowhere", installed: () => []), linux: false);
        iso.Choose("InnoMaker-USB2CAN", 9);
        Assert.That((iso.Look(0).Adapter, iso.Look(0).Channel), Is.EqualTo(("InnoMaker-USB2CAN", 2)));
        iso.Choose("something else", 1);
        Assert.That(iso.Look(0).Adapter, Is.EqualTo("InnoMaker-USB2CAN"));

        iso.Start();
        var s = iso.Look(0);
        Assert.That((s.Installed, s.Running), Is.EqualTo((false, false)));
        if (s.Supported) Assert.That(s.Log.Single(), Does.Contain("not installed"));
        Assert.That(settings.Settings.IsobusRuns, Is.False, "what never ran is not started with the program");
    }

    [Test]
    public void A_can_bus_where_nobody_answers_is_noticed()
    {
        const string notSent = "[TC Status] Failed to send TC Status message!";
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings());
        using var iso = new TaskControllerProcess(settings, null, new TaskControllerFiles("nowhere", "nowhere", installed: () => []), linux: true);

        iso.Heard("Started", 100);
        Assert.That(iso.Silent(101), Is.False, "nothing went wrong");
        for (double t = 102; t <= 104; t += 2) iso.Heard(notSent, t);
        Assert.That(iso.Silent(105), Is.False, "one that has only just come onto the bus");
        for (double t = 106; t <= 110; t += 2) { iso.Heard(notSent, t); iso.Heard("something else", t + 1); }
        Assert.That(iso.Silent(111), Is.True, "nothing sent for 8 s");
        Assert.That(iso.Silent(116), Is.False, "the cable is in: it says it no more");
        iso.Heard(notSent, 120);
        Assert.That(iso.Silent(120), Is.False, "once more is not for a while");
        Assert.That(iso.Look(0).Log.Count(l => l == notSent), Is.EqualTo(6), "the lines are kept as they are");
        Assert.That(iso.Look(0).BusSilent, Is.False, "it does not run");
    }

    /// <summary>With an adapter on the network it ends when that does not answer as it starts, and nobody started it again.</summary>
    [Test]
    public void The_task_controller_is_started_again_when_it_ends_by_itself_until_it_is_told_to_stop()
    {
        if (!TaskControllerProcess.Supported) Assert.Ignore("no programs here");
        bool windows = OperatingSystem.IsWindows();
        string dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        string program = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, "tc")).FullName, TaskControllerFiles.ProgramName + (windows ? ".exe" : ""));
        try
        {
            // a program that ends at once
            File.Copy(windows ? Path.Combine(Environment.SystemDirectory, "where.exe") : "/usr/bin/true", program);
            var settings = Substitute.For<ISettingsService>();
            settings.Settings.Returns(new AppSettings());
            bool another = false;
            int looked = 0;
            using var iso = new TaskControllerProcess(settings, null, new TaskControllerFiles(dir, dir, windows, installed: () => [new TaskControllerFiles.Copy(program, new Version(1, 0))]), linux: true)
                { AgainAfterS = 0.05, Others = _ => { if (!another) return []; looked++; return [new System.Diagnostics.Process()]; } };
            int Started() => iso.Look(0).Log.Count(l => l.StartsWith(">>> AOG-TaskController started", StringComparison.Ordinal));

            iso.Start();
            Assert.That(() => Started(), Is.GreaterThanOrEqualTo(4).After(20000, 20), string.Join("\n", iso.Look(0).Log));
            Assert.That(settings.Settings.IsobusRuns, Is.True);
            iso.AgainAfterS = 30;
            Assert.That(() => iso.Look(0).Again, Is.True.After(20000, 20), "ended, and waits: the window can stop it");

            iso.Stop();
            Assert.That((iso.Look(0).Again, iso.Look(0).Running, settings.Settings.IsobusRuns), Is.EqualTo((false, false, false)));
            iso.AgainAfterS = 0.05;
            int then = Started();
            Thread.Sleep(400);
            Assert.That(Started(), Is.EqualTo(then), "told to stop, it is left alone");

            // another program's is not ended for it, and it goes on by itself once that is gone
            iso.Start();
            another = true;
            Assert.That(() => looked, Is.GreaterThanOrEqualTo(3).After(20000, 20));
            int held = Started();
            Thread.Sleep(400);
            Assert.That(Started(), Is.EqualTo(held), "the adapter is another program's now");
            another = false;
            Assert.That(() => Started(), Is.GreaterThan(held).After(20000, 20));
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void An_isobus_adapter_on_the_network_has_an_address_and_does_not_start_without_it(bool linux)
    {
        string dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(Path.Combine(dir, "taskcontroller"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "taskcontroller", "AOG-TaskController"), "");
            var settings = Substitute.For<ISettingsService>();
            settings.Settings.Returns(new AppSettings());
            using var iso = new TaskControllerProcess(settings, null, new TaskControllerFiles(dir, "nowhere", windows: false, installed: () => []), linux);
            iso.Choose("Proemion", 1);
            Assert.That((iso.Look(0).Adapter, iso.Look(0).Channel, iso.Look(0).Address), Is.EqualTo(("Proemion", 1, "")));
            iso.Start();
            if (iso.Look(0).Supported) Assert.That(iso.Look(0).Log.Single(), Does.Contain("address"));
            Assert.That(settings.Settings.IsobusRuns, Is.False);

            iso.Choose("Proemion", 1, " 192.168.5.60:2000 ");
            Assert.That(iso.Look(0).Address, Is.EqualTo("192.168.5.60:2000"));
            iso.Choose("Proemion", 1, "1.2.3.4 --log2file");
            Assert.That(iso.Look(0).Address, Is.EqualTo("192.168.5.60:2000"), "not an address");
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestCase(null)]
    [TestCase("{ damaged")]
    [TestCase("{\"vtEnabled\": false, \"subnet\": [192, 168, 5]}")]
    public void The_task_controller_is_told_to_answer_on_this_device_and_keeps_its_other_settings(string? before)
    {
        string dir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), file = Path.Combine(dir, "AOG-TaskController", "settings.json");
        try
        {
            if (before != null) { Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, before); }
            TaskControllerProcess.HeardOnThisDevice(file);
            using var now = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            Assert.That(now.RootElement.GetProperty("subnet").EnumerateArray().Select(n => n.GetInt32()), Is.EqualTo(new[] { 127, 0, 0 }));
            Assert.That(now.RootElement.TryGetProperty("vtEnabled", out var vt) && !vt.GetBoolean(), Is.EqualTo(before?.Contains("vtEnabled") == true));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public void The_monitor_listens_only_while_it_is_looked_at()
    {
        var udp = Substitute.For<IUdpCommunicationService>();
        using var m = new UdpMonitor(udp);
        void Heard(byte pgn, string text = "") => udp.DataReceived += Raise.EventWith(udp, new UdpDataReceivedEventArgs { PGN = pgn, Data = Encoding.ASCII.GetBytes(text), RemoteEndPoint = Module });
        Heard(253);
        Assert.That(m.Look(0, false).Log, Is.Empty);
        Heard(253);
        Heard(0, "$GNGGA,1");
        udp.PacketSent += Raise.Event<Action<byte[], IPEndPoint>>(new byte[] { 0x80, 0x81, 0x7F, 254, 0 }, Module);
        var s = m.Look(0, true);
        Assert.That(s.Log.Count, Is.EqualTo(2));
        Assert.That(s.Log[0], Does.EndWith("192.168.5.126:5126  <  253"));
        Assert.That(s.Log[1], Does.EndWith("192.168.5.126:5126  >  254"));
        Heard(0, "$GNGGA,2");
        Assert.That(m.Look(s.Next, true).Log.Single(), Does.EndWith("$GNGGA,2"));
    }
}
