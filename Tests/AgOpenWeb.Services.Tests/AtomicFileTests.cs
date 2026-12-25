// AgOpenWeb
// Copyright (C) 2024-2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.IO;
using AgOpenWeb.Services.Storage;

namespace AgOpenWeb.Services.Tests;

[TestFixture]
public class AtomicFileTests
{
    private string _dir = null!;
    private string At => Path.Combine(_dir, "file.txt");

    [SetUp] public void SetUp() => _dir = Directory.CreateTempSubdirectory("aow-atomic-").FullName;
    [TearDown] public void TearDown() => Directory.Delete(_dir, true);

    [Test]
    public void The_new_text_replaces_the_old_and_nothing_else_is_left()
    {
        AtomicFile.WriteText(At, "a long text from before");
        AtomicFile.WriteText(At, "őszi búza");
        Assert.That(File.ReadAllText(At), Is.EqualTo("őszi búza"));
        Assert.That(File.ReadAllBytes(At)[0], Is.Not.EqualTo(0xEF), "no byte order mark");
        Assert.That(Directory.GetFiles(_dir), Has.Length.EqualTo(1));
    }

    [Test]
    public void A_write_that_fails_half_way_leaves_the_old_file()
    {
        AtomicFile.WriteText(At, "good");
        Assert.Throws<IOException>(() => AtomicFile.Write(At, file => { file.Write(new byte[1000]); throw new IOException("the disk is full"); }));
        Assert.That(File.ReadAllText(At), Is.EqualTo("good"));
    }

    [Test]
    public void What_a_power_cut_left_half_written_does_not_disturb_the_next_write()
    {
        AtomicFile.WriteText(At, "good");
        File.WriteAllBytes(At + AtomicJsonFile.TempSuffix, new byte[5000]);
        AtomicFile.WriteText(At, "newer");
        Assert.That(File.ReadAllText(At), Is.EqualTo("newer"));
        Assert.That(Directory.GetFiles(_dir), Has.Length.EqualTo(1));
    }
}
