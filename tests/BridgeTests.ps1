$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\bridge'
New-Item -ItemType Directory -Path $out -Force | Out-Null
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 /r:System.Web.Extensions.dll "/out:$out\BridgeTests.exe" "$root\src\AssemblyInfo.cs" "$root\src\Bridge\*.cs" "$PSScriptRoot\BridgeTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Bridge test build failed' }
& "$out\BridgeTests.exe"
if ($LASTEXITCODE -ne 0) { throw 'Bridge tests failed' }
