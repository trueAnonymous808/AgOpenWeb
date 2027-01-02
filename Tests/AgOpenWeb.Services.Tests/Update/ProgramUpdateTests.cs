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
        _versionOf = ProgramFiles.VersionOf;
        ProgramFiles.VersionOf = path => !File.Exists(path) ? null : File.ReadAllText(path) == "old" ? "26.12.24.2" : "26.12.30.1";   // (no real program files here)
    }

    private Func<string, string?> _versionOf = null!;

    [TearDown]
    public void TearDown()
    {
        ProgramFiles.VersionOf = _versionOf;
        Directory.Delete(_root, true);
    }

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
        Assert.That(Has(ProgramFiles.NewFolder) || Has("update-state.json") || Has("update-ready.json"), Is.False);
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
    }

    private string Files => string.Join(" ", Directory.EnumerateFiles(_program, "*", SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(_program, f).Replace('\\', '/') + "=" + File.ReadAllText(f)).Where(f => !f.StartsWith("update-")).Order());

    private ProgramUpdate Updated()
    {
        CheckAndGet(Update(Package()));
        Restart();
        return Update(Package());
    }

    // closed and started again, twice where the files are changed
    private void Restart()
    {
        if (ProgramFiles.AtStart(_program, _ => { })) Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
        ProgramFiles.Started(_program);
    }

    private const string Old = "AgOpenWeb.Desktop.dll=old Assets/a.txt=old a mine.txt=mine", New = "AgOpenWeb.Desktop.dll=new Assets/a.txt=new a extra.dll=extra mine.txt=mine";

    [Test]
    public void The_version_before_is_kept_and_can_be_gone_back_to_and_forward_again()
    {
        Assert.That(Update(Package()).Look().Before, Is.Null, "none yet");
        Assert.That(Update(Package()).Back(), Is.False);
        var u = Updated();
        Restart();   // (any number of starts later)
        Assert.That(u.Look().Before, Is.EqualTo("26.12.24.2"));
        foreach (var (to, before, files) in new[] { ("26.12.24.2", "26.12.30.1", Old), ("26.12.30.1", "26.12.24.2", New), ("26.12.24.2", "26.12.30.1", Old) })
        {
            string was = Files;
            Assert.That(u.Back(), Is.True);
            Assert.That((Wait(u).Ready, u.Look().Error), Is.EqualTo((to, (string?)null)));
            Assert.That(Files, Is.EqualTo(was), "nothing changes while the program runs");
            Restart();
            Assert.That(Files, Is.EqualTo(files));
            Assert.That((u.Look().Before, u.Look().Ready), Is.EqualTo((before, (string?)null)));
        }
    }

    [Test]
    public void The_way_back_can_be_called_off_and_gives_way_to_a_newer_one()
    {
        var u = Updated();
        u.Back(); Wait(u);
        Assert.That(u.Drop(), Is.True);
        Assert.That((Wait(u).Ready, u.Look().Before), Is.EqualTo(((string?)null, "26.12.24.2")));
        Restart();
        Assert.That(Files, Is.EqualTo(New));
        u.Back(); Wait(u);
        Assert.That(CheckAndGet(u).Ready, Is.EqualTo("26.12.30.1"), "downloaded after all");
        Restart();
        Assert.That(Files, Is.EqualTo(New));
    }

    [Test]
    public void A_way_back_cut_off_half_way_changes_nothing_and_stays_open()
    {
        var u = Updated();
        u.Back(); Wait(u);
        // the power went after one file
        string old = Path.Combine(_program, ProgramFiles.OldFolder), coming = Path.Combine(_program, ProgramFiles.NewFolder);
        Directory.Move(old, coming);
        Directory.CreateDirectory(old);
        File.Delete(Path.Combine(_program, "update-before.json"));
        File.Move(Path.Combine(_program, "AgOpenWeb.Desktop.dll"), Path.Combine(old, "AgOpenWeb.Desktop.dll"));
        File.Move(Path.Combine(coming, "AgOpenWeb.Desktop.dll"), Path.Combine(_program, "AgOpenWeb.Desktop.dll"));
        Put("update-state.json", """{"Version":"26.12.24.2","Done":false,"Starts":0,"Added":[],"Back":{"Version":"26.12.24.2","Added":["extra.dll"]}}""");
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.True);
        Assert.That(Files, Is.EqualTo(New));
        Restart();
        Assert.That(u.Look().Before, Is.EqualTo("26.12.24.2"));
        u.Back(); Wait(u);
        Restart();
        Assert.That(Files, Is.EqualTo(Old));
    }

    [Test]
    public void A_file_that_is_in_use_leaves_this_version_and_the_way_back_as_they_are()
    {
        if (!OperatingSystem.IsWindows()) Assert.Ignore("Only Windows keeps a file in use from being moved");
        var u = Updated();
        u.Back(); Wait(u);
        using (new FileStream(Path.Combine(_program, "extra.dll"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.False);
        Assert.That(Files, Is.EqualTo(New));
        Restart();
        Assert.That((u.Look().Before, u.Look().Ready), Is.EqualTo(("26.12.24.2", (string?)null)));
    }

    [Test]
    public void A_version_before_that_never_gets_running_is_not_kept()
    {
        var u = Updated();
        u.Back(); Wait(u);
        ProgramFiles.AtStart(_program, _ => { });
        ProgramFiles.AtStart(_program, _ => { });   // it starts, and dies before Started
        Assert.That(ProgramFiles.AtStart(_program, _ => { }), Is.True);
        Restart();
        Assert.That(Files, Is.EqualTo(New));
        Assert.That(u.Look().Before, Is.Null);
        Assert.That(Has(ProgramFiles.OldFolder) || Has(ProgramFiles.NewFolder), Is.False);
    }

    [Test]
    public void A_program_that_is_not_updated_from_here_offers_no_way_back()
    {
        Updated();
        var u = Update(Package(), can: false);
        Assert.That((u.Look().Before, u.Back()), Is.EqualTo(((string?)null, false)));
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
