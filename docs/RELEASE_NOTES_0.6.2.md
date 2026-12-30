# HopCast 0.6.2 (alpha)

First public release. HopCast mirrors an iPhone or iPad to a Windows PC over AirPlay, with hardware video decoding and sound.

**Highlights**
- AirPlay mirroring over Wi-Fi or over a USB cable (iPhone Personal Hotspot)
- Split View: two devices side by side, each with its own status and Disconnect button
- Sound with HopCast's own volume and mute
- Screenshot, Record and Save Clip (Developer mode)
- Light, Dark and Midnight themes, changeable shortcuts, full-screen magnifier

**Please read**
- This is **alpha** software, tested by its developer on one PC (Windows 11, AMD Radeon 780M) with an iPhone 15 Pro and an iPad.
- Your PC needs **hardware HEVC decoding** (Direct3D 11); there is no software fallback yet.
- The installer is **not code-signed**, so Windows SmartScreen may warn. Choose *More info*, then *Run anyway*.
- Netflix and other protected video shows black when mirrored; this is Apple's copy protection and is not bypassed.

**Download:** `HopCast-Setup-0.6.2.exe`
**SHA-256:** `<paste the checksum here>`

**Built with these package versions** (MSYS2): `<paste the pacman -Q lines here>`

**Problems?** Please open an [issue](https://github.com/Styliks/hopcast/issues/new/choose); the template tells you which log files help.

HopCast is free software (GPL-3.0-or-later), copyright (C) 2026 Bogdan Tanas. It uses UxPlay and FFmpeg, see THIRD_PARTY_NOTICES.md. Not affiliated with Apple.
