param([switch]$Desktop)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ($Desktop -and !(Test-Path -LiteralPath "$root\out\AirPilot.exe")) { throw 'Run build.ps1 first.' }
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\transfer'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$refs = 'WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech' |
    ForEach-Object { "/r:$fx\WPF\$_.dll" }
$sources = (Get-ChildItem -LiteralPath "$root\src" -Recurse -File -Filter '*.cs').FullName
& "$fx\csc.exe" /nologo /target:exe /codepage:65001 /langversion:5 /platform:x64 /main:AirPilot.Desktop `
    /r:System.Xaml.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll `
    /r:System.Drawing.dll /r:System.Windows.Forms.dll /win32manifest:"$root\src\App.manifest" @refs "/out:$out\TransferTests.exe" `
    @sources "$PSScriptRoot\TransferTests.cs" "$PSScriptRoot\InteractiveTests.cs" "$PSScriptRoot\SpokenDesktop.cs"
if ($LASTEXITCODE) { throw 'Transfer test build failed.' }
if ($Desktop) { & "$out\TransferTests.exe" "$root\out\AirPilot.exe" }
else { & "$out\TransferTests.exe" }
if ($LASTEXITCODE) { throw 'Transfer tests failed.' }
