$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$voice = Join-Path $root 'src\Voice'
$out = Join-Path $root '.build\paired-dictation'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
New-Item -ItemType Directory -Force -Path $out | Out-Null
# Compile the real capture, VAD and queue with an in-memory transcription client.
& "$fx\csc.exe" /nologo /codepage:65001 /langversion:5 /r:"$fx\WPF\System.Speech.dll" `
    "/out:$out\PairedDictationTests.exe" "$voice\VoiceInput.cs" "$voice\SpeechAudio.cs" "$voice\CommandNoise.cs" `
    "$voice\WhisperQueue.cs" "$PSScriptRoot\PairedDictationTests.cs"
if ($LASTEXITCODE) { throw 'Paired dictation test build failed.' }
& "$out\PairedDictationTests.exe"
if ($LASTEXITCODE) { throw 'Paired dictation tests failed.' }
