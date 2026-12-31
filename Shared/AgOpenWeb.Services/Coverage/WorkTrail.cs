// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using AgOpenWeb.Services.Storage;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using AgOpenWeb.Models.Base;

namespace AgOpenWeb.Services.Coverage;

/// <summary>
/// The way the implement went where it worked, kept with the job's coverage: the map draws the rows of the work along it.
/// The coverage alone says only that a place is worked, so a page loaded again drew every row along the AB line, the ones
/// on the headland and in the bends too.
/// <para>
/// Sections that work side by side are one strip; a strip is the pairs of its left and right edge, as few as keep it
/// within <see cref="OffLine"/>. Called under the coverage's lock.
/// </para>
/// </summary>
internal sealed class WorkTrail
{
    /// <summary>One strip, for the page: how far its left edge is from the implement's middle (m, left negative), and
    /// left e, left n, right e, right n of each pair.</summary>
    public readonly record struct Strip(float Left, float[] Pairs);

    public const string FileName = "work-trail.bin";
    private const uint Magic = 0x4C525457;     // "WTRL" little-endian
    private const int Version = 1;
    private const double OffLine = 0.05;       // m the edges may lie beside the straight line between two pairs
    private const double MaxStep = 20;         // m between two pairs at most
    private const double MinStep = 0.3;        // m: nearer pairs give no direction
    private const double Checked = 0.1;        // m between the places looked at for that
    private const double Seam = 0.25;          // m between sections that still are one strip
    private const double MarkEvery = 60, FirstMark = 15;   // m along a strip between its direction markers, and to its first one
    private const int MaxPairs = 1_000_000;    // 16 MB; what is driven after that has rows along the track

    private sealed class Line
    {
        public float Left;
        public readonly List<float> Pairs = new();
        public (Vec2 L, Vec2 R) From, Last;    // the last pair kept, and the newest one
        public readonly List<(Vec2 L, Vec2 R)> Since = new();
        public bool Open => Since.Count > 0;
        public double ToMark = FirstMark;      // m to the next direction marker
    }

    private readonly List<Line> _lines = new();
    private Dictionary<(int First, int End), Line> _open = new(), _before = new();
    private readonly List<(int Zone, Vec2 L, Vec2 R)> _now = new();
    private int _pairs;
    private readonly List<float> _marks = new();

    /// <summary>The direction markers: e, n of the strip's middle, the way it was driven (rad from north) and the strip's width.</summary>
    public float[] Marks() => _marks.ToArray();

    /// <summary>Something was driven since the last <see cref="Write"/>.</summary>
    public bool Changed { get; private set; }

    public void Clear()
    {
        _lines.Clear(); _open.Clear(); _before.Clear(); _now.Clear(); _marks.Clear();
        _pairs = 0;
        Changed = true;
    }

    /// <summary>A section's edges in this cycle; <see cref="EndCycle"/> follows once all sections gave theirs.</summary>
    public void Add(int zone, Vec2 left, Vec2 right) => _now.Add((zone, left, right));

    /// <param name="leftOf">How far the left edge of a section is from the implement's middle, m.</param>
    public void EndCycle(Func<int, double> leftOf)
    {
        if (_now.Count == 0 && _open.Count == 0) return;
        (_before, _open) = (_open, _before);
        _open.Clear();
        for (int i = 0; i < _now.Count;)
        {
            int end = i + 1;
            while (end < _now.Count && _now[end].Zone == _now[end - 1].Zone + 1 && Distance(_now[end - 1].R, _now[end].L) < Seam) end++;
            var (key, l, r) = ((_now[i].Zone, _now[end - 1].Zone), _now[i].L, _now[end - 1].R);
            if (!_before.Remove(key, out var line) || Distance(line.Last.L, l) + Distance(line.Last.R, r) > 10)
            {
                if (line != null) Close(line);
                line = new Line { Left = (float)leftOf(_now[i].Zone), From = (l, r), Last = (l, r) };
                Keep(line, l, r);
                _lines.Add(line);
            }
            else Go(line, l, r);
            _open[key] = line;
            i = end;
        }
        foreach (var line in _before.Values) Close(line);
        _before.Clear();
        _now.Clear();
    }

    private void Go(Line line, Vec2 l, Vec2 r)
    {
        double step = Math.Max(Distance(line.From.L, l), Distance(line.From.R, r));
        if (step < MinStep) { line.Last = (l, r); return; }
        bool bent = step > MaxStep;
        foreach (var (pl, pr) in line.Since)
            if (bent |= Beside(line.From.L, l, pl) > OffLine || Beside(line.From.R, r, pr) > OffLine) break;
        if (bent)
        {
            var (kl, kr) = line.Last;
            Keep(line, kl, kr);
            line.From = (kl, kr);
            line.Since.Clear();
        }
        if (!line.Open || Math.Max(Distance(line.Since[^1].L, l), Distance(line.Since[^1].R, r)) > Checked) line.Since.Add((l, r));
        line.Last = (l, r);
    }

