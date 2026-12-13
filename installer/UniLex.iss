#ifndef AppVersion
  #define AppVersion "1.5.0"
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
Compression=lzma2/fast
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

[Code]
var
  DownloadPage: TDownloadWizardPage;
  NeedDotNet8: Boolean;
  NeedWinAppRuntime: Boolean;

function DirHasPrefix(const BaseDir, Prefix: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(BaseDir) then Exit;
  if FindFirst(AddBackslash(BaseDir) + Prefix + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function RegValuesHavePrefix(RootKey: Integer; const SubKey, Prefix: String): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := False;
  if RegGetValueNames(RootKey, SubKey, Names) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      if Pos(Prefix, Names[I]) = 1 then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function IsDotNet8DesktopInstalled(): Boolean;
var
  DotNetRoot: String;
  RegPath: String;
begin
  Result := False;
  DotNetRoot := GetEnv('DOTNET_ROOT');
  if (DotNetRoot <> '') and DirHasPrefix(AddBackslash(DotNetRoot) + 'shared\Microsoft.WindowsDesktop.App', '8.') then
  begin
    Result := True;
    Exit;
  end;

  if DirHasPrefix(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App'), '8.') then
  begin
    Result := True;
    Exit;
  end;

  RegPath := 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App';
  if RegValuesHavePrefix(HKLM32, RegPath, '8.') or RegValuesHavePrefix(HKLM64, RegPath, '8.') then
    Result := True;
end;

function IsWindowsAppRuntime17Installed(): Boolean;
var
  Names: TArrayOfString;
  I: Integer;
  LowerName: String;
begin
  Result := False;
  if RegGetSubkeyNames(
    HKCU,
    'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages',
    Names
  ) then
  begin
    for I := 0 to GetArrayLength(Names) - 1 do
    begin
      LowerName := Lowercase(Names[I]);
      if (Pos('microsoft.windowsappruntime.1.7_', LowerName) = 1) and (Pos('_x64__', LowerName) > 0) then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(
    'Downloading Required Runtimes',
    'Downloading missing Microsoft runtime components (.NET 8 / Windows App Runtime 1.7)...',
    @OnDownloadProgress
  );
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ResultCode: Integer;
  DotNetInstaller: String;
  WinAppInstaller: String;
begin
  Result := True;
  if CurPageID <> wpReady then Exit;

  NeedDotNet8 := not IsDotNet8DesktopInstalled();
  NeedWinAppRuntime := not IsWindowsAppRuntime17Installed();
  if (not NeedDotNet8) and (not NeedWinAppRuntime) then Exit;

  DownloadPage.Clear;
  if NeedDotNet8 then
    DownloadPage.Add(
      'https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe',
      'windowsdesktop-runtime-8-x64.exe',
      ''
    );
  if NeedWinAppRuntime then
    DownloadPage.Add(
      'https://aka.ms/windowsappsdk/1.7/latest/windowsappruntimeinstall-x64.exe',
      'WindowsAppRuntimeInstall-x64.exe',
      ''
    );

  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if DownloadPage.AbortedByUser then
      begin
        Result := False;
        Exit;
      end;
      if MsgBox(
        'Failed to download Microsoft runtime components automatically:' + #13#10 +
        GetExceptionMessage + #13#10#13#10 +
        'Continue installing UniLex anyway? (You can install .NET 8 Desktop Runtime and Windows App Runtime 1.7 manually later.)',
        mbConfirmation,
        MB_YESNO
      ) = IDYES then
        Exit
      else
      begin
        Result := False;
        Exit;
      end;
    end;

    if NeedDotNet8 then
    begin
      DotNetInstaller := ExpandConstant('{tmp}\windowsdesktop-runtime-8-x64.exe');
      if FileExists(DotNetInstaller) then
      begin
        DownloadPage.SetText('Installing .NET 8 Desktop Runtime (x64)...', 'Please wait for the Microsoft installer to finish.');
        ShellExec('', DotNetInstaller, '/install /passive /norestart', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode);
      end;
    end;

    if NeedWinAppRuntime then
    begin
      WinAppInstaller := ExpandConstant('{tmp}\WindowsAppRuntimeInstall-x64.exe');
      if FileExists(WinAppInstaller) then
      begin
        DownloadPage.SetText('Installing Windows App Runtime 1.7 (x64)...', 'Please wait for the Microsoft installer to finish.');
        ShellExec('', WinAppInstaller, '--quiet', '', SW_SHOWNORMAL, ewWaitUntilTerminated, ResultCode);
      end;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RoamingDir: String;
  LocalDir: String;
begin
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    RoamingDir := ExpandConstant('{userappdata}\UniLex');
    LocalDir := ExpandConstant('{localappdata}\UniLex');
    if DirExists(RoamingDir) or DirExists(LocalDir) then
    begin
      if MsgBox(
        'Do you also want to completely remove all UniLex user settings, game library history, and local plugin cache?' + #13#10#13#10 +
        '• Yes: Permanently delete all data (zero leftover files on system drive)' + #13#10 +
        '• No (Default): Keep settings so reinstalling to another folder preserves your config',
        mbConfirmation,
        MB_YESNO or MB_DEFBUTTON2
      ) = IDYES then
      begin
        if DirExists(RoamingDir) then DelTree(RoamingDir, True, True, True);
        if DirExists(LocalDir) then DelTree(LocalDir, True, True, True);
      end;
    end;
  end;
end;
