# Release checklist

1. **Test the build you are about to release**, on a real iPhone and iPad: connect over Wi-Fi and over cable, rotate, full screen, sound, Split View, Record and Save Clip, PIN mode, closing and reopening the app.
2. **Version:** set `<Version>` in `HopCast/HopCast.csproj` and add the entry to `CHANGELOG.md`.
3. **Build:** `bash build_all.sh` (MSYS2 UCRT64), then `installer\build_installer.ps1` (PowerShell).
4. **Test the installer** on a PC that has never had HopCast (a second PC or a fresh Windows user/VM): install, start, connect a device, uninstall, and check that the Start menu entry and the firewall rules are gone.
5. **Checksum** (PowerShell): `Get-FileHash installer\Output\HopCast-Setup-<version>.exe -Algorithm SHA256`
6. **Record the library versions** that went into the build (MSYS2 UCRT64 terminal) and paste them into the release notes:
   `pacman -Q | grep -E "mingw-w64-ucrt-x86_64-(ffmpeg|x264|x265|gstreamer|openssl|libplist|gcc-libs)"`
   Check that `THIRD_PARTY_NOTICES.md` still matches the licenses of these packages.
7. **Tag and push:**
   ```
   git tag -a v<version> -m "HopCast <version>"
   git push origin main --tags
   ```
8. **Create the GitHub release** from the tag: title `HopCast <version>`, tick *pre-release* while it is alpha, paste the notes (see `RELEASE_NOTES_0.6.2.md` for the shape), and attach `HopCast-Setup-<version>.exe`.
9. Download the file from the release page once and check that its SHA-256 matches the notes.
