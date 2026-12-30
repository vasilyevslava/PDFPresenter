param([switch]$ExpectBusy)
$ErrorActionPreference='Stop'
$key='HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PDFPresenter-Corporate_is1'
$install="$env:ProgramFiles\PDFPresenter"
if((Get-ItemProperty $key -ErrorAction SilentlyContinue).DisplayVersion){Write-Output "Before: $((Get-ItemProperty $key).DisplayVersion)"}
if ($ExpectBusy -and !(Get-Process PdfPresenter -ErrorAction SilentlyContinue)){throw 'No existing process'}
$source="$PSScriptRoot\PDFPresenter-0.2.0-Windows-Setup.exe"
$work=New-Item -ItemType Directory -Path "$env:TEMP\pdf-native-$([guid]::NewGuid())"
$installer="$work\setup.exe"
Copy-Item $source $installer
if((Get-FileHash $source).Hash -ne (Get-FileHash $installer).Hash){throw 'Mismatch'}
$before=(Get-FileHash "$install\PdfPresenter.exe" -ErrorAction SilentlyContinue).Hash
$p=Start-Process $installer -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /LOG=$work\setup.log" -Wait -PassThru
Write-Output "Exit $($p.ExitCode)"
if($ExpectBusy){
 if(!$p.ExitCode -or !(Select-String PDFPRESENTER_BUSY "$work\setup.log" -Quiet) -or $before -ne (Get-FileHash "$install\PdfPresenter.exe").Hash){Get-Content "$work\setup.log" -Tail 10;throw 'Busy check failed'}
 Write-Output 'PASS deferred without changing EXE'
 exit 0
}
if($p.ExitCode){Get-Content "$work\setup.log" -Tail 12;throw 'Install failed'}
if((Get-ItemProperty $key).DisplayVersion -ne '0.2.0'){throw 'Detection failure'}
$cpu=if($env:PROCESSOR_ARCHITECTURE -eq 'ARM64'){'arm64'}else{'x64'}
foreach($f in 'PdfPresenter.exe','pdfium.dll'){
 if((Get-FileHash "$install\$f").Hash -ne (Get-FileHash "$PSScriptRoot\$cpu\$f").Hash){throw "Wrong $cpu $f"}
}
$files=Get-ChildItem $install -Recurse -File
$files|ForEach-Object {$_.FullName.Substring($install.Length+1)}
if($files.Name -match '(?i)^((System\.|Avalonia\.|hostfxr|coreclr|hostpolicy|mscoree|clrjit).*|PdfPresenter\.(dll|deps\.json|runtimeconfig\.json)|.*\.pdb)$'){throw 'Managed files left'}
if(!(Test-Path 'HKLM:\SOFTWARE\Classes\PDFPresenter.PDF\shell\open\command')){throw 'Missing association'}
foreach($rule in (Get-Acl $install).GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
 if($rule.IdentityReference.Value -in 'S-1-5-32-545','S-1-5-11','S-1-1-0' -and $rule.AccessControlType -eq 'Allow' -and ([int]$rule.FileSystemRights -band 0xD0006)){throw 'Writable installation'}
}
Write-Output "PASS $cpu installation and ACL"
