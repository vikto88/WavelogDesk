; Скрипт установщика Inno Setup 6 для WavelogDesk.
; Сначала соберите программу (build.bat), затем запустите build-installer.bat.

#define MyAppName "WavelogDesk"
#define MyAppVersion "1.1.4"
#define MyAppExe "WavelogDesk.exe"

[Setup]
AppId={{B3A6E1C2-7D41-4C0F-9A55-6D2E1F0A9C11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=UK8APK
AppPublisherURL=https://www.qrz.ru/db/UK8APK
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
OutputDir=installer
OutputBaseFilename=WavelogDesk-Setup-{#MyAppVersion}
SetupIconFile=app.ico
UninstallDisplayIcon={app}\{#MyAppExe}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; установка для текущего пользователя, права администратора не нужны
PrivilegesRequired=lowest
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительно:"; Flags: unchecked

[Files]
Source: "publish\{#MyAppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "lang\*.txt"; DestDir: "{app}\lang"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "Запустить {#MyAppName}"; Flags: nowait postinstall skipifsilent
