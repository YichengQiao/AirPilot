$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\run-progress'
New-Item -ItemType Directory -Force -Path $out | Out-Null
& "$fx\csc.exe" /nologo /target:exe /codepage:65001 /langversion:5 "/out:$out\RunProgressTests.exe" `
    "$root\src\RunProgress.cs" "$PSScriptRoot\RunProgressTests.cs"
if ($LASTEXITCODE) { throw 'Run progress test build failed.' }
& "$out\RunProgressTests.exe"
if ($LASTEXITCODE) { throw 'Run progress tests failed.' }
