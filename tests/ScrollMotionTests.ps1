# Only the recognizer grammar and motion state. No native or desktop code.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\scroll-motion'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'ScrollMotionTests.exe'
& "$fx\csc.exe" /nologo /target:exe /optimize+ /warnaserror+ /platform:x64 /codepage:65001 /langversion:5 "/out:$exe" `
    "$root\src\ScrollMotion.cs" "$root\src\ScrollSpeech.cs" "$PSScriptRoot\ScrollMotionTests.cs"
if ($LASTEXITCODE) { throw 'Cannot compile scroll motion tests.' }
& $exe
if ($LASTEXITCODE) { throw 'Scroll motion regression failed.' }
