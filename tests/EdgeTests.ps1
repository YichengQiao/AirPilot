# Run on an unlocked Windows desktop with Microsoft Edge. Uses an empty, disposable profile.
[CmdletBinding()]
param([switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\edge-tests'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$refs = @('UIAutomationClient.dll','UIAutomationTypes.dll','WindowsBase.dll') |
    ForEach-Object { "/r:$fx\WPF\$_" }
& "$fx\csc.exe" /nologo /codepage:65001 /langversion:5 /platform:x64 @refs /r:System.Drawing.dll /r:System.Windows.Forms.dll "/win32manifest:$root\src\App.manifest" "/out:$out\EdgeTests.exe" "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\EdgeTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Edge tests failed to build.' }
if ($BuildOnly) { return }
& "$out\EdgeTests.exe"
if ($LASTEXITCODE -ne 0) { throw 'Edge tests failed.' }
