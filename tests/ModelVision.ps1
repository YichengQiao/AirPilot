param([ValidateRange(1,65535)][int]$Port=18332,[ValidateSet('both','tiles','notes')][string]$Cases='both')
$ErrorActionPreference = 'Stop'
$base = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $base '.build\model-vision'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$exe = Join-Path $folder 'AirPilotVisionCheck.exe'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$refs = @('/r:System.Xaml.dll','/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',
    '/r:System.Security.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll')
foreach ($ref in 'WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech') {
    $refs += "/r:$fx\WPF\$ref.dll"
}
$sources = @(Get-ChildItem -LiteralPath "$base\src" -Recurse -File -Filter '*.cs' | ForEach-Object FullName)
& "$fx\csc.exe" /nologo /target:exe /main:ModelVision /platform:x64 /codepage:65001 /langversion:5 /optimize+ "/out:$exe" "/win32manifest:$base\src\App.manifest" @refs @sources "$PSScriptRoot\ModelVision.cs"
if ($LASTEXITCODE) { throw 'Vision test compilation failed.' }
& $exe $Port $Cases
if ($LASTEXITCODE) { throw 'Local vision test failed.' }
