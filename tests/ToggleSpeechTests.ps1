# Pure grammar and lease tests. No speech engine, microphone or UI.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\toggle-speech'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'ToggleSpeechTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\ToggleSpeech.cs" "$PSScriptRoot\ToggleSpeechTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile voice toggle tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Voice toggle regression failed.' }
