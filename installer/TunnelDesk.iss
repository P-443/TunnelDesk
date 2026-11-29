#define AppName "TunnelDesk"
#define AppVersion GetEnv("TUNNELDESK_VERSION") == "" ? "1.0.0" : GetEnv("TUNNELDESK_VERSION")
#define SourceDir GetEnv("TUNNELDESK_PUBLISH_DIR") == "" ? "..\artifacts\portable" : GetEnv("TUNNELDESK_PUBLISH_DIR")
#define OutputDir GetEnv("TUNNELDESK_INSTALLER_DIR") == "" ? "..\artifacts\installer" : GetEnv("TUNNELDESK_INSTALLER_DIR")
[Setup]
AppId={{B88106C9-50A6-4A2E-8D90-34BC0981014B}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
OutputDir={#OutputDir}
OutputBaseFilename=TunnelDesk-Setup-x64
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
Compression=lzma2
SolidCompression=yes
UninstallDisplayName={#AppName}
PrivilegesRequired=lowest
SetupIconFile=Assets\TunnelDesk.ico
WizardImageFile=Assets\InstallerBanner.bmp
WizardSmallImageFile=Assets\InstallerSmall.bmp
WizardStyle=modern
[Tasks]
Name: desktopicon; Description: "Create a &desktop shortcut"; GroupDescription: "Additional icons:"; Flags: unchecked
[Files]
Source: "{#SourceDir}\TunnelDesk.exe"; DestDir: "{app}"; Flags: ignoreversion
[Icons]
Name: "{group}\TunnelDesk"; Filename: "{app}\TunnelDesk.exe"
Name: "{autodesktop}\TunnelDesk"; Filename: "{app}\TunnelDesk.exe"; Tasks: desktopicon
[Run]
Filename: "{app}\TunnelDesk.exe"; Description: "Launch TunnelDesk"; Flags: nowait postinstall skipifsilent
