[CmdletBinding()]
param([switch]$TestHost)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $csc = Join-Path $fx 'csc.exe'
    if (!(Test-Path -LiteralPath $csc)) { throw 'Windows x64 with .NET Framework 4.8 is required.' }
    $common = @('/nologo','/platform:x64','/codepage:65001','/optimize+','/langversion:5','/r:System.Xaml.dll',
        '/r:System.IO.Compression.dll','/r:System.Net.Http.dll','/r:System.Web.Extensions.dll','/r:System.Security.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll')
    foreach ($ref in 'WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech') {
        $common += "/r:$fx\WPF\$ref.dll"
    }
    New-Item -ItemType Directory -Force -Path '.build','out' | Out-Null
    & $csc @common /target:exe /out:.build\Icon.exe src\Ui.cs tools\Icon.cs
    if ($LASTEXITCODE) {throw 'Icon build failed'}
    & .\.build\Icon.exe .build\AirPilot.ico
    if ($LASTEXITCODE) {throw 'Icon render failed'}
    $sources = @(Get-ChildItem -LiteralPath 'src' -Recurse -File -Filter '*.cs' | Sort-Object FullName | ForEach-Object FullName)
    $common += '/win32manifest:src\App.manifest','/win32icon:.build\AirPilot.ico'
    $worker = '/resource:src\CalcWorker.py,AirPilot.CalcWorker'
    if ($TestHost) {
        & $csc @common $worker /target:exe /main:AirPilot.TestHost /out:.build\InteractiveTests.exe @sources tests\InteractiveTests.cs tests\SpokenDesktop.cs
    } else {
        & $csc @common $worker /target:winexe /out:out\AirPilot.exe @sources
        if ($LASTEXITCODE) {throw 'Desktop build failed'}
        & $csc @common /target:exe /out:out\AirPilot.Mcp.exe src\AssemblyInfo.cs src\Bridge\Bridge.cs tools\Mcp.cs
    }
    if ($LASTEXITCODE) { throw 'AirPilot build failed' }
} finally { Pop-Location }
