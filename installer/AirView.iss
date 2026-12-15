; Compile via npm run setup. Stage\app is the verified Windows release.
#define Product "AirView 悦投"
#define AppKey "AirView.Yuetou.Desktop"
#define Payload Stage + "\app"

[Setup]
AppId={#AppKey}
AppName={#Product}
AppVersion={#AppVersion}
AppVerName={#Product} {#AppVersion}
AppPublisher=kuqitt
AppPublisherURL=https://airview.cooskin.cc/
AppSupportURL=https://github.com/kuqitt/AirView/issues
AppUpdatesURL=https://github.com/kuqitt/AirView/releases/latest
VersionInfoVersion={#AppVersion}.0
VersionInfoDescription={#Product} 安装程序
VersionInfoProductName={#Product}
VersionInfoCompany=kuqitt
SetupArchitecture=x64
MinVersion=10.0.22000
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\AirView
DisableDirPage=no
DisableProgramGroupPage=yes
DisableWelcomePage=no
DirExistsWarning=no
AllowNetworkDrive=no
AllowUNCPath=no
CloseApplications=no
RestartApplications=no
SetupMutex=AirView.Yuetou.Desktop.Setup
UninstallDisplayIcon={app}\AirView.exe
UninstallDisplayName={#Product}
OutputDir={#Stage}
OutputBaseFilename=AirView-{#AppVersion}-Setup-x64
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern dynamic windows11
WizardImageFile={#Payload}\art\portrait.png
WizardSmallImageFile={#Payload}\art\airview.png
SetupIconFile={#Payload}\art\AirView.ico
LicenseFile={#Stage}\license.txt

[Languages]
Name: "zh_CN"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Messages]
WelcomeLabel1=安装 AirView 悦投
WelcomeLabel2=在电脑上看手机里的视频。%n%n连接同一个家庭路由器，就能镜像 iPhone、iPad 和安卓手机的画面、传送影片，或用手机控制播放。%n%n版本 {#AppVersion}  ·  Windows 11 x64%n%n仅为当前用户安装。接下来可以选择安装位置和快捷方式。
WizardSelectDir=选择安装位置
SelectDirDesc=将悦投安装到这台电脑上的独立文件夹。
SelectDirLabel3=安装到下方文件夹，或点击“浏览”更改位置。
SelectDirBrowseLabel=请选择当前用户可以写入的位置，以便悦投后续在线更新。
WizardSelectTasks=设置快捷方式
SelectTasksDesc=选择从哪里打开悦投。
SelectTasksLabel2=你可以勾选一项或多项，也可以稍后从安装文件夹打开 AirView.exe。
FinishedHeadingLabel=悦投已安装
FinishedLabel=打开悦投，进入“无线投屏”。iPhone 用户可从控制中心选择“屏幕镜像”。安卓用户请在电脑的 Android 页扫码安装悦投安卓版。
FinishedLabelNoIcons=打开悦投，进入“无线投屏”。iPhone 用户可从控制中心选择“屏幕镜像”。安卓用户请在电脑的 Android 页扫码安装悦投安卓版。

[Tasks]
Name: "desktopicon"; Description: "在桌面创建快捷方式(&D)"
Name: "startmenuicon"; Description: "在开始菜单创建快捷方式(&S)"

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userdesktop}\{#Product}"; Filename: "{app}\AirView.exe"; WorkingDir: "{app}"; Tasks: desktopicon; Flags: uninsneveruninstall; Check: LinkAvailable('userdesktop')
Name: "{userprograms}\{#Product}"; Filename: "{app}\AirView.exe"; WorkingDir: "{app}"; Tasks: startmenuicon; Flags: uninsneveruninstall; Check: LinkAvailable('userprograms')

[Run]
Filename: "{app}\AirView.exe"; WorkingDir: "{app}"; Description: "打开 AirView 悦投"; Flags: nowait postinstall skipifsilent

[Code]
const
  InstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#AppKey}_is1';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  CloseHint = '悦投正在使用这些文件。请先从任务栏托盘退出悦投，结束投屏和传片，再试一次。';

function Attributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function InUse(const Dir: String): Boolean;
var
  Stream: TFileStream;
  Exe: String;
begin
  Result := False;
  Exe := AddBackslash(Dir) + 'AirView.exe';
  if not FileExists(Exe) then Exit;
  try
    Stream := TFileStream.Create(Exe, fmOpenReadWrite or fmShareExclusive);
    Stream.Free;
  except
    Result := True;
  end;
end;

function HasContents(const Dir: String): Boolean;
var
  Entry: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Dir) + '*', Entry) then
  try
    repeat
      Result := (Entry.Name <> '.') and (Entry.Name <> '..');
    until Result or not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

function ValidateDirectory: String;
var
  Dir, Old, Parent, Exe: String;
  Current, Offered: Int64;
  Attr: Cardinal;
begin
  Dir := RemoveBackslashUnlessRoot(ExpandFileName(WizardDirValue));
  Exe := AddBackslash(Dir) + 'AirView.exe';
  Result := '请选择本地磁盘中的独立文件夹，路径长度不超过 150 个字符。';
  if (Length(Dir) <= 3) or (Length(Dir) > 150) or (Copy(Dir, 2, 2) <> ':\') then Exit;
  Result := '请避开系统目录、链接目录和悦投的个人资料目录，选择独立的本地文件夹。';
  Parent := Dir;
  while Length(Parent) > 3 do begin
    if (CompareText(Parent, GetWinDir) = 0) or
       (CompareText(Parent, ExpandConstant('{localappdata}\AirView')) = 0) or
       (CompareText(Parent, ExpandConstant('{commonpf64}')) = 0) or
       (CompareText(Parent, ExpandConstant('{commonpf32}')) = 0) then Exit;
    Attr := Attributes(Parent);
    if (Attr <> $FFFFFFFF) and ((Attr and $400) <> 0) then Exit;
    Parent := ExtractFileDir(Parent);
  end;
  if RegQueryStringValue(HKCU, InstallKey, 'InstallLocation', Old) and (Old <> '') then begin
    Result := '悦投已安装在 ' + Old + '。若要更换位置，请先从 Windows 设置中卸载旧副本。';
    if CompareText(Dir, RemoveBackslash(Old)) <> 0 then Exit;
    Result := '此电脑已安装较新版本的悦投，请使用最新安装包。';
    if GetPackedVersion(Exe, Current) and StrToVersion('{#AppVersion}.0', Offered) and
       (ComparePackedVersion(Current, Offered) > 0) then Exit;
    Result := CloseHint;
    if InUse(Dir) then Exit;
  end else begin
    Result := '该位置已有其他文件。请选择空文件夹，或在当前位置新建一个 AirView 文件夹。';
    if FileExists(Dir) or HasContents(Dir) then Exit;
  end;
  Result := '';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Problem: String;
begin
  Result := True;
  if (CurPageID <> wpSelectDir) or WizardSilent then Exit;
  Problem := ValidateDirectory;
  Result := Problem = '';
  if not Result then MsgBox(Problem, mbError, MB_OK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := ValidateDirectory;
end;

function LinkPath(const Folder: String): String;
begin
  Result := ExpandConstant('{' + Folder + '}\{#Product}.lnk');
end;

function LinkAvailable(const Folder: String): Boolean;
var
  Shell, Shortcut: Variant;
  Target: String;
begin
  Result := True;
  if not FileExists(LinkPath(Folder)) then Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(LinkPath(Folder));
    Target := Shortcut.TargetPath;
    Result := CompareText(Target, ExpandConstant('{app}\AirView.exe')) = 0;
  except
    Result := False;
  end;
end;

procedure RemoveOwnedLink(const Folder: String);
begin
  if FileExists(LinkPath(Folder)) and LinkAvailable(Folder) then DeleteFile(LinkPath(Folder));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  if not WizardIsTaskSelected('desktopicon') then RemoveOwnedLink('userdesktop');
  if not WizardIsTaskSelected('startmenuicon') then RemoveOwnedLink('userprograms');
end;

function InitializeUninstall: Boolean;
begin
  Result := not InUse(ExpandConstant('{app}'));
  if not Result then SuppressibleMsgBox(CloseHint, mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  RemoveOwnedLink('userdesktop');
  RemoveOwnedLink('userprograms');
  if RegQueryStringValue(HKCU, RunKey, '{#Product}', Command) and
     (CompareText(Command, ExpandConstant('"{app}\AirView.exe" --receive')) = 0) then
    RegDeleteValue(HKCU, RunKey, '{#Product}');
end;
