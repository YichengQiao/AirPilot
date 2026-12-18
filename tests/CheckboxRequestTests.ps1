# Pure routing and state requests. No UI, speech engine or input provider.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\checkbox-request'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'CheckboxRequestTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\ToggleSpeech.cs" "$root\src\CheckboxRequest.cs" "$PSScriptRoot\CheckboxRequestTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile checkbox request tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Checkbox request regression failed.' }
