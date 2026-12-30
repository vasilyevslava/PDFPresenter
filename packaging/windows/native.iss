; Native 0.2.0. Use the same machine AppId to update both legacy packages.
#define AppRegistryRoot "HKLM"
[Setup]
AppId=PDFPresenter-Corporate
AppName=PDFPresenter
AppVersion=0.2.0
VersionInfoVersion=0.2.0.0
DefaultDirName={autopf}\PDFPresenter
DefaultGroupName=PDFPresenter
PrivilegesRequired=admin
DisableDirPage=yes
UsePreviousAppDir=no
CloseApplications=no
RestartApplications=no
SetupMutex=Global\PDFPresenter.Native.Setup
OutputBaseFilename=PDFPresenter-0.2.0-Windows-Setup
MinVersion=10.0.19042
ArchitecturesAllowed=x64os or arm64
ArchitecturesInstallIn64BitMode=x64os or arm64
ChangesAssociations=yes
SetupIconFile=PDFPresenter.ico
UninstallDisplayIcon={app}\PdfPresenter.exe
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
#include "legacy-files.iss"

[Files]
Source: "x64\PdfPresenter.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: not IsArm64
Source: "x64\pdfium.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: not IsArm64
Source: "arm64\PdfPresenter.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: IsArm64
Source: "arm64\pdfium.dll"; DestDir: "{app}"; Flags: ignoreversion; Check: IsArm64
Source: "notices\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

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

[Code]
var
  RemoveLegacy: Boolean;

function LegacyInstall: Boolean;
begin
  Result := RemoveLegacy;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  WMI, Processes: Variant;
  OldVersion: String;
begin
  Result := '';
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{autopf}\PDFPresenter')) <> 0 then
  begin
    Result := 'PDFPresenter requires the default Program Files directory.';
    Exit;
  end;
  try
    WMI := CreateOleObject('WbemScripting.SWbemLocator');
    Processes := WMI.ConnectServer('.', 'root\CIMV2').ExecQuery(
      'SELECT ProcessId FROM Win32_Process WHERE Name="PdfPresenter.exe"');
    if Processes.Count > 0 then
    begin
      Log('PDFPRESENTER_BUSY');
      if ActiveLanguage = 'ru' then
        Result := 'PDFPresenter открыт. Повторите установку после закрытия программы.'
      else
        Result := 'PDFPresenter is open. Retry after all users close the application.';
      Exit;
    end;
  except
    Result := 'Cannot verify running applications using WMI. Setup deferred.';
    Exit;
  end;
  RemoveLegacy := RegQueryStringValue(HKLM64,
    'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PDFPresenter-Corporate_is1',
    'DisplayVersion', OldVersion) and ((OldVersion = '0.1.5') or (OldVersion = '0.1.6'));
  if not RemoveLegacy and (FileExists(ExpandConstant('{app}\coreclr.dll')) or
      FileExists(ExpandConstant('{app}\PdfPresenter.runtimeconfig.json'))) then
    Result := 'Unrecognized installation. No files have been removed.';
end;
