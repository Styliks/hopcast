Making the HopCast installer (optional step, try it once the app itself works for you)

1. The app's engine must be built first (MSYS2 UCRT64):   bash build_all.sh   (in the main hopcast folder)
2. One-time: install Inno Setup, the free tool that makes installers. In PowerShell:
       winget install JRSoftware.InnoSetup
3. In PowerShell, in this folder:
       powershell -ExecutionPolicy Bypass -File build_installer.ps1
   Result:   Output\HopCast-Setup-<version>.exe

The installer includes the .NET runtime (nothing to install first), adds Start menu and optional desktop shortcuts,
offers the Windows Firewall rule your iPhone needs to find HopCast, and uninstalls cleanly.
It is not code-signed yet, so Windows SmartScreen will warn on other people's PCs ("More info" > "Run anyway").
