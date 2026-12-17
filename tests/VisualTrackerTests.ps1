# Draw synthetic, in-memory fixtures only. No window capture, model or input.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\visual-tracker'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'VisualTrackerTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    /reference:System.Drawing.dll "$root\src\VisualTracker.cs" "$PSScriptRoot\VisualTrackerTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile visual tracker tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Visual tracker regression failed.' }
