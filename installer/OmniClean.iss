; OmniClean Windows Setup Installer (Inno Setup 6)
; Compiles cleanly on Windows locally or on GitHub Actions windows-latest via iscc.exe.

#ifndef AppVersion
  #define AppVersion "3.1.1"
#endif

[Setup]
AppId={{8F6C4E19-4C8A-4D2B-9E3A-1D8F7A2E9C04}
AppName=OmniClean
AppVersion={#AppVersion}
AppVerName=OmniClean {#AppVersion}
AppPublisher=Junaed Khandakar
AppPublisherURL=https://github.com/junaedkhandakar/OmniClean
AppSupportURL=https://github.com/junaedkhandakar/OmniClean/issues
AppUpdatesURL=https://github.com/junaedkhandakar/OmniClean/releases
DefaultDirName={autopf}\OmniClean
DefaultGroupName=OmniClean
AllowNoIcons=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=OmniClean-Setup-v{#AppVersion}
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\OmniClean.exe
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AppMutex=Local\OmniCleanSingleInstanceMutex
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\OmniClean.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\targets.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\debloat.json"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\regfiles\*"; DestDir: "{app}\regfiles"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\OmniClean"; Filename: "{app}\OmniClean.exe"
Name: "{group}\OmniClean Web Edition"; Filename: "{app}\OmniClean.exe"; Parameters: "--serve --open"
Name: "{group}\{cm:UninstallProgram,OmniClean}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\OmniClean"; Filename: "{app}\OmniClean.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\OmniClean.exe"; Description: "{cm:LaunchProgram,OmniClean}"; Flags: nowait postinstall skipifsilent
