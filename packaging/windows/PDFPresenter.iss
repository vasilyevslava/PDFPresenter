#ifndef Target
#error Target must be defined as x64 or arm64
#endif
#if Target == "arm64"
#define InstallArchitecture "arm64"
#elif Target == "x64"
#ifdef Corporate
#define InstallArchitecture "x64compatible"
#else
#define InstallArchitecture "x64os"
#endif
#else
#error Target must be x64 or arm64
#endif

#ifdef Corporate
#define AppRegistryRoot "HKLM"
#else
#define AppRegistryRoot "HKCU"
#endif

[Setup]
#ifdef Corporate
AppId=PDFPresenter-Corporate
DefaultDirName={autopf}\PDFPresenter
PrivilegesRequired=admin
DisableDirPage=yes
UsePreviousAppDir=no
RestartApplications=no
#ifdef Windows10
OutputBaseFilename=PDFPresenter-Setup-Corporate-Windows10-{#Target}
#else
OutputBaseFilename=PDFPresenter-Setup-Corporate-{#Target}
#endif
#else
AppId=PDFPresenter
DefaultDirName={localappdata}\Programs\PDFPresenter
PrivilegesRequired=lowest
OutputBaseFilename=PDFPresenter-Setup-{#Target}
#endif
#ifdef TrustedSigning
SignTool=PDFPresenter
SignedUninstaller=yes
#endif
AppName=PDFPresenter
#ifdef Corporate
AppVersion=0.1.6
#else
AppVersion=0.1.5
#endif
DefaultGroupName=PDFPresenter
MinVersion=10.0.19042
ArchitecturesAllowed={#InstallArchitecture}
ArchitecturesInstallIn64BitMode={#InstallArchitecture}
ChangesAssociations=yes
SetupIconFile=PDFPresenter.ico
UninstallDisplayIcon={app}\PdfPresenter.exe
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

#ifdef Corporate
[InstallDelete]
Type: files; Name: "{app}\PdfPresenter.pdb"
Type: files; Name: "{app}\libSkiaSharp.pdb"
Type: files; Name: "{app}\libHarfBuzzSharp.pdb"
#endif

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\PDFPresenter"; Filename: "{app}\PdfPresenter.exe"

[Registry]
Root: {#AppRegistryRoot}; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "PDFPresenter.PDF"; ValueData: ""; Flags: uninsdeletevalue
Root: {#AppRegistryRoot}; Subkey: "Software\Classes\PDFPresenter.PDF"; ValueType: string; ValueData: "PDF document"; Flags: uninsdeletekey
Root: {#AppRegistryRoot}; Subkey: "Software\Classes\PDFPresenter.PDF\DefaultIcon"; ValueType: string; ValueData: "{app}\PdfPresenter.exe,0"
Root: {#AppRegistryRoot}; Subkey: "Software\Classes\PDFPresenter.PDF\shell\open\command"; ValueType: string; ValueData: """{app}\PdfPresenter.exe"" ""%1"""
Root: {#AppRegistryRoot}; Subkey: "Software\PDFPresenter\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "PDFPresenter"; Flags: uninsdeletekey
Root: {#AppRegistryRoot}; Subkey: "Software\PDFPresenter\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "PDF viewer for presenting on a second display"
Root: {#AppRegistryRoot}; Subkey: "Software\PDFPresenter\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "PDFPresenter.PDF"
Root: {#AppRegistryRoot}; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "PDFPresenter"; ValueData: "Software\PDFPresenter\Capabilities"; Flags: uninsdeletevalue

#ifdef Corporate
[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\coreclr.dll')) or
     FileExists(ExpandConstant('{app}\hostfxr.dll')) or
     FileExists(ExpandConstant('{app}\System.Text.Json.dll')) or
     FileExists(ExpandConstant('{app}\System.IO.Compression.dll')) or
     FileExists(ExpandConstant('{app}\System.IO.Compression.ZipFile.dll')) or
     FileExists(ExpandConstant('{app}\System.Net.Sockets.dll')) or
     FileExists(ExpandConstant('{app}\System.Net.Quic.dll')) then
    Result := 'Uninstall the old self-contained PDFPresenter before installing this version.';
end;
#endif
