; Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
; SPDX-License-Identifier: AGPL-3.0-only OR LicenseRef-AshForge-Commercial

#ifndef AppVersion
  #define AppVersion "1.2.0"
#endif
#ifndef StageDir
  #define StageDir "..\dist\win-x64"
#endif
#ifndef OutDir
  #define OutDir "..\dist"
#endif

[Setup]
AppId={{F4A9C1E7-3B28-4D62-9E15-7C8A2D4F6B10}
AppName=Ash Forge
AppVersion={#AppVersion}
AppVerName=Ash Forge {#AppVersion}
AppPublisher=Barrer Software (Ash Forge)
AppPublisherURL=https://ash-forge.com
AppSupportURL=https://github.com/ash-forge/ash-forge/issues
AppUpdatesURL=https://github.com/ash-forge/ash-forge/releases
VersionInfoCompany=Barrer Software (Ash Forge)
VersionInfoDescription=Ash Forge Setup - Sovereign AI Creation Studio Orchestrator & Update Manager
VersionInfoCopyright=Copyright (C) 2026 Daniel Elliott / Barrer Software. All rights reserved.
VersionInfoProductName=Ash Forge
VersionInfoProductTextVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
DefaultDirName={autopf}\Ash Forge
DefaultGroupName=Ash Forge
AllowNoIcons=yes
DisableWelcomePage=no
LicenseFile=INSTALLER_LICENSE.txt
OutputDir={#OutDir}
OutputBaseFilename=AshForge-Setup-v{#AppVersion}-win-x64
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern dark
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesEnvironment=yes
SetupIconFile=..\assets\ash-forge.ico
UninstallDisplayIcon={app}\AshForge.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
BeveledLabel=Ash Forge | Barrer Software (ash-forge.com)
WelcomeLabel1=Welcome to [name] Setup
WelcomeLabel2=This will install [name/ver] by Barrer Software on your computer.%n%nAsh Forge is the unified, zero-NuGet .NET 10 Application Orchestrator, First-Time Builder Playbook, and Haven Bridge for the Ash Forge Creation Studios (Mind Forge, Vocal Forge, Diffusion Forge, LoRA Forge, Musical Forge & Video Forge via live catalog.json).%n%nDownload, SHA-256 verify, update, and run any Forge studio as Desktop, Web, or Both — with zero Python or .NET runtime installation required.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "addtopath"; Description: "Add ash-forge CLI & headless Web Hub to PATH"; GroupDescription: "System Integration:"

[Files]
Source: "{#StageDir}\AshForge.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\ash-forge.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\catalog.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\guides.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\ROADMAP.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\NOTICE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\COMMERCIAL_LICENSE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\RESELL_COMMERCIAL_LICENSE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#StageDir}\SECURITY.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\Ash Forge"; Filename: "{app}\AshForge.exe"; Comment: "Ash Forge Sovereign AI Creation Studio Orchestrator"
Name: "{group}\Ash Forge Web Hub (:18900)"; Filename: "{app}\ash-forge.exe"; Parameters: "serve --host 127.0.0.1 --port 18900"; Comment: "Launch Ash Forge Headless Web Hub"
Name: "{group}\Uninstall Ash Forge"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Ash Forge"; Filename: "{app}\AshForge.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\AshForge.exe"; Description: "Launch Ash Forge Orchestrator"; Flags: nowait postinstall skipifsilent

[Code]
procedure EnvAddPath(PathToAdd: string);
var
  RootKey: Integer;
  SubKey, Paths: string;
begin
  if IsAdminInstallMode then begin
    RootKey := HKEY_LOCAL_MACHINE;
    SubKey := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  end else begin
    RootKey := HKEY_CURRENT_USER;
    SubKey := 'Environment';
  end;
  if not RegQueryStringValue(RootKey, SubKey, 'Path', Paths) then Paths := '';
  if Pos(';' + Uppercase(PathToAdd) + ';', ';' + Uppercase(Paths) + ';') > 0 then Exit;
  if (Length(Paths) > 0) and (Paths[Length(Paths)] <> ';') then Paths := Paths + ';';
  Paths := Paths + PathToAdd;
  RegWriteExpandStringValue(RootKey, SubKey, 'Path', Paths);
end;

procedure EnvRemovePath(PathToRemove: string);
var
  RootKey, P: Integer;
  SubKey, Paths, UpperPath, UpperTarget: string;
begin
  if IsAdminInstallMode then begin
    RootKey := HKEY_LOCAL_MACHINE;
    SubKey := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  end else begin
    RootKey := HKEY_CURRENT_USER;
    SubKey := 'Environment';
  end;
  if not RegQueryStringValue(RootKey, SubKey, 'Path', Paths) then Exit;
  UpperPath := ';' + Uppercase(Paths) + ';';
  UpperTarget := ';' + Uppercase(PathToRemove) + ';';
  P := Pos(UpperTarget, UpperPath);
  if P = 0 then Exit;
  Delete(Paths, P, Length(PathToRemove) + 1);
  if (Length(Paths) > 0) and (Paths[Length(Paths)] = ';') then Delete(Paths, Length(Paths), 1);
  if (Length(Paths) > 0) and (Paths[1] = ';') then Delete(Paths, 1, 1);
  RegWriteExpandStringValue(RootKey, SubKey, 'Path', Paths);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    EnvAddPath(ExpandConstant('{app}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    EnvRemovePath(ExpandConstant('{app}'));
end;
