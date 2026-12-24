// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Services.Profile;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgOpenWeb.Services.Storage;

/// <summary>
/// Fields, vehicles and tools to a USB stick and back, for another tractor's screen or a new one.
///
/// <para>To the stick: a new folder each time, <c>AgOpenWeb/export_&lt;time&gt;</c> with <c>Fields</c>, <c>Vehicles</c> and
/// <c>Tools</c> as in the data folder. From the stick: these, AgOpenOS's own exports, a copied data folder, and AgOpenGPS's
/// (its vehicle and tool profiles are converted). Nothing here is ever written over: a field that is here stays, a vehicle or
/// tool of the same name with other settings comes beside it as "Name (2)".</para>
///
/// <para>Nothing on a stick is trusted: only drives and names that were found are used, links are not followed, and a profile
/// is brought in only if it can be read. Works on files alone, so any thread may call it.</para>
/// </summary>
public sealed class StickTransfer
{
    public const string Fields = "Fields", Vehicles = "Vehicles", Tools = "Tools";
    public static readonly string[] Kinds = { Fields, Vehicles, Tools };
    /// <summary>More folders to take for sticks, separated as in PATH: for a system that mounts them elsewhere.</summary>
    public const string EnvVar = "AGOPENWEB_STICKS";
    private const long MaxProfileBytes = 8 << 20;

    public sealed record Drive(string Path, string Label, long Free);
    /// <summary>What is <paramref name="Here"/> already is not brought in again.</summary>
    public sealed record Item(string Kind, string Name, long Bytes, DateTime Time, bool Here = false);
    public sealed record Source(string Id, IReadOnlyList<Item> Items);
    /// <param name="Done">Copied, under the name they have now.</param>
    /// <param name="Problem">Why it ended early: <c>no-stick</c>, <c>stick-full</c>, <c>error</c>; null when it did not.</param>
    public sealed record Result(IReadOnlyList<string> Done, IReadOnlyList<string> Here, IReadOnlyList<string> Bad, string? Problem = null);

    private readonly Func<IEnumerable<string>> _roots;
    private readonly string _fields, _vehicles, _tools;

    public StickTransfer(string fields, string vehicles, string tools, Func<IEnumerable<string>>? roots = null) =>
        (_fields, _vehicles, _tools, _roots) = (fields, vehicles, tools, roots ?? Removable);

