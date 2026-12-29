; =============================================================================
;  Zenith Launcher - Installer (Standard Modern, Light)
;  Inno Setup 6 script. Build:
;      powershell -ExecutionPolicy Bypass -File installer\Build-Installer.ps1
; -----------------------------------------------------------------------------
;  Install location : {localappdata}\Zenith Launcher
;  Shortcuts        : Desktop + Start Menu (app icon)
;  Uninstall        : Standard Add/Remove Programs registration (Uninstall.exe)
; =============================================================================

#define MyAppName "Zenith Launcher"
#ifndef MyAppVersion
  #define MyAppVersion "1.8.0"
#endif
#define MyAppPublisher "MrGiperTroll"
#define MyAppExeName "Zenith Launcher.exe"
; Matches published v1.1.0 installer AppId for clean in-place upgrades
#define MyAppId "{{B4E7A3F1-7D2C-4A8E-9F0B-3C6D5E8A1F2B}"

[Setup]
InfoBeforeFile=Privacy.txt
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL=https://github.com/MrGiperTroll/Zenith-Launcher
AppSupportURL=https://github.com/MrGiperTroll/Zenith-Launcher
AppUpdatesURL=https://github.com/MrGiperTroll/Zenith-Launcher

DefaultDirName={localappdata}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\bin\unsigned-local
VersionInfoProductName={#MyAppName}
OutputBaseFilename=ZenithLauncher_Setup_v{#MyAppVersion}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductVersion={#MyAppVersion}.0
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
Uninstallable=yes
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; Flags: unchecked
Name: "startmenu";  Description: "Create a &Start Menu shortcut"

Name: "discord"; Description: "Share game activity with Discord on first setup (existing preferences take priority)"; Flags: unchecked checkedonce

[InstallDelete]
Type: files; Name: "{app}\discord-first-run.opt-in"

[Files]
Source: "Privacy.txt"; DestDir: "{app}"; DestName: "discord-first-run.opt-in"; Tasks: discord; Flags: ignoreversion
; Includes single-file binary, ZenithLauncher.PluginApi.dll, PLUGINS_AI_GUIDE.md, and BundledPlugins\*.
; BundledPlugins stay in {app}\BundledPlugins and are seeded once into %AppData%\.zenith\plugins by PluginManager.SeedBundledPlugins()
; so deleted built-in plugins are never resurrected across installer upgrades.
Source: "..\publish\win-x64-singlefile\*"; DestDir: "{app}"; Excludes: "*.pdb,ZenithLauncher.PluginApi.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\publish\win-x64-singlefile\ZenithLauncher.PluginApi.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\PLUGINS_AI_GUIDE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\PLUGINS_AI_GUIDE.md"; DestDir: "{userappdata}\.zenith\plugins"; Flags: ignoreversion

[Icons]
Name: "{userdesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; IconFilename: "{app}\{#MyAppExeName}"
Name: "{userprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startmenu; IconFilename: "{app}\{#MyAppExeName}"

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "Launch {#MyAppName}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallDelete]
Name: "{app}"; Type: dirifempty
