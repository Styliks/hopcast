# Third-party notices

HopCast is licensed under the GNU GPL v3 or later (see `LICENSE`). It includes, loads or is built with the software below. Each keeps its own license and copyright. The list is given in good faith; the exact package versions of a release are recorded in that release's notes.

| Component | Used for | License | Source |
|---|---|---|---|
| **UxPlay** (commit `48f5ce4`, patched) | The AirPlay receiver (`uxplay.exe`). `host/uxplay_vout.patch` adds a `-vout` option (send video and sound to HopCast) and a machine-readable PIN log line; the patched receiver is a derivative work and is GPL-3.0 as well. UxPlay itself contains code from RPiPlay (GPL-3.0), shairplay (LGPL-2.1+), llhttp (MIT) and others. | GPL-3.0 | https://github.com/FDH2/UxPlay |
| **FFmpeg** (libavcodec, libavformat, libavutil, libswresample, libswscale) | Video decoding, sound decoding and encoding, MP4 files. Taken from the MSYS2 package, which is built with GPL components. | GPL-3.0-or-later (as built by MSYS2) | https://ffmpeg.org |
| **Codec libraries linked by the MSYS2 FFmpeg** (for example x264, x265) | Software video encoding when no GPU encoder is available | GPL-2.0-or-later | https://www.videolan.org/developers/x264.html |
| **GStreamer** and **GLib** | Linked by the UxPlay receiver. HopCast does not use them to show video or play sound. | LGPL-2.1-or-later | https://gstreamer.freedesktop.org |
| **OpenSSL** | Encryption used by AirPlay pairing | Apache-2.0 (3.x) | https://www.openssl.org |
| **libplist** | Apple property lists | LGPL-2.1-or-later | https://github.com/libimobiledevice/libplist |
| **MinGW-w64 runtime, libstdc++, libgcc, libwinpthread** | C/C++ runtime for the native parts | GPL-3.0 with the GCC runtime exception; MIT-style for winpthread | https://www.mingw-w64.org |
| **.NET 10 runtime and WPF** | The application window (the installer includes the runtime) | MIT | https://github.com/dotnet/runtime , https://github.com/dotnet/wpf |
| **Inno Setup** | Builds the installer (not part of the app) | Inno Setup License | https://jrsoftware.org/isinfo.php |

Licenses can differ between package versions. Before each release, check the license files of the MSYS2 packages that are actually shipped, and update this table if anything changed.

## Source code for the GPL parts

- HopCast: this repository.
- UxPlay: the upstream project at the commit above, plus `host/uxplay_vout.patch` and `host/patch_uxplay.sh` in this repository, which reproduce the receiver that is shipped.
- FFmpeg and the other MSYS2 libraries: the source of each package version is available from the MSYS2 project (https://github.com/msys2/MINGW-packages , https://packages.msys2.org).

## Fonts

HopCast draws its icons with the Segoe Fluent Icons / Segoe MDL2 Assets fonts that come with Windows. They are not redistributed.

## Trademarks and patents

Apple, AirPlay, iPhone, iPad and iOS are trademarks of Apple Inc.; HopCast is not affiliated with Apple. Video formats such as H.264 and HEVC may be covered by patents in some countries. HopCast uses the decoders in your graphics driver and the codec libraries above; you are responsible for using them in line with the laws that apply to you. This is not legal advice.
