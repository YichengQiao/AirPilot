# Compile the real renderer but exercise geometry only. Desktop and brush
# sentinels fail immediately if any test tries to touch a window or render.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\trail-layout'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'TrailLayoutTests.exe'
$refs='WindowsBase','PresentationCore','PresentationFramework' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 `
    /define:AIRPILOT_TRAIL_LAYOUT_TESTS /r:System.Xaml.dll /r:System.Drawing.dll @refs "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Overlay.cs" "$root\src\TrailOverlay.cs" `
    "$root\src\GuideAnchor.cs" "$PSScriptRoot\TrailLayoutTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile trail layout tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Trail layout regression failed.' }
