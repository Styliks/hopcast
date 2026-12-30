# Building HopCast from source

HopCast has three parts that are built in different places (see [ARCHITECTURE.md](ARCHITECTURE.md)): the AirPlay receiver and the engine are built with MSYS2 (GCC), the app window with the .NET SDK, and the installer with Inno Setup.

## What you need (Windows 10/11, 64-bit)

1. **Git**: https://git-scm.com
2. **MSYS2**: https://www.msys2.org . Use the **UCRT64** terminal from its Start menu folder (not the MSYS or MINGW64 ones).
3. **.NET 10 SDK**: `winget install Microsoft.DotNet.SDK.10`
4. **Inno Setup 6** (only to make the installer): `winget install JRSoftware.InnoSetup`

## 1. Get the code

```
git clone https://github.com/Styliks/hopcast.git
```

## 2. Build the receiver and the engine (MSYS2 UCRT64 terminal)

```
cd /c/path/to/hopcast
bash build_all.sh
```

This script:

1. installs the needed MSYS2 packages (`pacman`: gcc, cmake, ninja, openssl, libplist, gstreamer, ffmpeg),
2. clones UxPlay into `~/UxPlay` the first time, **resets it to the pinned commit** `48f5ce4`, applies `host/uxplay_vout.patch` and builds `uxplay.exe` (so do not keep your own changes in `~/UxPlay`),
3. builds `hc_engine.dll` from `engine/hc_engine.cpp` with FFmpeg (a second identical copy, `hc_engine2.dll`, is used by Split View),
4. copies those files and every library they need into `HopCast/native/` and checks that no DLL is missing.

## 3. Run the app (PowerShell)

```
cd HopCast
dotnet run -c Release
```

Settings, history and logs are in `%LOCALAPPDATA%\HopCast`.

## 4. Make the installer (PowerShell)

```
cd installer
powershell -ExecutionPolicy Bypass -File build_installer.ps1
```

The result is `installer\Output\HopCast-Setup-<version>.exe`. It includes the .NET runtime, so nothing else is needed on the target PC. The version number comes from `<Version>` in `HopCast/HopCast.csproj`.

## Updating the UxPlay version

The pinned commit is in `host/patch_uxplay.sh`. To move to a newer UxPlay, change the commit there, regenerate `host/uxplay_vout.patch` against it, build, and test with a real device. Update `THIRD_PARTY_NOTICES.md` too.

## Troubleshooting

- **"cannot read ... the file looks damaged"** or **"MISSING for ..."** from `build_all.sh`: run it again in the *UCRT64* terminal; if it persists, open an issue with the printed lines.
- **The app starts and closes at once:** look at `%LOCALAPPDATA%\HopCast\startup.log` and `crash.log`.
- **The iPhone does not list HopCast:** see the Help page in the app (firewall, guest Wi-Fi, hotspot).
