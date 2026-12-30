param(
    [string]$Compiler = "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
)
$ErrorActionPreference = 'Stop'
if (!(Test-Path $Compiler)) { $Compiler = "$([Environment]::GetFolderPath('ProgramFilesX86'))\Inno Setup 6\ISCC.exe" }
$root = (Resolve-Path "$PSScriptRoot\..\..").Path
$src = "$root\artifacts\native"
$stage = New-Item -ItemType Directory -Path "$env:TEMP\pdf-native-$([guid]::NewGuid())"
try {
    Copy-Item "$PSScriptRoot\native.iss","$PSScriptRoot\legacy-files.iss","$PSScriptRoot\PDFPresenter.ico" $stage
    foreach($part in 'x64','arm64','notices') { Copy-Item "$src\$part" $stage -Recurse }
    & $Compiler "/O$stage" "$stage\native.iss"
    if ($LASTEXITCODE) {throw 'Inno Setup failed'}
    Copy-Item "$stage\PDFPresenter-0.2.0-Windows-Setup.exe" $src -Force
} finally {
    Remove-Item -LiteralPath $stage.FullName -Recurse -Force
}
