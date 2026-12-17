# Link the real dictation policy to in-memory test providers only.
# This executable has no UI Automation, window management or input assembly.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\dictation-guard'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe=Join-Path $out 'DictationGuardTests.exe'
& "$fx\csc.exe" /nologo /warnaserror+ /target:exe /platform:x64 /codepage:65001 /langversion:5 `
    /define:AIRPILOT_DICTATION_LAB "/out:$exe" "$root\src\Contracts.cs" "$root\src\Local.cs" `
    "$root\src\Native\DictationLine.cs" "$root\src\Native\Dictation.cs" "$PSScriptRoot\DictationGuardTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile the isolated dictation guard tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Dictation guard regression failed.' }
