#ifndef Target
#error Target must be defined as x64 or arm64
#endif
#if Target == "arm64"
#define InstallArchitecture "arm64"
#else
#define InstallArchitecture "x64os"
#endif

[Setup]
AppId=PDFPresenter
AppName=PDFPresenter
AppVersion=0.1.4
DefaultDirName={localappdata}\Programs\PDFPresenter
DefaultGroupName=PDFPresenter
PrivilegesRequired=lowest
MinVersion=10.0.22621
ArchitecturesAllowed={#InstallArchitecture}
ArchitecturesInstallIn64BitMode={#InstallArchitecture}
ChangesAssociations=yes
SetupIconFile=PDFPresenter.ico
UninstallDisplayIcon={app}\PdfPresenter.exe
OutputBaseFilename=PDFPresenter-Setup-{#Target}
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\PDFPresenter"; Filename: "{app}\PdfPresenter.exe"

[Registry]
Root: HKCU; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "PDFPresenter.PDF"; ValueData: ""; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\PDFPresenter.PDF"; ValueType: string; ValueData: "PDF document"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\PDFPresenter.PDF\DefaultIcon"; ValueType: string; ValueData: "{app}\PdfPresenter.exe,0"
Root: HKCU; Subkey: "Software\Classes\PDFPresenter.PDF\shell\open\command"; ValueType: string; ValueData: """{app}\PdfPresenter.exe"" ""%1"""
Root: HKCU; Subkey: "Software\PDFPresenter\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "PDFPresenter"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\PDFPresenter\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "PDF viewer for presenting on a second display"
Root: HKCU; Subkey: "Software\PDFPresenter\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "PDFPresenter.PDF"
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "PDFPresenter"; ValueData: "Software\PDFPresenter\Capabilities"; Flags: uninsdeletevalue
