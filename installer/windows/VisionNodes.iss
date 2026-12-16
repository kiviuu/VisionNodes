; The Windows installer (Inno Setup 6). Built by Build-Installer.ps1, which publishes the app first and passes
; the version and the folders below; compiling this script by hand needs a publish in PublishDir.

#define MyAppName "VisionNodes"
#define MyAppPublisher "Bartosz Zieba"
#define MyAppURL "https://github.com/kiviuu/VisionNodes"
#define MyAppExeName "VisionNodes.App.exe"

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef MyAppVersionNumeric
  #define MyAppVersionNumeric "1.0.0.0"
#endif

#ifndef RepositoryRoot
  #define RepositoryRoot AddBackslash(SourcePath) + "..\.."
#endif

#ifndef PublishDir
  #define PublishDir AddBackslash(RepositoryRoot) + "artifacts\publish\win-x64"
#endif

#ifndef InstallerOutputDir
  #define InstallerOutputDir AddBackslash(RepositoryRoot) + "artifacts\packages"
#endif

[Setup]
; Never change the AppId: Windows recognises an update of an installed VisionNodes by it.
AppId={{8BDE9FC9-B293-42FC-A368-98D9369A0390}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases

; For the current user by default - no administrator rights needed; the dialog still offers "all users".
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#MyAppName}
DisableProgramGroupPage=yes

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763

LicenseFile={#RepositoryRoot}\LICENSE.md
OutputDir={#InstallerOutputDir}
OutputBaseFilename=VisionNodes-{#MyAppVersion}-win-x64-setup
SetupIconFile={#RepositoryRoot}\VisionNodes.App\Assets\Branding\visionnodes.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}

Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
; The .vnproj association below: Explorer refreshes its icons after install and uninstall.
ChangesAssociations=yes

VersionInfoVersion={#MyAppVersionNumeric}
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersionNumeric}
VersionInfoProductTextVersion={#MyAppVersion}
VersionInfoCompany={#MyAppPublisher}
VersionInfoDescription={#MyAppName} Setup

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "fileassoc"; Description: "Open VisionNodes projects (.vnproj) with a double-click"; GroupDescription: "File types:"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; WorkingDir: "{app}"; Tasks: desktopicon

[Registry]
; HKA = the current user's or the machine's classes, whichever the install is for. The app opens the project it
; is given as its first argument (App.OpenStartupProjectAsync).
Root: HKA; Subkey: "Software\Classes\.vnproj"; ValueType: string; ValueName: ""; ValueData: "VisionNodes.Project"; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\.vnproj\OpenWithProgids"; ValueType: string; ValueName: "VisionNodes.Project"; ValueData: ""; Flags: uninsdeletevalue; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\VisionNodes.Project"; ValueType: string; ValueName: ""; ValueData: "VisionNodes project"; Flags: uninsdeletekey; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\VisionNodes.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppExeName},0"; Tasks: fileassoc
Root: HKA; Subkey: "Software\Classes\VisionNodes.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Tasks: fileassoc

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#MyAppName}}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
