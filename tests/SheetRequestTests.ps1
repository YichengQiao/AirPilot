# Pure grammar and numeric policy checks. No spreadsheet application or files.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\sheet-requests'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe=Join-Path $out 'SheetRequestTests.exe'
& "$fx\csc.exe" /nologo /target:exe /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" "$root\src\SheetRequest.cs" "$PSScriptRoot\SheetRequestTests.cs"
if ($LASTEXITCODE) { throw 'Sheet request test build failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Sheet request test failed.' }
