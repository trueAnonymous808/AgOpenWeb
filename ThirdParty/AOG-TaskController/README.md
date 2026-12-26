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

SHA-256 of the v1.20.0 release files these were taken from:

    78150fae92fb224c91c885d441e6d03fe3770035f21cd6a87cf217be2e99aab3  AOG-TaskController-1.20.0-win64.exe
    a977c906d36c47f3295f60fdcad73cf64d1899c254739e869b302eb1f8eefa16  AOG-TaskController-v1.20.0-linux-x86_64.tar.gz
    50acb4d68ec217d4a09c05999dd763659ff47a640705fbd169b29154dd35dca9  AOG-TaskController-v1.20.0-linux-aarch64.tar.gz

`AgOpenWeb.Desktop.csproj` puts the folder of the computer it publishes for into `taskcontroller/` beside
the program. To take a newer one: replace the files, `version.txt` and the sums above.
