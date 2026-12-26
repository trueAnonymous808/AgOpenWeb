// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Models;
using AgOpenWeb.Services.Interfaces;
using AgOpenWeb.Services.Isobus;
using NSubstitute;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Configurator;

/// <summary>AOG-TaskController: the one that comes with the program, a newer one, and which of them is used.</summary>
[TestFixture]
public class TaskControllerFilesTests
{
    private string _root = "", _program = "", _data = "";
    private readonly List<string> _steps = new();

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "aow-tc-" + Guid.NewGuid().ToString("N"));
        _program = Path.Combine(_root, "program");
        _data = Path.Combine(_root, "data");
        _steps.Clear();
    }

    [TearDown] public void TearDown() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private static string Put(string dir, string name, string version)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "version.txt"), version + "\n");
        File.WriteAllText(Path.Combine(dir, name), version);
        return Path.Combine(dir, name);
    }

    private sealed class Web(string release, byte[] file, bool dead = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => dead
            ? throw new HttpRequestException("no line")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.ToString() == TaskControllerFiles.Releases ? new StringContent(release) : new ByteArrayContent(file),
            });
    }

    private static string Release(string version, byte[] file, bool damaged = false)
    {
        string sum = "sha256:" + Convert.ToHexString(SHA256.HashData(damaged ? new byte[] { 1 } : file)).ToLowerInvariant();
        string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "aarch64" : "x86_64";
        object Asset(string name) => new { name, size = file.Length, digest = sum, browser_download_url = "https://example.test/" + name };
        return JsonSerializer.Serialize(new { tag_name = "v" + version, assets = new[] { Asset($"AOG-TaskController-{version}-win64.exe"), Asset($"AOG-TaskController-v{version}-linux-{arch}.tar.gz") } });
    }

    private static byte[] Package(string text)
    {
        using var bytes = new MemoryStream();
        using (var gz = new GZipStream(bytes, CompressionMode.Compress, true))
        using (var tar = new TarWriter(gz))
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "AOG-TaskController-x/bin/AOG-TaskController") { DataStream = new MemoryStream(Encoding.ASCII.GetBytes(text)) });
        return bytes.ToArray();
    }

    private TaskControllerFiles Files(bool windows, HttpMessageHandler web, Func<string, Task>? install = null, params TaskControllerFiles.Copy[] installed) =>
        new(_program, _data, windows, () => new HttpClient(web, false), () => installed, install);

    [Test]
    public void The_newest_is_used_and_of_two_alike_the_one_that_came_with_the_program()
    {
        using var none = new Web("", []);
        Assert.That(Files(true, none).Find(), Is.Null);
        string beside = Put(Path.Combine(_program, "taskcontroller"), "AOG-TaskController.exe", "1.10.0");
        Assert.That(Files(true, none).Find()!.Path, Is.EqualTo(beside));
        Assert.That(Files(true, none, null, new TaskControllerFiles.Copy("same", new Version(1, 10, 0))).Find()!.Path, Is.EqualTo(beside));
        Assert.That(Files(true, none, null, new TaskControllerFiles.Copy("newer", new Version(1, 11, 0))).Find()!.Path, Is.EqualTo("newer"));
    }

    [Test]
    [Platform(Exclude = "MacOsX", Reason = "There is no AOG-TaskController for it")]
    public async Task On_linux_the_newer_one_goes_into_the_data_folder_and_the_older_download_goes()
    {
        Put(Path.Combine(_program, "taskcontroller"), "AOG-TaskController", "1.10.0");
        Put(Path.Combine(_data, "TaskController", "1.10.5"), "AOG-TaskController", "1.10.5");
        byte[] package = Package("new one");
        using var web = new Web(Release("1.11.0", package), package);
        var files = Files(false, web);
        Assert.That(files.Look(files.Find()).IsNewer, Is.False, "not asked yet");
        await files.Check();
        var seen = files.Look(files.Find());
        Assert.That((seen.Version, seen.Newest, seen.IsNewer), Is.EqualTo(("1.10.5", "1.11.0", true)));

        await files.Get(() => _steps.Add("stop"), () => _steps.Add("after"));
        var now = files.Find()!;
        Assert.That(File.ReadAllText(now.Path), Is.EqualTo("new one"));
        Assert.That(Directory.GetDirectories(Path.Combine(_data, "TaskController")), Is.EqualTo(new[] { Path.GetDirectoryName(now.Path) }));
        Assert.That(_steps, Is.EqualTo(new[] { "stop", "after" }));
        seen = files.Look(now);
        Assert.That((seen.Version, seen.IsNewer, seen.State, seen.Error), Is.EqualTo(("1.11.0", false, "", (string?)null)));
    }

    [Test]
    [Platform(Exclude = "MacOsX", Reason = "There is no AOG-TaskController for it")]
    public async Task A_damaged_download_changes_nothing_and_stops_nothing()
    {
        Put(Path.Combine(_program, "taskcontroller"), "AOG-TaskController", "1.10.0");
        byte[] package = Package("new one");
        using var web = new Web(Release("1.11.0", package, damaged: true), package);
        var files = Files(false, web);
        await files.Check();
        await files.Get(() => _steps.Add("stop"), () => _steps.Add("after"));
        Assert.That(files.Look(files.Find()).Error, Does.StartWith("The download is damaged"));
        Assert.That(files.Find()!.Version, Is.EqualTo(new Version(1, 10, 0)));
        Assert.That(_steps, Is.Empty);
    }

    [Test]
    public async Task On_windows_its_installer_does_it_and_a_no_to_windows_is_told()
    {
        Put(Path.Combine(_program, "taskcontroller"), "AOG-TaskController.exe", "1.10.0");
        byte[] setup = Encoding.ASCII.GetBytes("the installer");
        using var web = new Web(Release("1.11.0", setup), setup);
        var files = Files(true, web, file => { _steps.Add(File.ReadAllText(file)); return Task.CompletedTask; });
        await files.Check();
        await files.Get(() => _steps.Add("stop"), () => _steps.Add("after"));
        Assert.That(_steps, Is.EqualTo(new[] { "stop", "the installer", "after" }), "what ran before runs again, also when it was not installed");
        Assert.That(files.Look(files.Find()).Error, Is.EqualTo("The new version was not installed"));
    }

    [Test]
    public async Task Without_the_internet_nothing_is_said_and_the_same_version_is_not_offered()
    {
        Put(Path.Combine(_program, "taskcontroller"), "AOG-TaskController.exe", "1.10.0");
        using var dead = new Web("", [], dead: true);
        var files = Files(true, dead);
        await files.Check();
        var s = files.Look(files.Find());
        Assert.That((s.Newest, s.IsNewer, s.State, s.Error), Is.EqualTo(((string?)null, false, "", (string?)null)));

        using var same = new Web(Release("1.10.0", [1]), [1]);
        files = Files(true, same);
        await files.Check();
        Assert.That(files.Look(files.Find()).IsNewer, Is.False);
        await files.Get(() => _steps.Add("stop"), () => _steps.Add("after"));
        Assert.That(_steps, Is.Empty);
    }

    [Test]
    public void On_linux_the_adapters_are_the_systems_own_and_the_one_on_the_network()
    {
        var settings = Substitute.For<ISettingsService>();
        settings.Settings.Returns(new AppSettings());
        using var none = new Web("", []);
        using var iso = new TaskControllerProcess(settings, null, Files(false, none), linux: true);
        iso.Choose("SocketCAN", 2);
        var s = iso.Look(0);
        Assert.That((string.Join(" ", s.Adapters.Select(a => a.Name)), s.Adapter, s.Channel), Is.EqualTo(("SocketCAN Proemion", "SocketCAN", 2)));
    }

    /// <summary>What Platforms/AgOpenWeb.Desktop puts beside the program is there, for each computer it is published for.</summary>
    [Test]
    public void The_program_carries_one_for_each_computer_with_its_licence()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        string from = Path.Combine(dir!.FullName, "ThirdParty", "AOG-TaskController");
        foreach (string file in new[] { "win-x64/AOG-TaskController.exe", "linux-x64/AOG-TaskController", "linux-arm64/AOG-TaskController", "LICENSE" })
            Assert.That(File.Exists(Path.Combine(from, file)), Is.True, file);
        string version = File.ReadAllText(Path.Combine(from, "version.txt")).Trim();
        Assert.That(Version.TryParse(version, out _), Is.True);
        Assert.That(File.ReadAllText(Path.Combine(from, "README.md")), Does.Contain("AOG-TaskController-" + version + "-win64.exe"), "the sums are of this version");
    }
}
