#ifndef MyAppVersion
  #define MyAppVersion "1.5.1"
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

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{4E0C7D2A-6A3F-4D2C-9B7B-4E1B2F6A8C91}_is1';

function IsForceRequested: Boolean;
var
  I: Integer;
  Parameter: String;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    Parameter := Uppercase(ParamStr(I));
    if (Parameter = '/FORCE') or (Parameter = '/FORCE=1') or (Parameter = '/FORCE=TRUE') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

procedure NormalizeVersion(var Value: String);
var
  I: Integer;
begin
  Value := Trim(Value);
  if (Length(Value) > 0) and ((Value[1] = 'v') or (Value[1] = 'V')) then
    Delete(Value, 1, 1);
  for I := 1 to Length(Value) do
  begin
    if (Value[I] = '-') or (Value[I] = '+') or (Value[I] = ' ') then
    begin
      Value := Copy(Value, 1, I - 1);
      Break;
    end;
  end;
end;

function NextVersionPart(var Value: String): Integer;
var
  Separator: Integer;
begin
  Separator := Pos('.', Value);
  if Separator > 0 then
  begin
    Result := StrToIntDef(Copy(Value, 1, Separator - 1), 0);
    Delete(Value, 1, Separator);
  end
  else
  begin
    Result := StrToIntDef(Value, 0);
    Value := '';
  end;
end;

function CompareVersions(const Left, Right: String): Integer;
var
  A, B: String;
  I, PartA, PartB: Integer;
begin
  A := Left;
  B := Right;
  NormalizeVersion(A);
  NormalizeVersion(B);
  Result := 0;
  for I := 1 to 4 do
  begin
    PartA := NextVersionPart(A);
    PartB := NextVersionPart(B);
    if PartA < PartB then
    begin
      Result := -1;
      Exit;
    end;
    if PartA > PartB then
    begin
      Result := 1;
      Exit;
    end;
  end;
end;

function GetInstalledVersion: String;
var
  Value: String;
begin
  Result := '';
  Value := '';
  if RegQueryStringValue(HKEY_CURRENT_USER, UninstallKey, 'DisplayVersion', Value) then
  begin
    if Trim(Value) <> '' then
    begin
      Result := Trim(Value);
      Exit;
    end;
  end;
  Value := '';
  if RegQueryStringValue(HKEY_LOCAL_MACHINE, UninstallKey, 'DisplayVersion', Value) then
  begin
    if Trim(Value) <> '' then
      Result := Trim(Value);
  end;
end;

function InitializeSetup: Boolean;
var
  InstalledVersion: String;
begin
  Result := True;
  InstalledVersion := GetInstalledVersion();
  if InstalledVersion = '' then
    Exit;
  if CompareVersions('{#MyAppVersion}', InstalledVersion) > 0 then
    Exit;
  if IsForceRequested() then
  begin
    Log('TailSend setup: version guard bypassed by /FORCE (installed '
      + InstalledVersion + ', installing {#MyAppVersion}).');
    Exit;
  end;
  if WizardSilent() then
    Log('TailSend setup refused: installed version ' + InstalledVersion
      + ' is not older than {#MyAppVersion}. Use /FORCE to override.')
  else
    MsgBox(
      'TailSend уже установлен (версия ' + InstalledVersion + ').' + #13#10#13#10
      + 'Устанавливаемая версия {#MyAppVersion} не новее установленной, поэтому установка отменена.'
      + #13#10#13#10
      + 'Чтобы переустановить или понизить версию принудительно, запустите установщик с параметром /FORCE.',
      mbError,
      MB_OK);
  Result := False;
end;
