param([switch]$LocalInference, [int]$Port = 18331)
$ErrorActionPreference = 'Stop'
$base = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $base '.build\model-tests'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$exe = Join-Path $folder 'ModelTests.exe'
$sources = (Get-ChildItem -LiteralPath "$base\src\Models" -Filter '*.cs').FullName
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /codepage:65001 /langversion:5 /warnaserror+ "/out:$exe" /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll "$base\src\Contracts.cs" $sources "$PSScriptRoot\ModelTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Planner compilation failed.' }
if ($LocalInference) { & $exe $Port } else { & $exe }
if ($LASTEXITCODE -ne 0) { throw 'Planner test failed.' }
