#ifndef MyAppVersion
  #define MyAppVersion "1.4.0"
#endif

#ifdef Arm64
  #define ArchAllowed "arm64"
  #define ArchInstallMode "arm64"
  #define SourceArch "win-arm64"
  #define SetupSuffix "arm64"
#else
  #define ArchAllowed "x64compatible and not arm64"
  #define ArchInstallMode "x64compatible"
  #define SourceArch "win-x64"
  #define SetupSuffix "x64"
#endif

[Setup]
AppId={{4E0C7D2A-6A3F-4D2C-9B7B-4E1B2F6A8C91}
AppName=TailSend
AppVersion={#MyAppVersion}
AppVerName=TailSend {#MyAppVersion}
AppPublisher=user1310m
AppPublisherURL=https://github.com/user1310m/TailSend
AppSupportURL=https://github.com/user1310m/TailSend/issues
AppUpdatesURL=https://github.com/user1310m/TailSend/releases/latest
DefaultDirName={autopf}\TailSend
DefaultGroupName=TailSend
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed={#ArchAllowed}
ArchitecturesInstallIn64BitMode={#ArchInstallMode}
OutputDir=..\dist
OutputBaseFilename=TailSend-Setup-{#MyAppVersion}-{#SetupSuffix}
SetupIconFile=..\src\TailSend.App\Assets\TailSend.ico
UninstallDisplayIcon={app}\TailSend.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
AllowNoIcons=yes

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextmenu"; Description: "Открыть в TailSend в контекстном меню Проводника"; GroupDescription: "Интеграция с Проводником:"

[Files]
Source: "..\dist\{#SourceArch}\TailSend.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#SourceArch}\TailSend.Cli.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#SourceArch}\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#SourceArch}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#SourceArch}\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\TailSend"; Filename: "{app}\TailSend.exe"
Name: "{group}\TailSend CLI (справка)"; Filename: "{app}\TailSend.Cli.exe"; Parameters: "--help"
Name: "{group}\{cm:UninstallProgram,TailSend}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\TailSend"; Filename: "{app}\TailSend.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\TailSend.exe"; Description: "{cm:LaunchProgram,TailSend}"; Flags: nowait postinstall skipifsilent

[Registry]
Root: HKCU; Subkey: "Software\Classes\*\shell\TailSend"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Открыть в TailSend"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\TailSend"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\TailSend.exe"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\*\shell\TailSend"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\*\shell\TailSend\command"; ValueType: string; ValueName: ""; ValueData: """{app}\TailSend.exe"" --add ""%1"""; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TailSend"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Открыть в TailSend"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TailSend"; ValueType: string; ValueName: "Icon"; ValueData: "{app}\TailSend.exe"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TailSend"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Single"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\TailSend\command"; ValueType: string; ValueName: ""; ValueData: """{app}\TailSend.exe"" --add ""%1"""; Tasks: contextmenu; Flags: uninsdeletekey
