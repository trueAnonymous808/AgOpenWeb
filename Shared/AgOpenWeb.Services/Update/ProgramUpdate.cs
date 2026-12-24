// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AgOpenWeb.Services.Update;

/// <summary>
/// The program's own update, as AgOpenGPS's updater: looks at the releases on GitHub, downloads the package of this computer,
/// checks it against the size and SHA-256 the release gives, and unpacks it beside the program. It is put in place at the next
/// start (<see cref="ProgramFiles"/>), never while the program works. A package on a USB stick is taken the same way.
/// </summary>
public sealed class ProgramUpdate
{
    public const string Releases = "https://api.github.com/repos/trueAnonymous808/AgOpenWeb/releases/latest";

    /// <summary>What the page shows: <c>Can</c> false = this program is not updated from here (a system service, AgOpenOS, a build
    /// from source).</summary>
    public sealed record View(string Version, bool Can, string? Newest, string? Notes, bool IsNewer, string State, double Progress, string? Ready, string? Error);

    private readonly string _program;
    private readonly Func<HttpClient> _web;
    private readonly Func<IEnumerable<string>> _sticks;
    private readonly string? _package;
    private readonly bool _can;
    private readonly object _lock = new();
    private Release? _newest;
    private string _state = "";
    private string? _error;
    private double _progress;

    private sealed record Release(string Version, string Notes, string? Url, long Size, string? Sha256);

    public string Version { get; }

    public ProgramUpdate(string program, string version, Func<IEnumerable<string>> sticks, Func<HttpClient>? web = null, string? package = null, bool? can = null)
    {
        _program = program;
        Version = version.Split('+', '-')[0];
        _sticks = sticks;
        _web = web ?? NewClient;
        _package = package ?? PackageHere();
        _can = _package != null && (can ?? CanChange(program));
    }

    public View Look()
    {
        lock (_lock)
            return new View(Version, _can, _newest?.Version, _newest?.Notes, _newest != null && Newer(_newest.Version, Version), _state, _progress,
                _can ? ProgramFiles.Waiting(_program)?.Version : null, _error);
    }

    /// <summary>Asks for the newest release. False: something is being done already.</summary>
    public bool Check() => Start("checking", async () =>
    {
        using var web = _web();
        var found = Parse(await web.GetStringAsync(Releases).ConfigureAwait(false), _package);
        lock (_lock) _newest = found;
    });

    /// <summary>Downloads the newest release and makes it ready for the next start.</summary>
    public bool Get()
    {
        Release? release;
        lock (_lock) release = _newest;
        if (!_can || release?.Url == null || !Newer(release.Version, Version)) return false;
        return Start("downloading", async () =>
        {
            string file = Path.Combine(Path.GetTempPath(), "agopenweb-update-" + Guid.NewGuid().ToString("N"));
            try
            {
                await DownloadAsync(release, file).ConfigureAwait(false);
                SetState("unpacking");
                Unpack(file, release.Version);
            }
            finally { File.Delete(file); }
        });
    }

    /// <summary>Takes the package of this computer from a USB stick (put there from the releases page on another computer).</summary>
    public bool FromStick() => _can && Start("unpacking", () =>
    {
        string? file = _sticks().Select(d => Path.Combine(d, _package!)).FirstOrDefault(File.Exists);
        if (file == null) throw new InvalidDataException("No update package on a USB stick");
        Unpack(file, null);
        return Task.CompletedTask;
    });

    /// <summary>The downloaded version is not wanted after all.</summary>
    public bool Drop() => _can && Start("", () => { ProgramFiles.Forget(_program); return Task.CompletedTask; });

    private bool Start(string state, Func<Task> work)
    {
        lock (_lock)
        {
            if (_state.Length > 0) return false;
            _state = state.Length > 0 ? state : "unpacking";
            _error = null;
            _progress = 0;
        }
        _ = Task.Run(async () =>
        {
            string? error = null;
            try { await work().ConfigureAwait(false); }
            catch (InvalidDataException e) { error = e.Message; }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { error = "No answer from the internet"; }
            catch (Exception e) { error = e.Message; }
            lock (_lock) { _state = ""; _error = error; }
        });
        return true;
    }

    private void SetState(string state) { lock (_lock) _state = state; }

