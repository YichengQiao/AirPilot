# No HTTP, system speech, window or microphone use. Compile with the in-memory decoder.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\scroll-preview'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe=Join-Path $out 'ScrollPreviewTests.exe'
& "$fx\csc.exe" /nologo /codepage:65001 /langversion:5 /platform:x64 /warnaserror+ `
    "/r:$fx\WPF\System.Speech.dll" "/out:$exe" "$root\src\Voice\VoiceInput.cs" `
    "$root\src\Voice\SpeechAudio.cs" "$root\src\Voice\CommandNoise.cs" "$root\src\Voice\WhisperQueue.cs" `
    "$root\src\ScrollMotion.cs" "$root\src\ScrollSpeech.cs" "$PSScriptRoot\ScrollPreviewTests.cs"
if ($LASTEXITCODE) { throw 'Cannot build the scroll preview tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Scroll preview regression failed.' }
