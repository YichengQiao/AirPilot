# Real CPU inference on TTS-generated synthetic clips. No microphone or playback.
param([switch]$Install)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$output = Join-Path $root '.build\voice\whisper'
New-Item -ItemType Directory -Path $output -Force | Out-Null
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 /r:"$fw\WPF\System.Speech.dll" /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$output\VoiceWhisper.exe" "$root\src\Voice\*.cs" "$PSScriptRoot\VoiceBenchmark.cs"
if ($LASTEXITCODE -ne 0) { throw 'Voice benchmark build failed' }
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
try { $port = $listener.LocalEndpoint.Port } finally { $listener.Stop() }
& "$root\tools\Start-Whisper.ps1" -Install:$Install -Port $port -WhileRunning {
    param($endpoint)
    & "$output\VoiceWhisper.exe" "$output" "$endpoint"
    if ($LASTEXITCODE -ne 0) { throw 'Whisper check failed. Both Windows TTS languages and 30 successful responses are required.' }
}
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 "/out:$output\VoiceParser.exe" "$root\src\Contracts.cs" "$root\src\Local.cs" "$PSScriptRoot\VoiceParser.cs"
if ($LASTEXITCODE -ne 0) { throw 'Voice parser build failed' }
& "$output\VoiceParser.exe" "$output\voice-results.tsv" "$output\voice-whisper.tsv"
if ($LASTEXITCODE -ne 0) { throw 'Voice parser check failed' }
