# Pure dispatch and binding tests. No desktop windows, input hooks or real SendInput.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\drive-guard'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs='UIAutomationClient','UIAutomationTypes','WindowsBase' | ForEach-Object {"/r:$fx\WPF\$_.dll"}
$exe=Join-Path $out 'DriveGuardTests.exe'
& "$fx\csc.exe" /nologo /platform:x64 /codepage:65001 /langversion:5 /target:exe /main:AirPilot.Desktop `
    /define:AIRPILOT_DRIVE_LAB /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\DriveGuardTests.cs" "$PSScriptRoot\PointerMotionTests.cs"
if ($LASTEXITCODE) { throw 'Cannot build the isolated Drive guard tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Drive guard regression failed.' }
