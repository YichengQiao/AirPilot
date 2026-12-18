param([ValidateRange(1024,65535)][int]$StreamPort,[switch]$SegmentsOnly,[switch]$SlowFinalOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\voice'
New-Item -ItemType Directory -Path $out -Force | Out-Null
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 /r:"$fw\WPF\System.Speech.dll" /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$out\VoiceTests.exe" `
    "$root\src\Voice\*.cs" "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\WindowReturn.cs" "$PSScriptRoot\VoiceTests.cs" "$PSScriptRoot\SlowFinalTests.cs" "$PSScriptRoot\BackgroundTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Voice test build failed' }
if ($SlowFinalOnly) { & "$out\VoiceTests.exe" --slow-final-only }
elseif ($SegmentsOnly) { & "$out\VoiceTests.exe" --segments-only }
elseif ($StreamPort) { & "$out\VoiceTests.exe" "http://127.0.0.1:$StreamPort" }
else { & "$out\VoiceTests.exe" }
if ($LASTEXITCODE -ne 0) { throw 'Voice tests failed' }
