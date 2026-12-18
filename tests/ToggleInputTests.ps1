# Real capture pipeline with in-memory PCM and decoder fixtures only.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\toggle-input'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'ToggleInputTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "/r:$fx\WPF\System.Speech.dll" "$root\src\Voice\VoiceInput.cs" "$root\src\Voice\SpeechAudio.cs" "$root\src\Voice\CommandNoise.cs" `
    "$root\src\Voice\WhisperQueue.cs" "$root\src\ToggleSpeech.cs" "$PSScriptRoot\ToggleInputTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile voice toggle input tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Voice toggle input regression failed.' }
