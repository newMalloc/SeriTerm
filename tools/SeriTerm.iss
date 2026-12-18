[Setup]
AppId={{B7CF18BF-1C4F-49AC-A412-D702F3B855A7}
AppName=SeriTerm
AppVersion={#ReleaseVersion}
VersionInfoVersion={#ReleaseVersion}
AppPublisher=newMalloc
AppPublisherURL=https://github.com/newMalloc/SeriTerm
DefaultDirName={localappdata}\Programs\SeriTerm
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
DisableProgramGroupPage=yes
DefaultGroupName=SeriTerm
SetupIconFile=..\src\SeriTerm.App\Assets\seriterm.ico
UninstallDisplayIcon={app}\SeriTerm.exe
OutputBaseFilename=SeriTerm-{#ReleaseVersion}-win-x64-setup
Compression=lzma2/fast
SolidCompression=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "{#ChineseMessages}"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "SeriTerm-LICENSE.txt"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; DestName: "SeriTerm-NOTICES.txt"; Flags: ignoreversion

[Icons]
Name: "{group}\SeriTerm"; Filename: "{app}\SeriTerm.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\SeriTerm"; Filename: "{app}\SeriTerm.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\SeriTerm.exe"; Description: "{cm:LaunchProgram,SeriTerm}"; Flags: nowait postinstall skipifsilent
