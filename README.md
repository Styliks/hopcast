# HopCast

**Mirror your iPhone or iPad to a Windows PC over AirPlay: GPU-decoded, with sound.**

> **Status: alpha (v0.6.2).** HopCast works well on the developer's own laptop (Windows 11, AMD Radeon 780M, an iPhone 15 Pro and an iPad) but has not been tested on much other hardware yet. Expect rough edges, and please [report them](https://github.com/Styliks/hopcast/issues).

![HopCast front page](docs/images/frontpage.png)
![HopCast front page in midnight theme](docs/images/frontpage_midnight.png)
![HopCast fullscreen view](docs/images/fullscreen.png)
![HopCast help page](docs/images/helppage.png)
![HopCast with an iPhone and an iPad side by side](docs/images/splitview.png)


HopCast is a free, open-source AirPlay receiver for Windows. On the iPhone or iPad you open Control Center, tap **Screen Mirroring**, choose **HopCast - Laptop**, and the screen appears in a window on your PC, shaped like the device, with sound.

## Features

- **AirPlay mirroring** over Wi-Fi, or over a USB cable using the iPhone's Personal Hotspot (the connection label says *Wired USB* only when the traffic really uses the cable).
- **Hardware video decoding** (Direct3D 11) straight into the window.
- **Sound**, with HopCast's own volume and mute.
- **Rotation and full screen**: the frame reshapes when the device rotates, and full screen covers the whole monitor.
- **Split View**: two devices (for example an iPhone and an iPad) side by side, each with its own status and Disconnect button.
- **Screenshot, Record and Save Clip** (switch on *Developer mode* in Settings): recordings are ordinary MP4 files with sound; Save Clip saves the last 15, 30 or 60 seconds.
- **PIN protection**: turn off *Auto-Accept Connections* in Settings and a new device must enter the PIN that HopCast shows.
- Light, Dark and Midnight themes (or follow Windows), changeable keyboard shortcuts, a full-screen magnifier, and session reports for troubleshooting (Developer mode).

## Requirements

- Windows 10 (version 1809 or newer) or Windows 11, 64-bit.
- A graphics card and driver with **hardware HEVC decoding through Direct3D 11**. There is no software fallback yet, so without it HopCast cannot show the picture.
- An iPhone or iPad that supports AirPlay screen mirroring.
- The device and the PC on the same network, **or** a USB cable with the iPhone's Personal Hotspot switched on (this normally needs Apple's USB driver, which is installed with the Apple Devices app or iTunes).
- Allow HopCast through the Windows Firewall: the installer offers to add the rule for private networks, and optionally for public ones.

## Install

1. Download `HopCast-Setup-<version>.exe` from the [Releases](https://github.com/Styliks/hopcast/releases) page.
2. Run it. The installer is **not code-signed yet**, so Windows SmartScreen may warn: choose *More info*, then *Run anyway*. The release page lists the file's SHA-256 so you can check it.
3. Start HopCast, then mirror from the iPhone or iPad to **HopCast - Laptop**. The *Help* page in the app has an animated guide for Wi-Fi and for cable.

## Known limitations

- Alpha software, tested on one PC; Windows only; no software-decoding fallback yet.
- **Protected video** (Netflix and similar services) shows black when mirrored. This comes from Apple's and the services' copy protection and is not bypassed.
- Some campus and guest Wi-Fi networks stop devices from seeing each other, so the iPhone cannot find the PC; use the iPhone's hotspot or the cable instead.
- Split View supports two devices.
- Latency: in the developer's measurements HopCast's own viewer adds under 1 ms per picture and hardware decoding took about 4 ms on the AMD GPU. The phone's encoder and the network add more, and the full screen-to-screen delay has **not** been measured.
- The installer is unsigned (see above).

## Privacy

HopCast has no accounts and sends nothing to the internet. Settings, history and logs stay on your PC in `%LOCALAPPDATA%\HopCast`. While HopCast runs, your PC announces an AirPlay receiver on the local network; on shared networks, turn off *Auto-Accept Connections* so that a PIN is required.

## Build from source

See [docs/BUILDING.md](docs/BUILDING.md); how the parts fit together is in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Roadmap

A software-decoding fallback for PCs without hardware HEVC, a smaller receiver without unused GStreamer files, code signing, and testing on more PCs and devices. Ideas and bug reports are welcome as [issues](https://github.com/Styliks/hopcast/issues).

## License and credits

HopCast is free software under the **GNU General Public License v3.0 or later** (see [LICENSE](LICENSE)). Copyright (C) 2026 Bogdan Tanas.

It builds on the work of others, above all **[UxPlay](https://github.com/FDH2/UxPlay)** (an open-source AirPlay mirroring server, GPL-3.0; HopCast ships a patched build, see [host/](host/)) and **[FFmpeg](https://ffmpeg.org)**. The full list is in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). The HopCast logo has its own license, see [assets/LOGO-LICENSE.md](assets/LOGO-LICENSE.md).

HopCast is independent software and is **not affiliated with, endorsed by or sponsored by Apple Inc.** Apple, AirPlay, iPhone, iPad and iOS are trademarks of Apple Inc.
