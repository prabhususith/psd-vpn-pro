; PSD VPN Pro - Inno Setup Installer Script
; Author: Prabhu Kannan (PSD Technologies) | prabhukannanmail@gmail.com

#define MyAppName "PSD VPN Pro"
#define MyAppVersion "2.0.0"
#define MyAppPublisher "Prabhu Kannan (PSD Technologies)"
#define MyAppContact "prabhukannanmail@gmail.com"
#define MyAppExeName "PSDVpnPro.exe"

[Setup]
AppId={{7B4E2D9A-5E14-4F92-9A3C-8D2F1B6C4E01}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppContact={#MyAppContact}
AppCopyright=Copyright (c) 2026 {#MyAppPublisher} | {#MyAppContact}
DefaultDirName={autopf}\PSD Technologies\PSDVpnPro
DefaultGroupName=PSD Technologies\PSD VPN Pro
AllowNoIcons=yes
LicenseFile=..\..\LICENSE
OutputDir=..\
OutputBaseFilename=PSDVpnPro-Setup-2.0.0-win-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "portablemode"; Description: "Enable Portable Mode (creates doLocalConf.xml next to PSDVpnPro.exe)"; GroupDescription: "Configuration Mode:"; Flags: unchecked

[Files]
Source: "..\PSDVpnPro.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\..\shared\*"; DestDir: "{app}\shared"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{cm:UninstallProgram,{#MyAppName}}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  MarkerPath: String;
  MarkerXml: String;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('portablemode') then
  begin
    MarkerPath := ExpandConstant('{app}\doLocalConf.xml');
    MarkerXml := '<?xml version="1.0" encoding="utf-8"?>' + #13#10 + '<PSDVpnProPortable enabled="true" />' + #13#10;
    SaveStringToFile(MarkerPath, MarkerXml, False);
    ForceDirectories(ExpandConstant('{app}\config'));
  end;
end;
