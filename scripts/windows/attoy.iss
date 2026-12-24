; Inno Setup installer script for Attoy (Windows).
; Build after `scripts/package.sh win-x64` with:
;   ISCC scripts\windows\attoy.iss
#define MyAppName "Attoy"
#ifndef MyAppVersion
  #define MyAppVersion GetEnv("ATTOY_VERSION")
#endif
#if MyAppVersion == ""
  #define MyAppVersion "0.1.0"
#endif
#define MyAppPublisher "Kyssion"
#define MyAppExeName "attoy.exe"

[Setup]
AppId={{8E7E48D0-2A7D-4F5B-9A63-8C1D5F0E6A11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=..\..\artifacts
OutputBaseFilename=Attoy-win-x64-setup
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[Files]
Source: "..\..\artifacts\attoy-win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"

[Registry]
Root: HKCU; Subkey: "Software\Classes\attoy"; ValueType: string; ValueName: ""; ValueData: "URL:Attoy Protocol"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\attoy"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\attoy\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\.xsh"; ValueType: string; ValueName: ""; ValueData: "Attoy.Xsh"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Attoy.Xsh\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "启动 {#MyAppName}"; Flags: nowait postinstall skipifsilent
