# In-memory form snapshots only. No desktop or input assembly is linked.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\trail-plan'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe=Join-Path $out 'TrailPlanTests.exe'
& "$fx\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /langversion:5 /warnaserror+ "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\GuideAnchor.cs" "$root\src\GuideReply.cs" `
    "$root\src\Native\DictationLine.cs" "$root\src\TrailPlan.cs" "$PSScriptRoot\TrailPlanTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile walkthrough plan tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Walkthrough plan regression failed.' }
