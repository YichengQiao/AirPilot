# Only the data contracts, local rules and approval policy are linked.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\sequence'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe = Join-Path $out 'SequenceTests.exe'
& "$fx\csc.exe" /nologo /target:exe /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Sequence.cs" "$PSScriptRoot\SequenceTests.cs"
if ($LASTEXITCODE) { throw 'Sequence policy test build failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Sequence policy tests failed.' }
