// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using AgOpenWeb.Services.Configurator;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace AgOpenWeb.Services.Tests.Configurator;

/// <summary>
/// Every file the module configurator takes from Config-O-Matic, checked the way the configurator uses it: the
/// Teensy firmwares (.hex) and the receiver configurations (u-blox dumps, UM982 command lists). Uses the
/// Config-O-Matic checkout next to this repository; skipped when it is not there.
/// </summary>
public class ConfigOMaticFilesTests
{
    // Teensy 4.1: flash at 0x60000000, 8 MB less the last 64 kB (the loader's own limit)
    private const uint FlashStart = 0x60000000;
    private const uint FlashSize = 8126464;
    private const int BlockSize = 1024;

    private static string Root => Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory,
        "..", "..", "..", "..", "..", "..", "..", "AOGConfigOMatic"));

    private static string RootAtDiscovery => Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
        "..", "..", "..", "..", "..", "..", "..", "AOGConfigOMatic"));

    private static IEnumerable<TestCaseData> Files(string folder, string pattern, SearchOption depth)
    {
        string dir = Path.Combine(RootAtDiscovery, folder);
        if (!Directory.Exists(dir))
        {
            yield return new TestCaseData((string)null).SetName("NoConfigOMaticCheckout");
            yield break;
        }
        foreach (string f in Directory.GetFiles(dir, pattern, depth).OrderBy(f => f))
            yield return new TestCaseData(f).SetName(f.Substring(dir.Length + 1).Replace(Path.DirectorySeparatorChar, '/'));
    }

    private static IEnumerable<TestCaseData> HexFiles() => Files("Firmwares", "*.hex", SearchOption.AllDirectories);

    private static IEnumerable<TestCaseData> UbloxFiles() =>
        Files("AOGConfigOMatic", "*.txt", SearchOption.TopDirectoryOnly).Where(t => t.Arguments[0] == null || !IsUnicore((string)t.Arguments[0]));

    private static IEnumerable<TestCaseData> UnicoreFiles() =>
        Files("AOGConfigOMatic", "*.txt", SearchOption.TopDirectoryOnly).Where(t => t.Arguments[0] == null || IsUnicore((string)t.Arguments[0]));

    // as the configurator tells them apart
    private static bool IsUnicore(string path) => Path.GetFileName(path).StartsWith("ConfigUM982", StringComparison.OrdinalIgnoreCase);

    private static void SkipIfMissing(string file)
    {
        if (file == null) Assert.Ignore("No Config-O-Matic checkout at " + Root);
    }

    [TestCaseSource(nameof(HexFiles))]
    public void Firmware_IsAWholeTeensy41Image(string file)
    {
        SkipIfMissing(file);
        IntelHex hex = IntelHex.Load(file);   // every record's checksum, and the end record
        Assert.That(hex.Count, Is.GreaterThan(1000), "almost empty");
        Assert.That(hex.Lowest, Is.EqualTo(FlashStart), "does not start at the Teensy 4.1 flash");
        Assert.That(hex.Highest, Is.LessThan(FlashStart + FlashSize), "bigger than the flash");
        List<byte[]> blocks = hex.Blocks(FlashStart, BlockSize, FlashSize);
        Assert.That(blocks[0], Is.Not.Null, "no boot header in the first block");
        // the i.MX RT boot header (FlexSPI configuration block) the Teensy 4 starts from: "FCFB"
        Assert.That(Encoding.ASCII.GetString(blocks[0], 0, 4), Is.EqualTo("FCFB"), "no FlexSPI boot header");
    }

    [TestCaseSource(nameof(UbloxFiles))]
    public void UbloxConfig_EveryLineIsReadWhole(string file)
    {
        SkipIfMissing(file);
        string text = File.ReadAllText(file);
        int lines = 0, items = 0;
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (!line.StartsWith("CFG-VALGET", StringComparison.OrdinalIgnoreCase)) continue;
            lines++;
            byte[] b = line.Substring(line.IndexOf('-', "CFG-VALGET".Length) + 1)
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(h => byte.Parse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            Assert.That(b[0] == 0x06 && b[1] == 0x8B, Is.True, "line " + lines + ": not a CFG-VALGET");
            int len = b[2] | (b[3] << 8);
            Assert.That(b.Length, Is.EqualTo(4 + len), "line " + lines + ": the length field does not match");
            // the items fill the line exactly: none cut short, nothing left over
            int i = 8;
            while (i < b.Length)
            {
                Assert.That(i + 4, Is.LessThanOrEqualTo(b.Length), "line " + lines + ": a key cut short");
                uint key = BitConverter.ToUInt32(b, i);
                i += 4 + ReceiverConfig.ValueSize(key);
                items++;
            }
            Assert.That(i, Is.EqualTo(b.Length), "line " + lines + ": a value cut short");
        }
        Assert.That(lines, Is.GreaterThan(0), "no configuration lines");
        Assert.That(ReceiverConfig.ParseUcenterDump(text).Count, Is.EqualTo(items), "the configurator reads fewer items");
    }

    [TestCaseSource(nameof(UbloxFiles))]
    public void UbloxConfig_BecomesValidValSetFrames(string file)
    {
        SkipIfMissing(file);
        List<KeyValuePair<uint, ulong>> items = ReceiverConfig.ParseUcenterDump(File.ReadAllText(file));
        Assert.That(items, Is.Not.Empty);
        Assert.That(items.Select(kv => kv.Key).Distinct().Count(), Is.EqualTo(items.Count), "a key twice");

        byte layers = ReceiverConfig.LayerRam | ReceiverConfig.LayerBbr | ReceiverConfig.LayerFlash;
        List<byte[]> frames = ReceiverConfig.ValSetFrames(items, layers);
        Assert.That(frames.Count, Is.GreaterThanOrEqualTo((items.Count + ReceiverConfig.MaxItemsPerValSet - 1) / ReceiverConfig.MaxItemsPerValSet));
        int sent = 0;
        foreach (byte[] f in frames)
        {
            Assert.That(f[0] == 0xB5 && f[1] == 0x62 && f[2] == 0x06 && f[3] == 0x8A, Is.True, "not a CFG-VALSET");
            int len = f[4] | (f[5] << 8);
            Assert.That(f.Length, Is.EqualTo(8 + len), "length");
            Assert.That(f.Length, Is.LessThanOrEqualTo(512), "more than the AiO firmware takes in one datagram");
            Assert.That(f[7], Is.EqualTo(layers), "layers");
            byte a = 0, c = 0;
            for (int i = 2; i < 6 + len; i++) { a += f[i]; c += a; }
            Assert.That(f[6 + len] == a && f[7 + len] == c, Is.True, "checksum");
            // the items again, back out of the frame
            for (int i = 10; i < 6 + len; sent++) i += 4 + ReceiverConfig.ValueSize(BitConverter.ToUInt32(f, i));
        }
        Assert.That(sent, Is.EqualTo(items.Count), "items lost in the frames");
    }

    [TestCaseSource(nameof(UnicoreFiles))]
    public void Um982Config_IsOnlyCommands(string file)
    {
        SkipIfMissing(file);
        List<string> commands = ReceiverConfig.ParseUnicoreCommands(File.ReadAllText(file));
        Assert.That(commands, Is.Not.Empty);
        foreach (string c in commands)
        {
            Assert.That(c.All(ch => ch >= 0x20 && ch < 0x7F), Is.True, "not plain ASCII: " + c);
            string word = c.Split(' ')[0];
            Assert.That(word.Length > 0 && word.All(ch => char.IsUpper(ch) || char.IsDigit(ch)), Is.True, "not a command: " + c);
            byte[] sent = ReceiverConfig.UnicoreCommand(c);
            Assert.That(Encoding.ASCII.GetString(sent), Does.EndWith("\r\n").And.Not.Contain("\r\n\r\n"));
        }
    }
}
