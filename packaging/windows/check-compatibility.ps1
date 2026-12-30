# Read-only preflight for corporate 0.2.0 and legacy 0.1.6. Does not launch or install anything.
[CmdletBinding()]
param([switch]$Matrix)
$ErrorActionPreference = 'Stop'

function Get-PackageOptions([int]$Build, [string]$Cpu) {
    $allowed = $Build -ge 19042
    [pscustomobject]@{
        Build = $Build
        Architecture = $Cpu
        Native020 = $allowed -and ($Cpu -in 'x64','arm64')
        GitHub016X64 = $allowed -and $Cpu -eq 'x64'
        LocalX64Compatible = $allowed -and ($Cpu -eq 'x64' -or ($Cpu -eq 'arm64' -and $Build -ge 22000))
        NativeArm64 = $allowed -and $Cpu -eq 'arm64'
    }
}

if ($Matrix) {
    foreach ($number in 19041,19042,19043,19044,19045,22000,22621,22631,26100,26200,28000,26300) {
        foreach ($cpu in 'x86','x64','arm64') { Get-PackageOptions $number $cpu }
    }
    return
}

$os = Get-CimInstance Win32_OperatingSystem
if ($os.ProductType -ne 1) { throw 'Only client Windows is in scope.' }
$cpu = if (![Environment]::Is64BitOperatingSystem) { 'x86' } else {
    switch ((Get-CimInstance Win32_Processor | Select-Object -First 1).Architecture) {
        9 { 'x64' }
        12 { 'arm64' }
        default { throw 'Unsupported CPU architecture.' }
    }
}
$options = Get-PackageOptions $os.BuildNumber $cpu
$options | Add-Member NoteProperty Windows $os.Caption
foreach ($arch in 'x64','arm64') {
    $locations = foreach ($view in 'Registry32','Registry64') {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine',$view)
        $key = $base.OpenSubKey("SOFTWARE\dotnet\Setup\InstalledVersions\$arch")
        if ($key) { $key.GetValue('InstallLocation'); $key.Close() }
        $base.Close()
    }
    $programs = if ($env:ProgramW6432) { $env:ProgramW6432 } else { $env:ProgramFiles }
    $paths = @($locations)
    if ($arch -eq $cpu) { $paths += "$programs\dotnet" }
    if ($cpu -eq 'arm64' -and $arch -eq 'x64') { $paths += "$programs\dotnet\x64" }
    $versions = foreach ($path in ($paths | Where-Object { $_ } | Sort-Object -Unique)) {
        Get-ChildItem -LiteralPath "$path\shared\Microsoft.NETCore.App" -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^10\.0\.\d+$' -and (Test-Path "$($_.FullName)\coreclr.dll") } |
            ForEach-Object { [version]$_.Name }
    }
    $options | Add-Member NoteProperty "Runtime10_$arch" (($versions | Sort-Object -Unique) -join ', ')
    $options | Add-Member NoteProperty "RuntimeReady_$arch" ([bool]($versions | Where-Object { $_ -ge [version]'10.0.16' }))
}
$options
