param([string]$Root=$PSScriptRoot,[string]$Cpu='arm64',[switch]$Installed)
$ErrorActionPreference='Stop'
if(Get-Process PdfPresenter -ErrorAction SilentlyContinue | Where-Object { $_.MainWindowTitle -ne 'PdfPresenter.exe' }){throw 'Existing session'}
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Runtime.InteropServices;
public class Ui {
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cl,string title);
 [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h,ref System.Drawing.Point p);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,int m,int a,int b);
 [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h,int what);
 [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr h,int x,int y,int w,int ht,bool paint);
 [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h,IntPtr dc,int flags);
 [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h,out R rect);
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpi);
 [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
 public struct R { public int l,t,w,h; }
}
'@
[void][Ui]::SetThreadDpiAwarenessContext([IntPtr](-4))
function Find-TestWindow($title) {[Ui]::FindWindow('PDFPresenter.Native',$title)}
function Wait-TestWindow($title){
 for($i=0;$i -lt 100;$i++){
  $handle=Find-TestWindow $title
  if($handle -ne [IntPtr]::Zero){return $handle}
  Start-Sleep -Milliseconds 100
 }
 throw "Window missing $title"
}
function Send-TestKey($handle,$code){[void][Ui]::PostMessage($handle,256,$code,0);Start-Sleep -Milliseconds 180}
function Capture-Window($handle,$name){
 Start-Sleep -Milliseconds 380
 $rect=New-Object Ui+R
 if(![Ui]::GetClientRect($handle,[ref]$rect)){throw 'Invalid window'}
 $bitmap=New-Object Drawing.Bitmap($rect.w,$rect.h)
 $graphics=[Drawing.Graphics]::FromImage($bitmap)
 $dc=$graphics.GetHdc()
 $ok=[Ui]::PrintWindow($handle,$dc,3)
 $graphics.ReleaseHdc($dc)
 $graphics.Dispose()
 if(!$ok){throw 'Print failed'}
 $bitmap.Save("$Root\$Cpu-$name.png",[Drawing.Imaging.ImageFormat]::Png)
 $bitmap.Dispose()
 Write-Output "$name $($rect.w)x$($rect.h), dpi $([Ui]::GetDpiForWindow($handle))"
}
$dir=New-Item -ItemType Directory -Path "$env:TEMP\pdf-ui-$([guid]::NewGuid())"
$exe="$dir\PdfPresenter.exe"
if ($Installed){$exe="$env:ProgramFiles\PDFPresenter\PdfPresenter.exe"}
else {Copy-Item "$Root\$Cpu\*" $dir -Recurse}
Copy-Item "$Root\fixture.pdf","$Root\portrait.pdf","$Root\broken.pdf","$Root\scan.pdf" $dir
function Launch-File($name){ Start-Process $exe -WorkingDirectory $dir -ArgumentList ('"'+$dir.FullName+'\'+$name+'"') -WindowStyle Normal -PassThru }
$proc=Launch-File 'fixture.pdf'
try{
 $doc=Wait-TestWindow 'fixture.pdf'
 Start-Sleep -Milliseconds 700
 if($proc.Modules.ModuleName -match '^(coreclr|clrjit|hostfxr|mscoree|vcruntime.*|msvcp140.*)\.dll$'){throw 'Private runtime'}
 if(!($proc.Modules.ModuleName -contains 'pdfium.dll')){throw 'No PDFium'}
 Capture-Window $doc 'wide'
 [void][Ui]::MoveWindow($doc,20,20,10,10,$true)
 Capture-Window $doc 'compact'
 $point=New-Object Drawing.Point(12,20)
 [void][Ui]::ClientToScreen($doc,[ref]$point)
 $pos=($point.Y -shl 16) -bor ($point.X -band 65535)
 function Wheel-Step([int]$delta){[void][Ui]::PostMessage($doc,522,($delta -shl 16),$pos)}
 function Frame-Hash($name){(Get-FileHash "$Root\$Cpu-$name.png").Hash}
 Wheel-Step -120
 Capture-Window $doc 'wheel'
 if((Frame-Hash 'wheel') -eq (Frame-Hash 'compact')){throw 'Wheel did not move'}
 Wheel-Step 120
 Capture-Window $doc 'back'
 if((Frame-Hash 'back') -ne (Frame-Hash 'compact')){throw 'Wheel return'}
 1..12 | ForEach-Object {Wheel-Step -10}
 Capture-Window $doc 'precision'
 if((Frame-Hash 'precision') -ne (Frame-Hash 'wheel')){throw 'Precision wheel mismatch'}
 Wheel-Step 120
 [void][Ui]::MoveWindow($doc,20,20,1120,790,$true)
 $again=Launch-File 'fixture.pdf'
 if(!$again.WaitForExit(6000) -or $again.ExitCode -ne 0 -or (Find-TestWindow 'fixture.pdf') -ne $doc){throw 'Repeat'}
 foreach($name in 'portrait','scan','broken'){
  $other=Launch-File "$name.pdf"
  if(!$other.WaitForExit(6000) -or $other.ExitCode -ne 0){throw 'Open'}
  $title=if($name -eq 'broken'){'PDFPresenter'}else{"$name.pdf"}
  $otherWindow=Wait-TestWindow $title
  Start-Sleep -Milliseconds 550
  Capture-Window $otherWindow $name
  [void][Ui]::PostMessage($otherWindow,16,0,0)
 }
 Send-TestKey $doc 116
 $control=Wait-TestWindow 'PDFPresenter — Докладчик'
 $audience=Wait-TestWindow 'PDFPresenter — Экран'
 Send-TestKey $control 117
 Capture-Window $control 'remote'
 Send-TestKey $control 51
 Send-TestKey $control 13
 Capture-Window $audience 'third'
 Send-TestKey $control 57
 Send-TestKey $control 13
 Capture-Window $audience 'invalid'
 if((Get-FileHash "$Root\$Cpu-third.png").Hash -ne (Get-FileHash "$Root\$Cpu-invalid.png").Hash){throw 'Bad page changed'}
 Send-TestKey $control 36
 Capture-Window $audience 'first'
 if((Get-FileHash "$Root\$Cpu-third.png").Hash -eq (Get-FileHash "$Root\$Cpu-first.png").Hash){throw 'Navigation failed'}
 [void][Ui]::PostMessage($audience,522,120*65536,0)
 Capture-Window $audience 'zoom'
 if((Get-FileHash "$Root\$Cpu-zoom.png").Hash -eq (Get-FileHash "$Root\$Cpu-first.png").Hash){throw 'Zoom failed'}
 [void][Ui]::PostMessage($audience,519,0,0)
 Capture-Window $audience 'reset'
 if((Get-FileHash "$Root\$Cpu-reset.png").Hash -ne (Get-FileHash "$Root\$Cpu-first.png").Hash){throw 'Reset failed'}
 [void][Ui]::ShowWindow($control,6)
 Start-Sleep -Milliseconds 250
 if((Find-TestWindow 'PDFPresenter — Экран') -ne $audience){throw 'Minimize'}
 [void][Ui]::ShowWindow($control,9)
 Send-TestKey $control 35
 Send-TestKey $control 9
 Send-TestKey $control 9
 Send-TestKey $control 13
 Send-TestKey $control 39
 Capture-Window $audience 'loop'
 if((Get-FileHash "$Root\$Cpu-loop.png").Hash -ne (Get-FileHash "$Root\$Cpu-first.png").Hash){throw 'Loop failed'}
 [void][Ui]::MoveWindow($control,30,30,10,10,$true)
 Capture-Window $control 'small-remote'
 Send-TestKey $control 27
 if((Find-TestWindow 'PDFPresenter — Экран') -ne [IntPtr]::Zero){throw 'ESC'}
 [void][Ui]::PostMessage($doc,16,0,0)
 if(!$proc.WaitForExit(5000) -or $proc.ExitCode -ne 0){throw 'Exit'}
 Write-Output "PASS $Cpu"
} finally { if(!$proc.HasExited){$proc.Kill()} }
