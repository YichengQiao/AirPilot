# No UI Automation or native input assembly is linked to this test host.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\toggle-guard'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'ToggleGuardTests.exe'
& "$fx\csc.exe" /nologo /warnaserror+ /target:exe /platform:x64 /codepage:65001 /langversion:5 `
    /define:AIRPILOT_TOGGLE_GUARD "/out:$exe" "$root\src\Contracts.cs" "$root\src\Local.cs" `
    "$root\src\Native\DictationLine.cs" "$root\src\Native\LiveToggle.cs" "$PSScriptRoot\ToggleGuardTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile the isolated toggle guard tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Toggle guard regression failed.' }
