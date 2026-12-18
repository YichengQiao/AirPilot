$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\geometry'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$refs = 'WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech' |
    ForEach-Object { "/r:$fx\WPF\$_.dll" }
$sources = (Get-ChildItem -LiteralPath "$root\src" -Recurse -File -Filter '*.cs').FullName
& "$fx\csc.exe" /nologo /target:exe /codepage:65001 /langversion:5 /platform:x64 /main:AirPilot.Desktop `
    /r:System.Xaml.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll @refs "/out:$out\GeometryTests.exe" @sources "$PSScriptRoot\GeometryTests.cs"
if ($LASTEXITCODE) { throw 'Geometry test build failed.' }
& "$out\GeometryTests.exe"
if ($LASTEXITCODE) { throw 'Geometry tests failed.' }
