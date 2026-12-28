// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text.RegularExpressions;
using NUnit.Framework;

namespace AgOpenWeb.RemoteServer.Tests;

/// <summary>
/// The page translates a text as a whole, when it is put on the screen: <c>tr('Alarm')</c> by itself gives
/// the English back. A text put together from pieces is found in no language file, so each piece has to be
/// translated where it is put in: <c>I18n.text(tr('Alarm')) + ': 38'</c>. The implement's alarm, what the
/// NTRIP window advises and the closed steer wizard were English in every language before.
/// </summary>
[TestFixture]
public partial class TextPiecesPageTests
{
    // tr('…') with nothing to fill in, right before or after a +, and not inside T(…) or I18n.text(…).
    private const string Piece = @"(?<!\bT\()(?<!I18n\.text\()\btr\('(?:[^'\\]|\\.)*'\)";

    [GeneratedRegex(Piece + @"\s*\+|\+\s*" + Piece)]
    private static partial Regex PutTogether();

    [Test]
    public void Every_piece_of_a_text_put_together_is_translated()
    {
        var found = Directory.GetFiles(Path.Combine(Root(), "Shared", "AgOpenWeb.RemoteServer", "wwwroot", "js"), "*.js")
            .SelectMany(f => PutTogether().Matches(File.ReadAllText(f)).Select(m => $"{Path.GetFileName(f)}: {m.Value.Trim()}"))
            // The whole label of its own text node, not a piece: "Main: 1.2.3.4" is made of two.
            .Where(f => !f.StartsWith("network.js: tr('Main:') +", StringComparison.Ordinal) && !f.StartsWith("network.js: tr('FB:') +", StringComparison.Ordinal)
                && !f.StartsWith("network.js: + tr('Error: Caster host is required')", StringComparison.Ordinal))
            .ToList();
        Assert.That(found, Is.Empty, "put I18n.text( ) round it");
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgOpenWeb.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("the repository's folder");
    }
}
