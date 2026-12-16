param([int]$Port = 18331, [ValidateSet('both', 'en', 'zh')][string]$Language = 'both')
$ErrorActionPreference = 'Stop'
$base = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $base '.build\model-tests'
$app = Join-Path $base 'out\AirPilot.exe'
if (!(Test-Path -LiteralPath $app)) { throw 'Run build.ps1 before testing the practice window.' }
New-Item -ItemType Directory -Force -Path $folder | Out-Null
# Resolve the test API from the same build as the practice app, without rebuilding it.
Copy-Item -LiteralPath $app -Destination "$folder\AirPilot.exe" -Force
$exe = Join-Path $folder 'ModelPractice.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /langversion:5 /warnaserror+ "/out:$exe" "/r:$folder\AirPilot.exe" "$PSScriptRoot\ModelPractice.cs"
if ($LASTEXITCODE -ne 0) { throw 'Practice check compilation failed.' }
& $exe $app $Port $Language
if ($LASTEXITCODE -ne 0) { throw 'Real local model practice check failed.' }
