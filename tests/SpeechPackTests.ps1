# No downloads or changes to the signed-in user's speech cache.
[CmdletBinding()]
param([switch]$BuildOnly)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$output = Join-Path $root '.build\portable-pack-tests'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$exe = Join-Path $output 'SpeechPackTests.exe'
& "$fx\csc.exe" /nologo /langversion:5 /platform:x64 /codepage:65001 /r:System.Net.Http.dll /r:System.IO.Compression.dll "/out:$exe" "$root\src\Portable\SpeechPack.cs" "$PSScriptRoot\SpeechPackTests.cs"
if ($LASTEXITCODE) { throw 'Speech pack test build failed.' }
if ($BuildOnly) { return }
& $exe
if ($LASTEXITCODE) { throw 'Speech pack tests failed.' }
