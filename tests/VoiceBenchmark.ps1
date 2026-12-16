$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\voice'
New-Item -ItemType Directory -Path $out -Force | Out-Null
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 /r:"$fw\WPF\System.Speech.dll" /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$out\VoiceBenchmark.exe" "$root\src\Voice\*.cs" "$PSScriptRoot\VoiceBenchmark.cs"
if ($LASTEXITCODE -ne 0) { throw 'Voice benchmark build failed' }
& "$out\VoiceBenchmark.exe" "$out\benchmark"
if ($LASTEXITCODE -ne 0) { throw 'Voice benchmark failed' }
