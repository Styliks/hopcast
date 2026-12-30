; HopCast - Copyright (C) 2026 Bogdan Tanas
; SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
; HopCast installer (Inno Setup 6). Built by build_installer.ps1; AppVersion is passed in from there.
#ifndef AppVersion
  #define AppVersion "0.6.2"
#endif

[Setup]
AppId={{B6E1C3A4-7F52-4D1B-9E0A-4C2D5F6A7B81}
AppName=HopCast
AppVersion={#AppVersion}
AppPublisher=Bogdan Tanas
AppPublisherURL=https://github.com/Styliks/hopcast
AppSupportURL=https://github.com/Styliks/hopcast/issues
AppUpdatesURL=https://github.com/Styliks/hopcast/releases
InfoBeforeFile=..\LICENSE
DefaultDirName={autopf}\HopCast
DefaultGroupName=HopCast
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=HopCast-Setup-{#AppVersion}
SetupIconFile=..\HopCast\Assets\hopcast.ico
UninstallDisplayIcon={app}\HopCast.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; administrator rights are needed to install under Program Files and to add the firewall rules
PrivilegesRequired=admin
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "firewall"; Description: "Let my iPhone find HopCast on private networks (Windows Firewall rule)"; GroupDescription: "Network:"
Name: "firewallpublic"; Description: "Also on public networks, such as campus or guest Wi-Fi"; GroupDescription: "Network:"; Flags: unchecked

[Files]
Source: "publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD_PARTY_NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\HopCast"; Filename: "{app}\HopCast.exe"
Name: "{autodesktop}\HopCast"; Filename: "{app}\HopCast.exe"; Tasks: desktopicon

[Run]
; remove any older rule first so reinstalling never leaves duplicates
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""HopCast receiver (private)"""; Flags: runhidden; Tasks: firewall
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""HopCast receiver (private)"" dir=in action=allow program=""{app}\uxplay.exe"" enable=yes profile=private"; Flags: runhidden; Tasks: firewall; StatusMsg: "Setting up the firewall..."
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""HopCast receiver (public)"""; Flags: runhidden; Tasks: firewallpublic
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""HopCast receiver (public)"" dir=in action=allow program=""{app}\uxplay.exe"" enable=yes profile=public"; Flags: runhidden; Tasks: firewallpublic
Filename: "{app}\HopCast.exe"; Description: "Start HopCast"; Flags: nowait postinstall skipifsilent

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""HopCast receiver (private)"""; Flags: runhidden; RunOnceId: "FirewallPrivate"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""HopCast receiver (public)"""; Flags: runhidden; RunOnceId: "FirewallPublic"
