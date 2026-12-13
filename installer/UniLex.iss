#ifndef AppVersion
  #define AppVersion "1.2.0"
#endif

[Setup]
AppId={{8E3C6B72-7C2F-4F9A-9D55-2F8F77B0C9E1}
AppName=UniLex
AppVersion={#AppVersion}
AppVerName=UniLex {#AppVersion}
AppPublisher=IASUI
AppPublisherURL=https://github.com/IASUI/UniLex
AppSupportURL=https://github.com/IASUI/UniLex/issues
AppUpdatesURL=https://github.com/IASUI/UniLex/releases
DefaultDirName={localappdata}\Programs\UniLex
DefaultGroupName=UniLex
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\dist
OutputBaseFilename=UniLex-Setup-win-x64
SetupIconFile=..\app-winui3\Assets\UniLex.ico
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\UniLex.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\dist\UniLex\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\UniLex"; Filename: "{app}\UniLex.exe"; IconFilename: "{app}\UniLex.exe"
Name: "{autodesktop}\UniLex"; Filename: "{app}\UniLex.exe"; IconFilename: "{app}\UniLex.exe"; Tasks: desktopicon

[UninstallDelete]
Type: filesandordirs; Name: "{app}\cache"
Type: filesandordirs; Name: "{app}\data"

[Run]
Filename: "{app}\UniLex.exe"; Description: "{cm:LaunchProgram,UniLex}"; Flags: nowait postinstall skipifsilent
