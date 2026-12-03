param(
    [ValidateSet('x64', 'arm64')]
    [string[]]$Architecture = @('x64', 'arm64'),
    [string]$InnoSetup = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    [switch]$FrameworkDependent,
    [switch]$Corporate,
    [switch]$Windows10,
    [string]$PrepublishedDirectory,
    [string]$OutputDirectory,
    [string]$Python = 'python',
    [ValidatePattern('^[0-9a-fA-F]{40}$')][string]$SigningThumbprint,
    [ValidatePattern('^https://[a-zA-Z0-9./:_-]+$')][string]$TimestampServer
)

$ErrorActionPreference = 'Stop'
if ($Corporate -and $FrameworkDependent) { throw 'Corporate setup must be self-contained.' }
if ($Windows10 -and !$Corporate) { throw 'Windows10 is available with Corporate.' }
if ($PrepublishedDirectory -and !$Corporate) { throw 'PrepublishedDirectory is available with Corporate.' }
if ([bool]$SigningThumbprint -ne [bool]$TimestampServer) { throw 'Supply both SigningThumbprint and TimestampServer.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$project = Join-Path $root 'PdfPresenter\PdfPresenter.csproj'
$outputPath = if ($OutputDirectory) {
    $OutputDirectory
} elseif ($Corporate) {
    Join-Path $root 'Релизы\ПСИ-0.1.5'
} elseif ($FrameworkDependent) {
    Join-Path $root 'artifacts\windows'
} else {
    Join-Path $root 'Релизы'
}
$output = New-Item -ItemType Directory -Force $outputPath
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$signTool = if ($SigningThumbprint) { (Get-Command signtool.exe).Source }
$deployment = if ($FrameworkDependent) {
    @('--no-self-contained', '-p:EnableRuntimePackDownload=false')
} else {
    @('--self-contained')
}

foreach ($target in $Architecture) {
    $stage = Join-Path ([System.IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString())
    try {
        $publish = Join-Path $stage 'publish'
        New-Item -ItemType Directory -Path $publish | Out-Null
        if ($PrepublishedDirectory) {
            $source = Join-Path $PrepublishedDirectory "win-$target"
            foreach ($file in @('PdfPresenter.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt')) {
                if (!(Test-Path -LiteralPath (Join-Path $source $file) -PathType Leaf)) { throw "Missing $file for win-$target" }
            }
            $sbomSource = Join-Path $PrepublishedDirectory "SBOM-win-$target.cdx.json"
            if (!(Test-Path -LiteralPath $sbomSource -PathType Leaf)) { throw "Missing SBOM for win-$target" }
            Copy-Item (Join-Path $source '*') -Destination $publish -Recurse
            if ((Split-Path (Get-Item -LiteralPath $sbomSource).FullName) -ne $output.FullName) {
                Copy-Item -LiteralPath $sbomSource -Destination $output.FullName
            }
        } else {
            dotnet publish $project -c Release -r "win-$target" @deployment -o $publish
            if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for win-$target" }
            if ($Corporate) {
                & $Python (Join-Path $root 'packaging\psi\inventory.py') $publish $nugetRoot $output.FullName
                if ($LASTEXITCODE -ne 0) { throw "Inventory failed for win-$target" }
            }
        }

        Copy-Item (Join-Path $PSScriptRoot 'PDFPresenter.iss'), (Join-Path $PSScriptRoot 'PDFPresenter.ico') -Destination $stage
        $arguments = @("/DTarget=$target", "/DPublishDir=$publish", "/O$stage")
        if ($Corporate) { $arguments += '/DCorporate=1' }
        if ($Windows10) { $arguments += '/DWindows10=1' }
        if ($signTool) {
            $application = Join-Path $publish 'PdfPresenter.exe'
            & $signTool sign /sha1 $SigningThumbprint /tr $TimestampServer /fd SHA256 /td SHA256 $application
            if ($LASTEXITCODE -ne 0) { throw "Application signing failed for win-$target" }
            $arguments += '/DTrustedSigning=1'
            $arguments += ('/SPDFPresenter=$q{0}$q sign /sha1 {1} /tr {2} /fd SHA256 /td SHA256 $f' -f $signTool, $SigningThumbprint, $TimestampServer)
        }
        & $InnoSetup @arguments (Join-Path $stage 'PDFPresenter.iss')
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for win-$target" }

        $setup = if ($Windows10) {
            "PDFPresenter-Setup-Corporate-Windows10-$target.exe"
        } elseif ($Corporate) {
            "PDFPresenter-Setup-Corporate-$target.exe"
        } else {
            "PDFPresenter-Setup-$target.exe"
        }
        if ($signTool) {
            & $signTool verify /pa (Join-Path $stage $setup)
            if ($LASTEXITCODE -ne 0) { throw "Setup signature verification failed for win-$target" }
        }
        Copy-Item -LiteralPath (Join-Path $stage $setup) -Destination $output.FullName -Force
    }
    finally {
        if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
    }
}
