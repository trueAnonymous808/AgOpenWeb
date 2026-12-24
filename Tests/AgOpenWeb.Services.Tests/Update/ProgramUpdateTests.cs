// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AgOpenWeb.Services.Update;
using NUnit.Framework;

namespace AgOpenWeb.Services.Tests.Update;

/// <summary>The program's own update: what is offered, what is refused, and the files changed at a start and put back.</summary>
[TestFixture]
public class ProgramUpdateTests
{
    private string _root = "", _program = "", _stick = "";

    [SetUp]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "aow-update-" + Guid.NewGuid().ToString("N"));
        _program = Path.Combine(_root, "program");
        _stick = Path.Combine(_root, "stick");
        Directory.CreateDirectory(Path.Combine(_program, "Assets"));
        Directory.CreateDirectory(_stick);
        Put("AgOpenWeb.Desktop.dll", "old");
        Put("Assets/a.txt", "old a");
        Put("mine.txt", "mine");
    }

    [TearDown] public void TearDown() => Directory.Delete(_root, true);

    private void Put(string name, string text) => File.WriteAllText(Path.Combine(_program, name), text);
    private string Text(string name) => File.ReadAllText(Path.Combine(_program, name));
    private bool Has(string name) => File.Exists(Path.Combine(_program, name)) || Directory.Exists(Path.Combine(_program, name));

    private static byte[] Package(bool program = true)
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            void Add(string name, string text) { using var w = new StreamWriter(zip.CreateEntry("agopenweb-win-x64/" + name).Open()); w.Write(text); }
            if (program) Add("AgOpenWeb.Desktop.dll", "new");
            Add("Assets/a.txt", "new a");
            Add("extra.dll", "extra");
        }
        return bytes.ToArray();
    }

    private sealed class Web(string release, byte[] file, bool dead = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) => dead
            ? throw new HttpRequestException("no line")
            : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = request.RequestUri!.AbsoluteUri == ProgramUpdate.Releases ? new StringContent(release) : new ByteArrayContent(file) });
    }

    private ProgramUpdate Update(byte[] file, string tag = "v26.12.30.1", byte[]? sumOf = null, bool sum = true, bool dead = false, bool can = true)
    {
        string release = JsonSerializer.Serialize(new
        {
            tag_name = tag,
            body = "notes",
            assets = new[] { new { name = "agopenweb-win-x64.zip", size = file.Length, browser_download_url = "https://example.test/f.zip",
                digest = sum ? "sha256:" + Convert.ToHexString(SHA256.HashData(sumOf ?? file)).ToLowerInvariant() : null } },
        });
        return new ProgramUpdate(_program, "26.12.24.2+abc", () => new[] { _stick }, () => new HttpClient(new Web(release, file, dead)), "agopenweb-win-x64.zip", can);
    }

    private static ProgramUpdate.View Wait(ProgramUpdate u)
    {
        Assert.That(() => u.Look().State, Is.EqualTo("").After(10_000, 10));
        return u.Look();
    }

    private ProgramUpdate.View CheckAndGet(ProgramUpdate u)
    {
        Assert.That(u.Check(), Is.True);
        Assert.That(Wait(u).IsNewer, Is.True);
        Assert.That(u.Get(), Is.True);
        return Wait(u);
    }

    [Test]
    public void A_newer_release_is_downloaded_and_takes_its_place_at_the_next_start()
    {
        var view = CheckAndGet(Update(Package()));
        Assert.That((view.Ready, view.Error), Is.EqualTo(("26.12.30.1", (string?)null)));
        Assert.That(Text("AgOpenWeb.Desktop.dll"), Is.EqualTo("old"), "nothing changes while the program runs");

        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.True, "changed: start again");
        Assert.That((Text("AgOpenWeb.Desktop.dll"), Text("Assets/a.txt"), Text("extra.dll"), Text("mine.txt")), Is.EqualTo(("new", "new a", "extra", "mine")));
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False, "the new version goes on");
        ProgramFiles.Started(_program);
        Assert.That(Has(ProgramFiles.OldFolder) || Has(ProgramFiles.NewFolder) || Has("update-state.json") || Has("update-ready.json"), Is.False);
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
    }

    [Test]
    public void A_version_that_never_gets_running_is_taken_back_and_not_tried_again()
    {
        CheckAndGet(Update(Package()));
        ProgramFiles.AtStart(_program, _ => { });
        ProgramFiles.AtStart(_program, _ => { });   // the new one starts, and dies before Started
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.True, "put back: start again");
        Assert.That((Text("AgOpenWeb.Desktop.dll"), Text("Assets/a.txt"), Has("extra.dll")), Is.EqualTo(("old", "old a", false)));
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
        Assert.That(Text("AgOpenWeb.Desktop.dll"), Is.EqualTo("old"));
        ProgramFiles.Started(_program);
        Assert.That(Has(ProgramFiles.OldFolder) || Has(ProgramFiles.NewFolder), Is.False, "nothing is left of it");
    }

    [Test]
    public void A_change_cut_off_half_way_is_put_back()
    {
        CheckAndGet(Update(Package()));
        // the power went after one file: the state says not done
        Directory.CreateDirectory(Path.Combine(_program, ProgramFiles.OldFolder));
        File.Move(Path.Combine(_program, "AgOpenWeb.Desktop.dll"), Path.Combine(_program, ProgramFiles.OldFolder, "AgOpenWeb.Desktop.dll"));
        Put("AgOpenWeb.Desktop.dll", "new");
        Put("update-state.json", """{"Version":"26.12.30.1","Done":false,"Starts":0,"Added":["extra.dll"]}""");
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.True);
        Assert.That((Text("AgOpenWeb.Desktop.dll"), Text("Assets/a.txt")), Is.EqualTo(("old", "old a")));
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
    }

    [Test]
    public void A_damaged_download_changes_nothing()
    {
        var view = CheckAndGet(Update(Package(), sumOf: new byte[] { 1 }));
        Assert.That((view.Ready, view.Error), Is.EqualTo(((string?)null, "The download is damaged: nothing was changed")));
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
    }

    [Test]
    public void The_same_or_an_older_version_and_one_without_a_sum_are_not_downloaded()
    {
        foreach (var u in new[] { Update(Package(), "v26.12.24.2"), Update(Package(), "v26.12.9.4"), Update(Package(), sum: false), Update(Package(), can: false) })
        {
            u.Check();
            Wait(u);
            Assert.That(u.Get(), Is.False);
        }
    }

    [Test]
    public void Without_the_internet_it_says_so()
    {
        var u = Update(Package(), dead: true);
        u.Check();
        Assert.That(Wait(u).Error, Is.EqualTo("No answer from the internet"));
    }

    [Test]
    public void A_stick_without_a_package_or_with_something_else_is_refused()
    {
        var u = Update(Package());
        Assert.That(u.FromStick(), Is.True);
        Assert.That(Wait(u).Error, Is.EqualTo("No update package on a USB stick"));
        File.WriteAllBytes(Path.Combine(_stick, "agopenweb-win-x64.zip"), Package(program: false));
        u.FromStick();
        Assert.That(Wait(u).Error, Is.EqualTo("This is not a package of this program"));
        Assert.That(Has(ProgramFiles.NewFolder), Is.False);
    }

    [Test]
    public void A_package_on_a_stick_tells_its_own_version()
    {
        // a real assembly, newer than the "program" of this test: its version is 0.0.0.1 at least
        string own = typeof(ProgramUpdate).Assembly.Location;
        string file = Path.Combine(_stick, "agopenweb-win-x64.zip");
        using (var zip = ZipFile.Open(file, ZipArchiveMode.Create)) zip.CreateEntryFromFile(own, "agopenweb-win-x64/AgOpenWeb.Desktop.dll");
        var u = new ProgramUpdate(_program, "0.0.0.0", () => new[] { _stick }, package: "agopenweb-win-x64.zip", can: true);
        u.FromStick();
        Assert.That(Wait(u).Ready, Is.EqualTo(System.Reflection.AssemblyName.GetAssemblyName(own).Version!.ToString()));
    }
}
