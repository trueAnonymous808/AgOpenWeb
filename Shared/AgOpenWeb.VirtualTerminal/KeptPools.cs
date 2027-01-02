// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using SharpIsoTerm;

namespace AgOpenWeb.VirtualTerminal;

/// <summary>The page sets the implements ask to keep, as files: the library's store, but that one never kept counts as removed.</summary>
public sealed class KeptPools(string folder) : IPoolStore
{
    private readonly FilePoolStore _files = new(folder);

    public bool Save(ulong name, ReadOnlySpan<byte> label, ReadOnlySpan<byte> pool, bool append) => _files.Save(name, label, pool, append);
    public byte[]? Load(ulong name, ReadOnlySpan<byte> label) => _files.Load(name, label);
    public IEnumerable<byte[]> List(ulong name, int labelLength) => _files.List(name, labelLength);
    public bool RemoveAll(ulong name, int labelLength) => _files.RemoveAll(name, labelLength);

    /// <summary>The library's own throws when nothing of this implement was ever kept, and the implement is told that it failed.</summary>
    public bool Remove(ulong name, ReadOnlySpan<byte> label)
    {
        try { return _files.Remove(name, label); }
        catch (DirectoryNotFoundException) { return true; }
    }
}
