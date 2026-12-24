// AgOpenWeb
// Copyright (C) 2026 AgOpenWeb Contributors
// SPDX-License-Identifier: Apache-2.0

#nullable disable

using AgOpenWeb.Services.Configurator;
using NUnit.Framework;
using System.Linq;

namespace AgOpenWeb.Services.Tests.Configurator;

// Which firmwares the module configurator lists, from the file lists of the two GitHub repositories.
// The fork's folders - the original code plus
// the network update (AgOpenGPS-OTA) and the one with raw GNSS too (AgOpenGPS-OTA-RawGNSS) - are the firmwares
// that can be updated over the network again; the original Config-O-Matic ones are not.
public class FirmwareCatalogTests
{
    private const string Fork = "trueAnonymous808/AOGConfigOMatic";
    private const string Original = "lansalot/AOGConfigOMatic";

    [Test]
    public void OtaOnlyFolder_IsListedAsModifiedFirmwares()
    {
        var paths = new[]
        {
            "Firmwares/AgOpenGPS-OTA/All-In-One/AIO v4 (OTA).hex",
            "Firmwares/AgOpenGPS-OTA/All-In-One/AIO v2.5 (OTA).hex",
            "Firmwares/AgOpenGPS-OTA/CANBUS/CANBUS All-In-One (OTA).hex",
            "Firmwares/AgOpenGPS-OTA/CANBUS/CANBUS CommonRail (OTA).hex",
            "Firmwares/AgOpenGPS-OTA/Keya/Keya (OTA).hex",
            "Firmwares/AgOpenGPS-OTA/README.md",
        };
        FirmwareEntry[] entries = FirmwareCatalog.ListFromPaths(Fork, paths).ToArray();
        Assert.That(entries.Select(e => e.Name), Is.EquivalentTo(new[]
            { "AIO v4 (OTA)", "AIO v2.5 (OTA)", "CANBUS All-In-One (OTA)", "CANBUS CommonRail (OTA)", "Keya (OTA)" }));
        Assert.That(entries.All(e => e.Modified), Is.True);   // "has the network update"
        FirmwareEntry aio = entries.Single(e => e.Name == "AIO v4 (OTA)");
        Assert.That(aio.Group, Is.EqualTo("AgOpenGPS (OTA) / All-In-One"));
        Assert.That(aio.LocalPath, Does.Contain("AgOpenGPS-OTA").And.EndsWith("AIO v4 (OTA).hex"));
    }

    [Test]
    public void RawGnssFolder_StaysListed_AndApartFromTheOtaOnlyOne()
    {
        var paths = new[]
        {
            "Firmwares/AgOpenGPS-OTA-RawGNSS/All-In-One/AIO v4 (OTA & RawGNSS).hex",
            "Firmwares/AgOpenGPS-OTA/All-In-One/AIO v4 (OTA).hex",
        };
        FirmwareEntry[] entries = FirmwareCatalog.ListFromPaths(Fork, paths).ToArray();
        Assert.That(entries, Has.Length.EqualTo(2));   // each file in exactly one group
        FirmwareEntry raw = entries.Single(e => e.Name == "AIO v4 (OTA & RawGNSS)");
        Assert.That(raw.Group, Is.EqualTo("AgOpenGPS (OTA & RawGNSS) / All-In-One"));
        Assert.That(raw.Modified, Is.True);
        Assert.That(raw.LocalPath, Does.Contain("AgOpenGPS-OTA-RawGNSS"));
        Assert.That(entries.Single(e => e.Name == "AIO v4 (OTA)").LocalPath, Does.Not.Contain("RawGNSS"));
    }

    [Test]
    public void OriginalConfigOMatic_IsNotModified_AndNeverListsTheForksFolders()
    {
        var paths = new[]
        {
            "Firmwares/All-In-One/AIO-4.1.hex",
            "Firmwares/Beta/TM171-AIO-CANBUSEnable/CAT-MT.hex",
            "Firmwares/AgOpenGPS-OTA/All-In-One/AIO v4 (OTA).hex",
            "Firmwares/AgOpenGPS-OTA-RawGNSS/All-In-One/AIO v4 (OTA & RawGNSS).hex",
        };
        FirmwareEntry[] entries = FirmwareCatalog.ListFromPaths(Original, paths).ToArray();
        Assert.That(entries.Select(e => e.Name), Is.EquivalentTo(new[] { "AIO-4.1", "CAT-MT" }));
        Assert.That(entries.Any(e => e.Modified), Is.False);
    }

    [Test]
    public void TheForksOtherFiles_AreNotListed()
    {
        var paths = new[] { "Firmwares/All-In-One/AIO-4.1.hex", "FirmwareSource/README.md" };
        Assert.That(FirmwareCatalog.ListFromPaths(Fork, paths), Is.Empty);
    }
}
