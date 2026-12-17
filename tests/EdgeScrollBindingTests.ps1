# Pure metadata simulation. No browser, UI Automation tree or desktop input.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\edge-scroll-binding'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs='UIAutomationClient','UIAutomationTypes','WindowsBase' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
$exe=Join-Path $out 'EdgeScrollBindingTests.exe'
& "$fx\csc.exe" /nologo /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 /main:AirPilot.Desktop `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\EdgeScrollBindingTests.cs"
if ($LASTEXITCODE) { throw 'Cannot build the Edge scroll binding tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Edge scroll binding regression failed.' }
