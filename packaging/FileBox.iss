#ifndef SourcePath
  #error "Run scripts\Build-Release.ps1 to publish the app before compiling this installer."
#endif
#ifndef ProductVersion
  #error "Missing ProductVersion"
#endif

[Setup]
AppId={{80E8EE8A-E50B-4CA0-BBBD-A2DCBC72B729}
AppName=FileBox Community Edition
AppVersion={#ProductVersion}
AppPublisher=FileBox Community
AppPublisherURL=https://github.com/kundbd/FileBox-Community
AppSupportURL=https://github.com/kundbd/FileBox-Community/issues
AppUpdatesURL=https://github.com/kundbd/FileBox-Community/releases
DefaultDirName={localappdata}\Programs\FileBox Community
DefaultGroupName=FileBox Community Edition
DisableProgramGroupPage=yes
DisableDirPage=no
AllowUNCPath=no
DisableWelcomePage=no
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
UninstallDisplayIcon={app}\FileBox.exe
SetupIconFile=..\src\UnZipTool.App\Assets\app.ico
WizardStyle=modern
Compression=lzma2/normal
SolidCompression=yes
CloseApplications=no
RestartApplications=no
ChangesAssociations=yes
LanguageDetectionMethod=uilanguage
ShowLanguageDialog=auto
WizardSizePercent=110
OutputBaseFilename=FileBox-Community-{#ProductVersion}-win-x64-setup

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Default.isl,zh-cn.isl"
Name: "zhtw"; MessagesFile: "compiler:Default.isl,zh-tw.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
en.WelcomeLabel2=This will install [name] for your Windows account.%n%nThe app requires .NET 10 Desktop Runtime (x64). Setup does not download it or change your default apps.%n%nPlease close FileBox before continuing.
en.FinishedLabel=FileBox is installed. See START-HERE.txt in the application folder for runtime and offline setup instructions.
en.FinishedLabelNoIcons=FileBox is installed. See START-HERE.txt in the application folder for runtime and offline setup instructions.

[CustomMessages]
en.DesktopShortcut=Create a desktop shortcut
en.ShellCommands=Add FileBox commands to Explorer (current user)
en.RuntimeNotice=.NET 10 Desktop Runtime (x64) was not found. Install it separately before running FileBox. You can enable Explorer commands later in Settings.
en.IntegrationFailure=Windows integration could not be updated. Check Explorer commands and scheduled tasks in FileBox Settings.
en.Occupied=Choose a new, empty local folder without links. For a repair, select the original installation folder.
en.CleanupUnavailable=FileBox could not check Explorer commands or scheduled tasks. If you enabled them, restore .NET 10 Desktop Runtime (x64) and use FileBox Settings to remove them.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopShortcut}"; Flags: unchecked
Name: "shell"; Description: "{cm:ShellCommands}"; Flags: unchecked

[Files]
Source: "{#SourcePath}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\FileBox Community Edition"; Filename: "{app}\FileBox.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\FileBox Community Edition"; Filename: "{app}\FileBox.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Code]
function HasDesktopRuntime(Root: String): Boolean;
var
  Found: TFindRec;
  Framework: String;
begin
  Result := False;
  if Root = '' then exit;
  Root := AddBackslash(Root);
  if not FileExists(Root + 'dotnet.exe') then exit;
  Framework := Root + 'shared\Microsoft.WindowsDesktop.App\';
  if FindFirst(Framework + '10.0.*', Found) then begin
    try
      repeat
        if FileExists(Framework + Found.Name + '\PresentationFramework.dll') and
           FileExists(Root + 'shared\Microsoft.NETCore.App\' + Found.Name + '\coreclr.dll') then begin
          Result := True;
          break;
        end;
      until not FindNext(Found);
    finally
      FindClose(Found);
    end;
  end;
end;

function RuntimeAvailable(): Boolean;
var
  Root: String;
begin
  Result := HasDesktopRuntime(ExpandConstant('{app}\runtime')) or
            HasDesktopRuntime(GetEnv('DOTNET_ROOT_X64')) or
            HasDesktopRuntime(GetEnv('DOTNET_ROOT')) or
            HasDesktopRuntime(ExpandConstant('{commonpf64}\dotnet'));
  if not Result and RegQueryStringValue(HKLM64,
      'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Root) then
    Result := HasDesktopRuntime(Root);
end;

function ReadAttributes(Name: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

{ Validate each existing ancestor, including the case of a link to a missing directory. }
function SafeDirectory(Path: String): Boolean;
var
  Attr: Cardinal;
  Parent: String;
  Code: Integer;
begin
  Result := False;
  Path := RemoveBackslashUnlessRoot(ExpandFileName(Path));
  if (Length(Path) < 3) or (Copy(Path, 2, 2) <> ':\') then exit;
  while Length(Path) > 3 do begin
    Attr := ReadAttributes(Path);
    if Attr = $FFFFFFFF then begin
      Code := DLLGetLastError;
      if (Code <> 2) and (Code <> 3) then exit;
    end else if ((Attr and FILE_ATTRIBUTE_DIRECTORY) = 0) or
                ((Attr and FILE_ATTRIBUTE_REPARSE_POINT) <> 0) then exit;
    Parent := RemoveBackslashUnlessRoot(ExtractFileDir(Path));
    if Length(Parent) >= Length(Path) then exit;
    Path := Parent;
  end;
  Result := True;
end;

function SafeEntries(Path: String; Empty: Boolean): Boolean;
var
  Item: TFindRec;
begin
  Result := False;
  if not FindFirst(AddBackslash(Path) + '*', Item) then exit;
  try
    repeat
      if (Item.Name <> '.') and (Item.Name <> '..') then
        if Empty or ((Item.Attributes and FILE_ATTRIBUTE_REPARSE_POINT) <> 0) then exit;
    until not FindNext(Item);
    Result := True;
  finally
    FindClose(Item);
  end;
end;

function SafeRepair(Target: String): Boolean;
begin
  Result := SafeDirectory(Target) and SafeEntries(Target, False) and
            FileExists(Target + '\FileBox.exe') and FileExists(Target + '\FileBox.dll') and
            FileExists(Target + '\unins000.exe') and FileExists(Target + '\unins000.dat') and
            SafeDirectory(Target + '\licenses') and
            ((not DirExists(Target + '\licenses')) or SafeEntries(Target + '\licenses', False));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Previous, Target: String;
begin
  Result := CustomMessage('Occupied');
  Target := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if not SafeDirectory(Target) then exit;
  if RegQueryStringValue(HKCU,
     'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{80E8EE8A-E50B-4CA0-BBBD-A2DCBC72B729}_is1',
     'InstallLocation', Previous) then begin
    if (CompareText(AddBackslash(Previous), AddBackslash(Target)) = 0) and
       SafeRepair(Target) then Result := '';
  end else if not DirExists(Target) or SafeEntries(Target, True) then
    Result := '';
end;

procedure IntegrationCommand(Arguments: String);
var
  Code: Integer;
begin
  if not Exec(ExpandConstant('{app}\FileBox.exe'), Arguments, ExpandConstant('{app}'),
              SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then begin
    Log(Format('FileBox %s returned %d', [Arguments, Code]));
    SuppressibleMsgBox(CustomMessage('IntegrationFailure'), mbError, MB_OK, IDOK);
  end else
    Log('FileBox ' + Arguments + ' returned 0');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then exit;
  if not RuntimeAvailable() then begin
    Log(CustomMessage('RuntimeNotice'));
    SuppressibleMsgBox(CustomMessage('RuntimeNotice'), mbInformation, MB_OK, IDOK);
  end else if WizardIsTaskSelected('shell') then
    IntegrationCommand('--register-shell');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then exit;
  if RuntimeAvailable() and FileExists(ExpandConstant('{app}\FileBox.exe')) then
    IntegrationCommand('--cleanup-integration')
  else begin
    Log(CustomMessage('CleanupUnavailable'));
    SuppressibleMsgBox(CustomMessage('CleanupUnavailable'), mbInformation, MB_OK, IDOK);
  end;
end;
