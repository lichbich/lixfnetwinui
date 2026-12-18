; ============================================================================
; LIXFNET Native Windows 11 Desktop Installer (Inno Setup 6)
; Rust Core + WinUI 3 ReadyToRun x64 (0% WebView)
; ============================================================================

#define MyAppName "LIXFNET"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "LIXFNET"
#define MyAppExeName "LixfnetWinUI.exe"
#define PublishDir "..\publish"
#define OutputDir "..\installer-output"

[Setup]
AppId={{8F4C7B21-9A3E-4E11-B6D4-10F2E8C9A701}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutputDir}
OutputBaseFilename=LixfnetSetup
SetupIconFile=..\winui-app\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a Desktop shortcut (Tao bieu tuong ngoai Desktop)"; GroupDescription: "Additional icons:"

[Files]
; Full ReadyToRun x64 WinUI 3 + Rust Core + Windows App SDK self-contained payload
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; Copy local .env into %LocalAppData%\LixfnetWinUI\.env if present during local personal packaging
Source: "..\.env"; DestDir: "{localappdata}\LixfnetWinUI"; Flags: ignoreversion skipifsourcedoesntexist

[Icons]
; Start Menu entry (immediately searchable as "LIXFNET" in Windows Start Menu!)
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"; Comment: "LIXFNET - Native Windows Cinema App"
; Optional Desktop shortcut
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\Assets\app.ico"; Tasks: desktopicon; Comment: "LIXFNET - Native Windows Cinema App"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch LIXFNET now (Mo LIXFNET ngay bay gio)"; Flags: nowait postinstall skipifsilent
