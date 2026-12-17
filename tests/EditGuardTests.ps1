# Pure in-memory checks. Never creates a window or dispatches input.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\edit-guard'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs='UIAutomationClient','UIAutomationTypes','WindowsBase' | ForEach-Object {"/r:$fx\WPF\$_.dll"}
$exe=Join-Path $out 'EditGuardTests.exe'
& "$fx\csc.exe" /nologo /platform:x64 /codepage:65001 /langversion:5 /target:exe /main:AirPilot.Desktop `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\EditGuardTests.cs"
if ($LASTEXITCODE) { throw 'Cannot build the edit guard tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Edit guard regression failed.' }
