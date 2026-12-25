// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace AgOpenWeb.Services.Update;

/// <summary>A file of a GitHub release: downloaded, and checked against the size and SHA-256 the release gives.</summary>
internal static class ReleaseFile
{
    public static async Task DownloadAsync(HttpClient web, string url, long size, string? sha256, string file, Action<double> progress)
    {
        using var reply = await web.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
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
                if (got > size) break;
                hash.AppendData(part, 0, n);
                await to.WriteAsync(part.AsMemory(0, n)).ConfigureAwait(false);
                progress((double)got / size);
            }
        }
        if (got != size || !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download is damaged: nothing was changed");
    }

    public static HttpClient NewClient()
    {
        var web = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        web.DefaultRequestHeaders.UserAgent.ParseAdd("AgOpenWeb");
        return web;
    }
}