    private async Task DownloadAsync(Release release, string file)
    {
        using var web = _web();
        using var reply = await web.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long got = 0;
        await using (var from = await reply.Content.ReadAsStreamAsync().ConfigureAwait(false))
        await using (var to = File.Create(file))
        {
            var part = new byte[128 * 1024];
            while (true)
            {
                using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(60));   // (for each piece: a slow line may take long)
                int n = await from.ReadAsync(part, patience.Token).ConfigureAwait(false);
                if (n == 0) break;
                got += n;
                if (got > release.Size) break;
                hash.AppendData(part, 0, n);
                await to.WriteAsync(part.AsMemory(0, n)).ConfigureAwait(false);
                lock (_lock) _progress = (double)got / release.Size;
            }
        }
        if (got != release.Size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), release.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download is damaged: nothing was changed");
    }

    // the program's files of the package into the folder beside the program
    private void Unpack(string file, string? version)
    {
        ProgramFiles.Forget(_program);
        string to = Path.Combine(_program, ProgramFiles.NewFolder), whole = to + "-all";
        if (Directory.Exists(whole)) Directory.Delete(whole, true);
        try
        {
            Directory.CreateDirectory(whole);
            using (var bytes = File.OpenRead(file))
                if (_package!.EndsWith(".zip", StringComparison.Ordinal)) ZipFile.ExtractToDirectory(bytes, whole);
                else { using var plain = new GZipStream(bytes, CompressionMode.Decompress); TarFile.ExtractToDirectory(plain, whole, overwriteFiles: false); }
            string program = Directory.EnumerateFiles(whole, "AgOpenWeb.Desktop.dll", SearchOption.AllDirectories).FirstOrDefault() is { } dll
                ? Path.GetDirectoryName(dll)! : throw new InvalidDataException("This is not a package of this program");
            version ??= System.Reflection.AssemblyName.GetAssemblyName(dll).Version?.ToString() ?? "";
            if (!Newer(version, Version)) throw new InvalidDataException("The package is not newer than this program");
            Directory.Move(program, to);
            ProgramFiles.SetReady(_program, version);
        }
        catch (InvalidDataException) { ProgramFiles.Forget(_program); throw; }
        catch (Exception e) when (e is IOException or BadImageFormatException) { ProgramFiles.Forget(_program); throw new InvalidDataException("The package could not be unpacked: " + e.Message); }
        finally { if (Directory.Exists(whole)) Directory.Delete(whole, true); }
    }

    private static Release Parse(string json, string? package)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        string version = (root.GetProperty("tag_name").GetString() ?? "").TrimStart('v');
        string notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        foreach (var a in root.GetProperty("assets").EnumerateArray())
        {
            if (a.GetProperty("name").GetString() != package) continue;
            string digest = a.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            // (without the sum it cannot be checked, so it is not offered)
            if (digest.StartsWith("sha256:", StringComparison.Ordinal))
                return new Release(version, notes, a.GetProperty("browser_download_url").GetString(), a.GetProperty("size").GetInt64(), digest[7..]);
        }
        return new Release(version, notes, null, 0, null);
    }

    internal static bool Newer(string a, string b) => System.Version.TryParse(a, out var x) && System.Version.TryParse(b, out var y) && Full(x) > Full(y);
    private static Version Full(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));

    private static string? PackageHere() => (OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), RuntimeInformation.ProcessArchitecture) switch
    {
        (true, _, Architecture.X64) => "agopenweb-win-x64.zip",
        (_, true, Architecture.X64) => "agopenweb-linux-x64.tar.gz",
        (_, true, Architecture.Arm64) => "agopenweb-linux-arm64.tar.gz",
        _ => null,
    };

    // an unpacked package (with its own .NET) in a folder that may be written; a service is started by the system, not by itself
    private static bool CanChange(string program)
    {
        if (!File.Exists(Path.Combine(program, OperatingSystem.IsWindows() ? "coreclr.dll" : "libcoreclr.so"))) return false;
        if (OperatingSystem.IsWindows() ? !Environment.UserInteractive : Environment.GetEnvironmentVariable("INVOCATION_ID") != null && Environment.GetEnvironmentVariable("NOTIFY_SOCKET") != null) return false;
        try
        {
            string probe = Path.Combine(program, "update-probe");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private static HttpClient NewClient()
    {
        var web = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        web.DefaultRequestHeaders.UserAgent.ParseAdd("AgOpenWeb");
        return web;
    }
}
