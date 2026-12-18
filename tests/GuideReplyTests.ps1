# Only a synthetic control and the local grammar. No window or audio device.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\guide-replies'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe = Join-Path $out 'GuideReplyTests.exe'
$files = 'Contracts.cs','Local.cs','GuideReply.cs','SpokenField.cs','Native\DictationLine.cs' | ForEach-Object { Join-Path "$root\src" $_ }
& "$fx\csc.exe" /nologo /target:exe /warnaserror+ /codepage:65001 /langversion:5 "/out:$exe" @files "$PSScriptRoot\GuideReplyTests.cs"
if ($LASTEXITCODE) { throw 'Guide reply test build failed.' }
& $exe
if ($LASTEXITCODE) { throw 'Guide reply tests failed.' }
