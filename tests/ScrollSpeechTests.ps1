# Pure text fixtures, no UI, input, recorder or recognizer.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\scroll-speech'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'ScrollSpeechTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\ScrollSpeech.cs" "$PSScriptRoot\ScrollSpeechTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile voice scroll grammar tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Voice scroll grammar regression failed.' }
