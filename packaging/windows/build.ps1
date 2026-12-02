param(
    [ValidateSet('x64', 'arm64')]
    [string[]]$Architecture = @('x64', 'arm64'),
    [string]$InnoSetup = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [switch]$FrameworkDependent
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $root 'PdfPresenter\PdfPresenter.csproj'
$outputPath = if ($FrameworkDependent) {
    Join-Path $root 'artifacts\windows'
} else {
    Join-Path $root 'Релизы'
}
$output = New-Item -ItemType Directory -Force $outputPath
$script = Join-Path $PSScriptRoot 'PDFPresenter.iss'
$deployment = if ($FrameworkDependent) {
    @('--no-self-contained', '-p:EnableRuntimePackDownload=false')
} else {
    @('--self-contained')
}

foreach ($target in $Architecture) {
    $stage = Join-Path ([System.IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
    try {
        dotnet publish $project -c Release -r "win-$target" @deployment -o $stage
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for win-$target" }
        & $InnoSetup "/DTarget=$target" "/DPublishDir=$stage" "/O$($output.FullName)" $script
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for win-$target" }
    }
    finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }
}
