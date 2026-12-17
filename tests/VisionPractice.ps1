param([ValidateRange(1024,65535)][int]$Port=18332)
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$folder=Join-Path $base '.build\vision-tests'
New-Item -ItemType Directory -Force -Path $folder | Out-Null
$app=Join-Path $base 'out\AirPilot.exe'
Copy-Item -LiteralPath $app -Destination "$folder\AirPilot.exe" -Force
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /langversion:5 /warnaserror+ `
    "/out:$folder\VisionPractice.exe" "/r:$folder\AirPilot.exe" "$PSScriptRoot\VisionPractice.cs"
if ($LASTEXITCODE) { throw 'Vision benchmark compilation failed.' }
& "$folder\VisionPractice.exe" $app $Port
if ($LASTEXITCODE) { throw 'Vision benchmark failed. Check the first error above.' }
