param([string]$Variant,[int]$Runs=1)
$ErrorActionPreference='Stop'
$root="$PSScriptRoot\speed"
$dir=Join-Path $env:TEMP 'PDFPresenter-speed-29b9d'
if(!(Test-Path $dir)){New-Item -ItemType Directory $dir | Out-Null}
if(!(Test-Path "$dir\heavy.pdf") -or (Get-Item "$dir\heavy.pdf").Length -ne (Get-Item "$root\heavy.pdf").Length){
 Copy-Item "$root\heavy.pdf" $dir
}
Copy-Item "$root\$Variant\bench.exe","$PSScriptRoot\arm64\pdfium.dll" $dir -Force
foreach($i in 1..$Runs){
 $out="$dir\run.log"
 $p=Start-Process "$dir\bench.exe" -ArgumentList heavy.pdf -WorkingDirectory $dir -WindowStyle Normal -RedirectStandardOutput $out -PassThru
 $handle=$p.Handle
 $p.WaitForExit()
 Copy-Item $out "$root\$Variant\run$i.log" -Force
 if($p.ExitCode){throw "exit $($p.ExitCode)"}
 Get-Content $out -Tail 2
}
