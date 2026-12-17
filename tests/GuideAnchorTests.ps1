# Synthetic snapshots only. No Windows UI Automation, desktop or overlay.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\guide-anchor'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'GuideAnchorTests.exe'
& "$fx\csc.exe" /nologo /target:exe /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\GuideAnchor.cs" "$PSScriptRoot\GuideAnchorTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile guide anchor tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Guide anchor regression failed.' }
