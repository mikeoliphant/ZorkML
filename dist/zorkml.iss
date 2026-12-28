; ZorkML's Windows installer (Inno Setup 6), built by the Package workflow, which passes:
;   AppVersion  the version (ZorkML.UILayout.csproj's)
;   SourceDir   the assembled folder, as in the zip
;   OutputDir   where the installer goes

#ifndef AppVersion
  #error AppVersion isn't defined: pass /DAppVersion=<version> (the Package workflow does).
#endif

[Setup]
AppId={{835EBACD-E50E-4C8F-B536-06CC0910012A}
AppName=ZorkML
AppVersion={#AppVersion}
AppPublisher=Mike Oliphant
AppPublisherURL=https://github.com/mikeoliphant/ZorkML
AppSupportURL=https://github.com/mikeoliphant/ZorkML/issues
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
DefaultDirName={autopf}\ZorkML
DefaultGroupName=ZorkML
DisableProgramGroupPage=yes
; For everyone (needs administrator rights) or just the current user, as chosen.
PrivilegesRequiredOverridesAllowed=dialog
SetupIconFile=..\ZorkML.UILayout\Icon.ico
UninstallDisplayIcon={app}\ZorkML.exe
UninstallDisplayName=ZorkML
LicenseFile=..\LICENSE
Compression=lzma2
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=ZorkML-{#AppVersion}-setup
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; An earlier version's: llama.cpp and audio.cpp load whatever processor and graphics libraries they find beside them
Type: filesandordirs; Name: "{app}\llama"
Type: filesandordirs; Name: "{app}\audiocpp"
Type: filesandordirs; Name: "{app}\runtimes"
Type: filesandordirs; Name: "{app}\licenses"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\ZorkML"; Filename: "{app}\ZorkML.exe"; WorkingDir: "{app}"
Name: "{group}\Uninstall ZorkML"; Filename: "{uninstallexe}"
Name: "{autodesktop}\ZorkML"; Filename: "{app}\ZorkML.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\ZorkML.exe"; Description: "Start ZorkML"; Flags: postinstall nowait skipifsilent
