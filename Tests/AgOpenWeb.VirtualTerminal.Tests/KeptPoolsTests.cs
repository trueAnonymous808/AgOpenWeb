// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using NUnit.Framework;

namespace AgOpenWeb.VirtualTerminal.Tests;

[TestFixture]
public class KeptPoolsTests
{
    private string _folder = "";

    [SetUp]
    public void SetUp() => _folder = Path.Combine(Path.GetTempPath(), "VtPools-" + Guid.NewGuid().ToString("N"));

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    [Test]
    public void A_page_set_that_was_never_kept_counts_as_removed()
    {
        var pools = new KeptPools(_folder);
        Assert.That(pools.Remove(7, Label("NEVER-1")), Is.True, "nothing of any implement is kept");
        Assert.That(pools.Save(8, Label("OTHER-1"), [1, 2, 3], false), Is.True);
        Assert.That(pools.Remove(7, Label("NEVER-1")), Is.True, "nothing of this implement is kept");
        Assert.That(pools.Load(8, Label("OTHER-1")), Is.EqualTo(new byte[] { 1, 2, 3 }), "the other implement's stays");
    }

    [Test]
    public void Page_sets_are_kept_listed_and_removed_as_by_the_library()
    {
        var pools = new KeptPools(_folder);
        pools.Save(7, Label("FIRST-1"), [1, 2], false);
        pools.Save(7, Label("FIRST-1"), [3], true);
        pools.Save(7, Label("SECOND1"), [4], false);
        var again = new KeptPools(_folder);
        Assert.That(again.Load(7, Label("FIRST-1")), Is.EqualTo(new byte[] { 1, 2, 3 }));
        Assert.That(again.List(7, 7).Select(Encoding.ASCII.GetString), Is.EquivalentTo(new[] { "FIRST-1", "SECOND1" }));
        Assert.That(again.Remove(7, Label("FIRST-1")), Is.True);
        Assert.That(again.Load(7, Label("FIRST-1")), Is.Null);
        Assert.That(again.RemoveAll(7, 7), Is.True);
        Assert.That(again.List(7, 7), Is.Empty);
    }

    private static byte[] Label(string text) => Encoding.ASCII.GetBytes(text);
}
