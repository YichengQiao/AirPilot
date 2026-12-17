# Pure grammar and rectangle checks. No capture, window, or model.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\visual-requests'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe = Join-Path $out 'VisualRequestTests.exe'
& "$fx\csc.exe" /nologo /target:exe /warnaserror+ /codepage:65001 /langversion:5 /r:System.Drawing.dll "/out:$exe" "$root\src\VisualRequest.cs" "$PSScriptRoot\VisualRequestTests.cs"
if ($LASTEXITCODE) { throw 'Visual request test build failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Visual request tests failed.' }
