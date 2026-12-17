# String-only regression. Never opens a desktop window or an audio input.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\dictation-text'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'DictationTextTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\Native\DictationLine.cs" "$root\src\DictationText.cs" "$PSScriptRoot\DictationTextTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile dictation text tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Dictation text regression failed.' }
