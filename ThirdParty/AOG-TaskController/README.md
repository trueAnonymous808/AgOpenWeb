# AOG-TaskController

The ISOBUS task controller AgOpenWeb starts from its ISOBUS window: a program of its own, by its own
authors, under the GNU General Public License 3.0 (`LICENSE`). AgOpenWeb itself stays under Apache-2.0;
the two run as separate processes and talk over UDP.

- Version: see `version.txt`. Source of exactly this version: the tag `v<version>` of
  https://github.com/AgOpenGPS-Official/AOG-TaskController
- `linux-x64`, `linux-arm64`: `bin/AOG-TaskController` of the release's tar.gz, unchanged.
  They need glibc 2.38 or newer (Debian 13, Ubuntu 24.04), and the CAN interface brought up at ISOBUS speed
  beforehand: `ip link set can0 up type can bitrate 250000`.
- `win-x64`: the `bin` folder of the release's installer (unpacked with 7-Zip), unchanged. With it come the
  CAN adapter makers' own libraries and Microsoft's Visual C++ runtime.

SHA-256 of the v1.10.0 release files these were taken from:

    49b1093b8cbdcebc9ce923acec37124b80eecf0abadc0b8f4f23d0a0c7426952  AOG-TaskController-1.10.0-win64.exe
    7631ce24a27d8e3750c206ae6d5a3cf78a1457596018c4923125c0bbb0794d82  AOG-TaskController-v1.10.0-linux-x86_64.tar.gz
    58ee71b5cd6006a8365d62e375190f93437237d7fbacedb428be3cff5ae22b65  AOG-TaskController-v1.10.0-linux-aarch64.tar.gz

`AgOpenWeb.Desktop.csproj` puts the folder of the computer it publishes for into `taskcontroller/` beside
the program. To take a newer one: replace the files, `version.txt` and the sums above.
