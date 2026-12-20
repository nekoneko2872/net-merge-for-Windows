; The desktop distribution is independent of the upstream tray installer.
#ifndef Version
  #define Version "0.4.3"
#endif
#ifndef DesktopDir
  #define DesktopDir "dist\desktop"
#endif

[Setup]
AppId={{DC066D36-62B9-41D2-873D-98F21204B80E}
AppName=NetMerge Desktop
AppVersion={#Version}
AppPublisher=NetMerge Desktop contributors
AppSupportURL=https://github.com/nekoneko2872/net-merge-for-Windows
VersionInfoVersion={#Version}
VersionInfoDescription=NetMerge Desktop Installer
DefaultDirName={localappdata}\Programs\NetMerge
DefaultGroupName=NetMerge
DisableProgramGroupPage=yes
AllowNoIcons=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
LicenseFile=LICENSE
SourceDir=..
OutputDir=dist
OutputBaseFilename=net-merge-desktop-setup-{#Version}-win-x64
UninstallDisplayIcon={app}\NetMerge.Desktop.exe
AppMutex=Local\NetMerge.Desktop
CloseApplications=no
RestartApplications=no
UninstallDisplayName=NetMerge Desktop

[Languages]
Name: "japanese"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
japanese.SetupAppRunningError=NetMerge が動作しています。画面左下の「エンジンも終了」で終了してから、もう一度お試しください。%n%n通信中の接続は終了時に切断されます。
japanese.UninstallAppRunningError=NetMerge が動作しています。画面左下の「エンジンも終了」で終了してから、もう一度お試しください。

[Tasks]
Name: "desktopicon"; Description: "デスクトップにショートカットを作成する"; Flags: unchecked

[Files]
Source: "{#DesktopDir}\NetMerge.Desktop.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#DesktopDir}\net-merge.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#DesktopDir}\wintun.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#DesktopDir}\*.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#DesktopDir}\*.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#DesktopDir}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#DesktopDir}\Microsoft.*-LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\NetMerge"; Filename: "{app}\NetMerge.Desktop.exe"; Comment: "複数回線の通信と通信量を管理"
Name: "{autodesktop}\NetMerge"; Filename: "{app}\NetMerge.Desktop.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NetMerge.Desktop.exe"; Description: "NetMerge を起動する"; Flags: nowait postinstall skipifsilent

[Code]
// Retain settings, quotas and learned bandwidth. Only remove our own autostart.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  StartupValue: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NetMerge.Desktop', StartupValue) then
      if CompareText(StartupValue, '"' + ExpandConstant('{app}\NetMerge.Desktop.exe') + '"') = 0 then
        RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'NetMerge.Desktop');
end;
