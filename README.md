# AgOpenWeb

**English** · [Magyar](README.hu.md) · [Русский](README.ru.md)

[![Release](https://img.shields.io/github/v/release/trueAnonymous808/AgOpenWeb)](https://github.com/trueAnonymous808/AgOpenWeb/releases/latest)
[![License](https://img.shields.io/badge/license-Apache%202.0-blue)](LICENSE.md)

GPS guidance for tractors, combines and sprayers. It steers along your lines, turns at the headland,
switches the sections and records what has been worked. The program runs on a computer in the cab, and
its screen is a web page: use it on that computer, or on any tablet or phone on the same network.

**[⬇️ Download the latest release](https://github.com/trueAnonymous808/AgOpenWeb/releases/latest)**

![A tractor ploughing a field in the simulator](Docs/images/field-work.jpg)

![A self-propelled sprayer at work in the simulator, its boom behind it](Docs/images/field-spraying.jpg)

> **Before you use it:** the steering is checked in simulation and by automated tests only. It has **not
> been measured on a field yet**. Try it first on an empty field, slowly, with the manual stop within
> reach. Each release lists its known limits.

This is an edition of its own, built on the [official AgOpenWeb](https://github.com/AgOpenGPS-Official/AgOpenWeb),
whose fixes it takes over regularly. AgOpenWeb itself is a rewrite of
[AgOpenGPS](https://github.com/AgOpenGPS-Official/AgOpenGPS) with HTML/JS and .NET.

## Download and run

No .NET installation is needed.

| System | File | Start |
|---|---|---|
| Windows x64 | `agopenweb-win-x64.zip` | unpack, then `AgOpenWeb.Desktop.exe` |
| Windows x64, starting with the computer, no window | `agopenweb-win-x64.zip` | `install-service.cmd`, Run as administrator |
| Linux desktop x64 / arm64 | `agopenweb-launcher-linux-<arch>.tar.gz` | `./run.sh` |
| Linux without a display x64 / arm64 | `agopenweb-linux-<arch>.tar.gz` | `sudo ./install.sh --from app` |

- **Tablets and phones:** open `http://<computer>:5174` in the browser. There is no Android, iOS or macOS
  package of this edition.
- **A complete terminal:** [AgOpenOS](https://github.com/trueAnonymous808/AgOpenOS) turns a tablet or mini PC
  into one that starts straight into AgOpenWeb.
- **Updates:** Help > Check for Updates. The version before is kept, and one tap there brings it back, without the internet too.
- **No tractor at hand:** the simulator is built in.

More in [Docs/INSTALLATION.md](Docs/INSTALLATION.md).

## What it does

**Steering**
- AB lines, curves, contours, laps along the boundary and recorded routes.
- Seven steering methods: Pure Pursuit, Stanley, MPC, LQR, Hybrid, iLQR and Automatic, which chooses by itself.
  New vehicles start with Automatic.
- Tunes the steering, and learns the roll zero, while you drive.
- Switches itself off and says why when the GPS is lost, the steering does not follow or the tractor runs
  wide of a turn.

**Turns and obstacles**
- Automatic U-turns. You can mark on the map where they start and move them while driving.
- Goes round marked obstacles by itself.

**Work**
- Up to 64 sections, switched by the area already worked, the boundary and the headland.
- Implements from ploughs and drills to sprayers and combine headers, each with its own model and pattern on the ground; a self-propelled sprayer carries its boom itself.
- Several jobs on one field. The worked area is saved while you drive, and after a power cut the field and
  the job are open again.

**Screen**
- The layout of AgOpenGPS or AgOpenWeb's own, at the touch of a button. Day and night colours.
- One screen is in control and the others watch. A phone can be given full access.
- English and 31 other languages.

**Connections**
- AgIO is part of the program: NTRIP, radio, serial ports, UDP, and the setup and firmware of the modules.
- Switches the sections of an implement through its own terminal on a serial cable, gives it the speed or the rate and shows what it says and what is left in the hopper in the Virtual Terminal's window, for any kind of implement: Rauch and Kuhn
  QUANTRON, Väderstad ControlStation, Bogballe CALIBRATOR, Hardi HC 5500/6500 and Agromehanika AG-Tronik ([how to connect it](Docs/IMPLEMENT_TERMINAL.md)). Not tried on a real implement by us yet.
- Works with the AiO boards. The firmware is in [AOGConfigOMatic](https://github.com/trueAnonymous808/AOGConfigOMatic).
- ISOBUS task controller and Virtual Terminal, through the bundled
  [AOG-TaskController](https://github.com/AgOpenGPS-Official/AOG-TaskController).
- Copies fields, vehicles and implements to a USB stick and back, and takes them from an AgOpenGPS folder too.
  Fields also come from KML and ISOXML files.

The serial ports, the firmware upload, the radio and the ISOBUS parts have not been tried with real hardware yet.

## Problems and ideas

Please report them in [this repository's issues](https://github.com/trueAnonymous808/AgOpenWeb/issues), in any
language, not at the official AgOpenWeb. The program can fill in the form for you: main menu > Bug Report Dump >
Report on GitHub. The page is public, and the zip file it makes holds your fields and positions, so attach that
only if you don't mind others seeing them.

## Building from source

With the .NET 10 SDK:

```bash
dotnet run --project Platforms/AgOpenWeb.Desktop -p:DesktopOnly=true
dotnet test Tests/AgOpenWeb.Services.Tests -p:DesktopOnly=true   # each folder under Tests is a suite of its own
```

`DesktopOnly=true` leaves out what is only for Android and iOS and needs workloads of its own. Those projects come from
the official AgOpenWeb and are not built or tested here.

- **Backend:** .NET 10 and C#, the same on every system. **Screen:** HTML and JavaScript with CanvasKit, shown in the
  system's own web view or a browser.
- [Docs/ARCHITECTURE.md](Docs/ARCHITECTURE.md): how it is built. [BUILD.md](BUILD.md): setup for each system.
  [CONTRIBUTING.md](CONTRIBUTING.md): the rules of the code, written by the official team.

## Thanks and licence

Thanks to the AgOpenWeb team, to Brian Tischler and everybody behind AgOpenGPS, and to those whose fixes and findings
are named in the release notes.

[Apache License 2.0](LICENSE.md). The parts under `ThirdParty` keep their own licences.