    private static IEnumerable<string> Removable()
    {
        foreach (var extra in (Environment.GetEnvironmentVariable(EnvVar) ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return extra;
        foreach (var d in DriveInfo.GetDrives())
        {
            string at = d.RootDirectory.FullName;
            if (OperatingSystem.IsWindows() ? d.DriveType == DriveType.Removable
                : at.StartsWith("/media/") || at.StartsWith("/run/media/") || at.StartsWith("/mnt/") || (OperatingSystem.IsMacOS() && at.StartsWith("/Volumes/")))
                yield return at;
        }
    }

    /// <summary>Where the sticks of this computer are (also for the program's update from a stick).</summary>
    public IEnumerable<string> Roots() => _roots().Distinct().Where(Directory.Exists);

    public IReadOnlyList<Drive> Drives()
    {
        var found = new List<Drive>();
        foreach (var root in _roots().Distinct())
        {
            try
            {
                if (!Directory.Exists(root)) continue;       // a card reader without a card
                var info = new DriveInfo(root);
                string label = OperatingSystem.IsWindows() ? $"{info.VolumeLabel} ({root.TrimEnd('\\', '/')})".Trim() : Path.GetFileName(root.TrimEnd('/'));
                found.Add(new Drive(root, label, info.AvailableFreeSpace));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return found;
    }

    /// <summary>What can go to a stick.</summary>
    public IReadOnlyList<Item> Here() => Items(_fields, _vehicles, _tools).ToList();

    /// <summary>What the stick has, the newest export first.</summary>
    public IReadOnlyList<Source> Sources(string drive)
    {
        if (Drives().All(d => d.Path != drive)) return Array.Empty<Source>();
        var sources = new List<Source>();
        foreach (var id in SourceIds(drive))
        {
            string at = Path.Combine(drive, id);
            var items = Items(Path.Combine(at, Fields), Path.Combine(at, Vehicles), Path.Combine(at, Tools)).Concat(AgOpenGpsItems(at))
                .Select(i => i with { Here = IsHere(at, i) }).ToList();
            if (items.Count > 0) sources.Add(new Source(id, items));
        }
        return sources;
    }

    private static IEnumerable<string> SourceIds(string drive)
    {
        var exports = new[] { "AgOpenWeb", "AgOpenOS" }.SelectMany(top => Folders(Path.Combine(drive, top)).Select(n => Path.Combine(top, n)))
            .Where(id => Path.GetFileName(id) is var n && (n == "auto" || n.StartsWith("export_") || n.StartsWith("fields_") || n.StartsWith("backup_")));
        return exports.OrderByDescending(id => Directory.GetLastWriteTimeUtc(Path.Combine(drive, id))).ThenByDescending(id => id, StringComparer.Ordinal)
            .Concat(new[] { "AgOpenWeb", "AgOpenGPS", "" });
    }

    /// <summary>Copies these to a new folder on the stick.</summary>
    public Result Export(string drive, IReadOnlyList<(string Kind, string Name)> wanted, DateTime now)
    {
        if (Drives().FirstOrDefault(d => d.Path == drive) is not { } stick) return new Result(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), "no-stick");
        var items = Here().Where(i => wanted.Contains((i.Kind, i.Name))).ToList();
        if (items.Sum(i => i.Bytes) > stick.Free - (1 << 20)) return Ended("stick-full");
        string to = Path.Combine(drive, "AgOpenWeb", "export_" + now.ToString("yyyy-MM-dd_HH-mm-ss", System.Globalization.CultureInfo.InvariantCulture));
        if (items.Count == 0 || Directory.Exists(to)) return Ended("error");
        try
        {
            foreach (var i in items) CopyItem(Folder(i.Kind), i, Path.Combine(to, i.Kind), i.Name);
            return new Result(items.Select(i => i.Name).ToList(), Array.Empty<string>(), Array.Empty<string>());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(to);      // half an export would look like a whole one
            bool there = Drives().FirstOrDefault(d => d.Path == drive) is { } left;
            return Ended(!there ? "no-stick" : new DriveInfo(drive).AvailableFreeSpace < (4 << 20) ? "stick-full" : "error");
        }
    }

    /// <summary>Brings these in from one of the stick's <see cref="Sources"/>, each whole or not at all.</summary>
    public Result Import(string drive, string source, IReadOnlyList<(string Kind, string Name)> wanted)
    {
        if (Sources(drive).FirstOrDefault(s => s.Id == source) is not { } from) return Ended("no-stick");
        List<string> done = new(), here = new(), bad = new();
        string at = Path.Combine(drive, source), part = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_vehicles))!, ".import-" + Guid.NewGuid().ToString("N"));
        string? problem = null, converted = null;
        try
        {
            foreach (var item in from.Items.Where(i => wanted.Contains((i.Kind, i.Name))))
            {
                if (item.Here) { here.Add(item.Name); continue; }
                try
                {
                    string folder = Path.Combine(at, item.Kind);
                    if (item.Kind != Fields && !File.Exists(Path.Combine(folder, item.Name + ".json")))
                        folder = Path.Combine(converted ??= Convert(at, Path.Combine(part, "converted")), item.Kind);
                    if (BringIn(folder, item, Path.Combine(part, Guid.NewGuid().ToString("N"))) is { } name) done.Add(name); else bad.Add(item.Name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { bad.Add(item.Name); }
            }
            if (bad.Count > 0 && Drives().All(d => d.Path != drive)) problem = "no-stick";
        }
        finally { TryDelete(part); }
        return new Result(done, here, bad, problem);
    }

    private static Result Ended(string why) => new(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), why);

    private string? BringIn(string folder, Item item, string part)
    {
        if (item.Kind == Fields)
        {
            CopyItem(folder, item, part, "field");
            string to = Path.Combine(_fields, item.Name);
            Directory.CreateDirectory(_fields);
            if (Directory.Exists(to)) return null;
            try { Directory.Move(Path.Combine(part, "field"), to); }
            catch (IOException) when (!Directory.Exists(to))      // the fields are kept on another drive
            {
                try { CopyFolder(Path.Combine(part, "field"), to); }
                catch { TryDelete(to); throw; }
            }
            return item.Name;
        }
        CopyItem(folder, item, part, item.Name);
        var probe = item.Kind == Vehicles ? VehicleProfileJsonService.Probe(part, item.Name) : ToolProfileJsonService.Probe(part, item.Name);
        if (probe.Outcome != LoadOutcome.Ok) return null;
        string target = Folder(item.Kind), name = FreeName(target, item.Name);
        Directory.CreateDirectory(target);
        // The profile itself last: without it, what goes with it is nothing the program shows.
        foreach (var suffix in Suffixes(item.Kind).Reverse())
        {
            string file = Path.Combine(part, item.Name + suffix), to = Path.Combine(target, name + suffix);
            if (File.Exists(file)) File.Copy(file, to, overwrite: suffix != ".json");
            else File.Delete(to);       // left by a deleted profile of this name
        }
        return name;
    }

    private static string FreeName(string folder, string name)
    {
        var there = Profiles(folder).ToList();
        for (int n = 1; ; n++)
        {
            string full = Numbered(name, n);
            if (ProfileNames.Twin(there, full) is null) return full;
        }
    }

    // "Name", "Name (2)", "Name (3)"…, within the longest name allowed
    private static string Numbered(string name, int n)
    {
        string tail = n == 1 ? "" : $" ({n})";
        return name[..Math.Min(name.Length, ProfileNames.MaxLength - tail.Length)] + tail;
    }

    // ---- what is where ----

    private string Folder(string kind) => kind == Fields ? _fields : kind == Vehicles ? _vehicles : _tools;

    private static string[] Suffixes(string kind) => kind == Vehicles ? new[] { ".json" }.Concat(VehicleProfileService.CompanionSuffixes).ToArray() : new[] { ".json" };

    private bool IsHere(string at, Item i)
    {
        if (i.Kind == Fields) return ProfileNames.Twin(Folders(_fields), i.Name) != null;
        string there = Path.Combine(at, i.Kind, i.Name);
        // One of AgOpenGPS has nothing here to be compared with: its name says it.
        if (!File.Exists(there + ".json")) return File.Exists(Path.Combine(Folder(i.Kind), i.Name + ".json"));
        // Under its own name, or brought in before beside another one as "Name (2)".
        var mine = new HashSet<string>(Enumerable.Range(1, 99).Select(n => Numbered(i.Name, n)), StringComparer.OrdinalIgnoreCase);
        return Profiles(Folder(i.Kind)).Where(mine.Contains).Any(n => SameSettings(Path.Combine(Folder(i.Kind), n), there));
    }

    // The profile and, for a vehicle, its AutoSteer settings (if the stick has them). What was learnt changes with every drive.
    private static bool SameSettings(string here, string there)
    {
        try
        {
            return SameFile(here + ".json", there + ".json")
                && (!File.Exists(there + VehicleProfileService.AutoSteerSuffix) || SameFile(here + VehicleProfileService.AutoSteerSuffix, there + VehicleProfileService.AutoSteerSuffix));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool SameFile(string a, string b) => new FileInfo(a) is { Exists: true } x && x.Length == new FileInfo(b).Length
        && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    private static IEnumerable<Item> Items(string fields, string vehicles, string tools)
    {
        foreach (var name in Folders(fields))
        {
            var files = Files(Path.Combine(fields, name)).ToList();
            yield return new Item(Fields, name, files.Sum(f => f.Length), files.Select(f => f.LastWriteTimeUtc).DefaultIfEmpty().Max());
        }
        foreach (var (kind, folder) in new[] { (Vehicles, vehicles), (Tools, tools) })
            foreach (var name in Profiles(folder))
            {
                var file = new FileInfo(Path.Combine(folder, name + ".json"));
                if (file.Length <= MaxProfileBytes) yield return new Item(kind, name, Suffixes(kind).Select(s => new FileInfo(Path.Combine(folder, name + s))).Sum(f => f.Exists ? f.Length : 0), file.LastWriteTimeUtc);
            }
    }

    private static IEnumerable<string> Folders(string top) => !Directory.Exists(top) ? Array.Empty<string>()
        : new DirectoryInfo(top).EnumerateDirectories("*", Plain).Select(d => d.Name).Where(n => !n.StartsWith('.')).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase);

    private static IEnumerable<string> Profiles(string folder) => !Directory.Exists(folder) ? Array.Empty<string>()
        : new DirectoryInfo(folder).EnumerateFiles("*.json", Plain).Select(f => Path.GetFileNameWithoutExtension(f.Name))
            .Where(n => ProfileNames.WhyNot(n) is null).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase);

    // Links are left out; a file the system hides on a stick (a Mac's "._name") is no field data.
    private static readonly EnumerationOptions Plain = new() { AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System, IgnoreInaccessible = true };
    private static readonly EnumerationOptions Deep = new() { AttributesToSkip = Plain.AttributesToSkip, IgnoreInaccessible = false, RecurseSubdirectories = true };

    private static IEnumerable<FileInfo> Files(string folder) =>
        new DirectoryInfo(folder).EnumerateFiles("*", Deep).Where(f => !f.Name.StartsWith("._") && !f.Name.EndsWith(AtomicJsonFile.TempSuffix));

    // ---- copying ----

    private static void CopyItem(string folder, Item item, string to, string name)
    {
        if (item.Kind == Fields) { CopyFolder(Path.Combine(folder, item.Name), Path.Combine(to, name)); return; }
        Directory.CreateDirectory(to);
        foreach (var suffix in Suffixes(item.Kind))
            if (new FileInfo(Path.Combine(folder, item.Name + suffix)) is { Exists: true, LinkTarget: null, Length: <= MaxProfileBytes } file)
                CopyFile(file, Path.Combine(to, name + suffix));
    }

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Files(from))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            CopyFile(file, target);
        }
    }

    // Written through to the stick, which may be pulled out as soon as the page says it is done.
    private static void CopyFile(FileInfo from, string to)
    {
        using (var read = new FileStream(from.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var write = new FileStream(to, FileMode.CreateNew))
        {
            read.CopyTo(write);
            write.Flush(flushToDisk: true);
        }
        File.SetLastWriteTimeUtc(to, from.LastWriteTimeUtc);
    }

    private static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- AgOpenGPS's profiles ----

    private static readonly (string Kind, string Folder)[] AgOpenGpsFolders =
        { (Vehicles, AgOpenGpsProfileImport.VehicleProfilesFolder), (Tools, AgOpenGpsProfileImport.ToolProfilesFolder) };

    private static IEnumerable<FileInfo> Xml(string folder) => !Directory.Exists(folder) ? Array.Empty<FileInfo>()
        : new DirectoryInfo(folder).EnumerateFiles("*", Plain).Where(f => f.Extension.Equals(".xml", StringComparison.OrdinalIgnoreCase) && f.Length <= MaxProfileBytes);

    private static IEnumerable<Item> AgOpenGpsItems(string at) => AgOpenGpsFolders.SelectMany(k => Xml(Path.Combine(at, k.Folder))
        .Where(f => ProfileNames.WhyNot(Path.GetFileNameWithoutExtension(f.Name)) is null)
        .Select(f => new Item(k.Kind, Path.GetFileNameWithoutExtension(f.Name), f.Length, f.LastWriteTimeUtc)));

    private sealed class ConvertedTools(string folder) : ToolProfileService(NullLogger<ToolProfileService>.Instance, folder);

    // All of them, though only some are wanted: a tractor's gains and hitches come from its implements.
    private static string Convert(string at, string to)
    {
        foreach (var folder in AgOpenGpsFolders.Select(k => k.Folder).Append(AgOpenGpsProfileImport.EnvironmentFolder))
        {
            Directory.CreateDirectory(Path.Combine(to, folder));
            foreach (var file in Xml(Path.Combine(at, folder))) CopyFile(file, Path.Combine(to, folder, file.Name));
        }
        string vehicles = Path.Combine(to, Vehicles);
        Directory.CreateDirectory(vehicles);
        AgOpenGpsProfileImport.Run(to, vehicles, new ConvertedTools(Path.Combine(to, Tools)),
            (name, steer) => File.WriteAllText(Path.Combine(vehicles, name + VehicleProfileService.AutoSteerSuffix), JsonSerializer.Serialize(steer.ToDto())));
        return to;
    }
}
