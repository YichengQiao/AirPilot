param([ValidateRange(1024,65535)][int]$Port=18335)
$ErrorActionPreference = 'Stop'
$base = Split-Path -Parent $PSScriptRoot
$folder = Join-Path $base '.build\grounding'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$sources = (Get-ChildItem -LiteralPath "$base\src\Models" -Filter '*.cs').FullName
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 `
    /langversion:5 /warnaserror+ /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll `
    "/out:$folder\VisualGrounding.exe" "$base\src\Contracts.cs" $sources "$PSScriptRoot\VisualGrounding.cs"
if ($LASTEXITCODE) { throw 'Visual grounding test compilation failed.' }
& "$folder\VisualGrounding.exe" $Port
if ($LASTEXITCODE) { throw 'Visual grounding check failed. Review the per-case output.' }
