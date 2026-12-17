# Pure text fixtures. No application, recognizer or input device.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\trail-request'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'TrailRequestTests.exe'
& "$fx\csc.exe" /nologo /langversion:5 /target:exe /warnaserror+ /codepage:65001 "/out:$exe" "$root\src\TrailRequest.cs" "$PSScriptRoot\TrailRequestTests.cs"
if ($LASTEXITCODE) { throw 'Could not build the trail request tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Trail request tests failed.' }
