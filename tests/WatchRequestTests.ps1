# Pure parser tests. No window, speech engine or device is opened.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\watch-requests'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'WatchRequestTests.exe'
& "$fx\csc.exe" /nologo /target:exe /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" "$root\src\WatchRequest.cs" "$PSScriptRoot\WatchRequestTests.cs"
if ($LASTEXITCODE) { throw 'Watch request test build failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Watch request tests failed.' }
