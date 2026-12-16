#define Product "Veltrix"
#ifndef Version
#define Version "1.2.0"
#endif

[Setup]
AppId=AdaptiveComputing.Desktop
AppName={#Product}
AppVersion={#Version}
AppPublisher=Veltrix contributors
AppPublisherURL=https://github.com/ankitjetxyz-ux/Veltrix
AppSupportURL=https://github.com/ankitjetxyz-ux/Veltrix/issues
AppUpdatesURL=https://github.com/ankitjetxyz-ux/Veltrix/releases
AppComments=Performance that follows you.
DefaultDirName={localappdata}\Programs\Veltrix
DefaultGroupName={#Product}
UsePreviousGroup=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.19045
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\AdaptiveComputing.Agent.{username}
RestartApplications=no
SetupIconFile={#PayloadDir}\UI\Assets\Veltrix.ico
UninstallDisplayIcon={app}\UI\Veltrix.UI.exe
LicenseFile=..\LICENSE
OutputBaseFilename=Veltrix-{#Version}-x64-Setup
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern

[Messages]
WelcomeLabel2=This wizard installs Veltrix for your Windows account.%n%nAdministrator access is not required. The background agent starts when you open the dashboard. You can opt into sign-in startup and optional Windows Hello verification later in the app.

[Files]
Source: "{#PayloadDir}\UI\*"; DestDir: "{app}\UI"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"
Source: "{#PayloadDir}\Agent\*"; DestDir: "{app}\Agent"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb"
Source: "..\docs\release\Setup Guide.html"; DestDir: "{app}\Guides"; Flags: ignoreversion
Source: "..\docs\release\User Guide.html"; DestDir: "{app}\Guides"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#NoticesDir}\*"; DestDir: "{app}\Licenses"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{app}\UI\AdaptiveComputing.UI.exe"
Type: files; Name: "{app}\Agent\AdaptiveComputing.Service.exe"
Type: files; Name: "{userprograms}\Adaptive Computing\Adaptive Computing.lnk"
Type: files; Name: "{userprograms}\Adaptive Computing\Adaptive Computing User Guide.lnk"
Type: dirifempty; Name: "{userprograms}\Adaptive Computing"

[Icons]
Name: "{group}\Veltrix"; Filename: "{app}\UI\Veltrix.UI.exe"; WorkingDir: "{app}\UI"
Name: "{group}\Veltrix User Guide"; Filename: "{app}\Guides\User Guide.html"; IconFilename: "{app}\UI\Veltrix.UI.exe"

[Run]
Filename: "{app}\UI\Veltrix.UI.exe"; WorkingDir: "{app}\UI"; Description: "Open Veltrix"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  LegacyPath, NewPath, PreviousAgent: String;
  Shell, Shortcut: Variant;
begin
  if CurStep <> ssPostInstall then
    exit;
  LegacyPath := ExpandConstant('{userstartup}\Adaptive Computing Agent.lnk');
  if not FileExists(LegacyPath) then
    exit;
  NewPath := ExpandConstant('{userstartup}\Veltrix Agent.lnk');
  PreviousAgent := ExpandConstant('{app}\Agent\AdaptiveComputing.Service.exe');
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(LegacyPath);
    if CompareText(Shortcut.TargetPath, PreviousAgent) = 0 then
    begin
      Shortcut := Shell.CreateShortcut(NewPath);
      Shortcut.TargetPath := ExpandConstant('{app}\Agent\Veltrix.Service.exe');
      Shortcut.WorkingDirectory := ExpandConstant('{app}\Agent');
      Shortcut.Arguments := '--background true';
      Shortcut.WindowStyle := 7;
      Shortcut.Save;
      if FileExists(NewPath) then
        DeleteFile(LegacyPath);
    end;
  except
    Log('The previous sign-in shortcut could not be migrated.');
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  ShortcutPath: String;
  Shell, Shortcut: Variant;
begin
  if Step <> usUninstall then
    exit;
  ShortcutPath := ExpandConstant('{userstartup}\Veltrix Agent.lnk');
  if not FileExists(ShortcutPath) then
    exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(ShortcutPath);
    if CompareText(Shortcut.TargetPath, ExpandConstant('{app}\Agent\Veltrix.Service.exe')) = 0 then
      DeleteFile(ShortcutPath);
  except
    Log('Could not inspect the agent sign-in shortcut.');
  end;
end;