    private void Close(Line line)
    {
        if (line.Open) Keep(line, line.Last.L, line.Last.R);
        line.Since.Clear();
    }

    private void Keep(Line line, Vec2 l, Vec2 r)
    {
        if (_pairs >= MaxPairs) return;
        line.Pairs.Add((float)l.Easting); line.Pairs.Add((float)l.Northing);
        line.Pairs.Add((float)r.Easting); line.Pairs.Add((float)r.Northing);
        _pairs++;
        Mark(line, line.Pairs.Count - 8);
        Changed = true;
    }

    // The markers between a pair (its place in the list) and the next one.
    private void Mark(Line line, int at)
    {
        if (at < 0) return;
        var p = line.Pairs;
        double e = (p[at] + p[at + 2]) / 2, n = (p[at + 1] + p[at + 3]) / 2;
        double de = (p[at + 4] + p[at + 6]) / 2 - e, dn = (p[at + 5] + p[at + 7]) / 2 - n, way = Math.Sqrt(de * de + dn * dn);
        for (; way > 0 && line.ToMark <= way; line.ToMark += MarkEvery)
        {
            double t = line.ToMark / way, width = Math.Abs((p[at + 6] - p[at + 4]) * dn - (p[at + 7] - p[at + 5]) * de) / way;
            _marks.Add((float)(e + t * de)); _marks.Add((float)(n + t * dn)); _marks.Add((float)Math.Atan2(de, dn)); _marks.Add((float)width);
        }
        line.ToMark -= way;
    }

    /// <summary>All strips as they are now, those being driven up to the newest place.</summary>
    public List<Strip> Strips()
    {
        var all = new List<Strip>(_lines.Count);
        foreach (var line in _lines)
        {
            int n = line.Pairs.Count;
            var pairs = new float[line.Open ? n + 4 : n];
            line.Pairs.CopyTo(pairs);
            if (line.Open)
                (pairs[n], pairs[n + 1], pairs[n + 2], pairs[n + 3]) = ((float)line.Last.L.Easting, (float)line.Last.L.Northing, (float)line.Last.R.Easting, (float)line.Last.R.Northing);
            if (pairs.Length >= 8) all.Add(new Strip(line.Left, pairs));
        }
        return all;
    }

    /// <summary>The strips as the file and the page have them: their number, then for each the left, the pairs' number and the pairs.</summary>
    public static byte[] Encode(IReadOnlyList<Strip> strips, int head = 0)
    {
        int size = head + 4;
        foreach (var s in strips) size += 8 + s.Pairs.Length * 4;
        var bytes = new byte[size];
        int o = head;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(o), strips.Count); o += 4;
        foreach (var s in strips)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(o), s.Left); o += 4;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(o), s.Pairs.Length / 4); o += 4;
            Buffer.BlockCopy(s.Pairs, 0, bytes, o, s.Pairs.Length * 4); o += s.Pairs.Length * 4;
        }
        return bytes;
    }

    /// <summary>What a save writes, taken under the lock; the file itself is written outside it.</summary>
    public byte[] TakeForSave()
    {
        var bytes = Encode(Strips(), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, Magic);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), Version);
        Changed = false;
        return bytes;
    }

    public void SaveFailed() => Changed = true;

    public static void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Write(path, bytes);
    }

    /// <summary>The job's trail in place of this one; without a file, or with one that is damaged, none.</summary>
    public void Load(string path)
    {
        Clear();
        Changed = false;
        try
        {
            if (!File.Exists(path)) return;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != Magic || BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) != Version) return;
            int count = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8)), o = 12;
            for (int i = 0; i < count && o + 8 <= bytes.Length; i++)
            {
                float left = BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(o));
                int n = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(o + 4));
                o += 8;
                if (n < 0 || n > (bytes.Length - o) / 16 || _pairs + n > MaxPairs || !float.IsFinite(left)) break;
                var pairs = new float[n * 4];
                Buffer.BlockCopy(bytes, o, pairs, 0, n * 16);
                o += n * 16;
                if (!Array.TrueForAll(pairs, float.IsFinite)) break;
                var line = new Line { Left = left };
                line.Pairs.AddRange(pairs);
                for (int at = 0; at + 8 <= pairs.Length; at += 4) Mark(line, at);
                _lines.Add(line);
                _pairs += n;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[Coverage] The way of the work could not be read: {ex.Message}");
        }
    }

    private static double Distance(Vec2 a, Vec2 b) => Math.Sqrt((a.Easting - b.Easting) * (a.Easting - b.Easting) + (a.Northing - b.Northing) * (a.Northing - b.Northing));

    private static double Beside(Vec2 a, Vec2 b, Vec2 p)
    {
        double e = b.Easting - a.Easting, n = b.Northing - a.Northing, length = Math.Sqrt(e * e + n * n);
        return length < 1e-6 ? Distance(a, p) : Math.Abs((p.Easting - a.Easting) * n - (p.Northing - a.Northing) * e) / length;
    }
}
