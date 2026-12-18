# Optional offline test. Build AirPilot separately and populate .build\sense
# first. No model download, microphone, recognition service or UI is used.
# -NoiseStudy runs only the paired synthetic measurement and writes
# .build\portable-speech-tests\CommandNoiseStudy.tsv.
# -DraftStudy measures an optional second reading and four English phrasings
# in CommandDraftStudy.tsv and CommandPhrasing.tsv in that same directory.
[CmdletBinding()]
param([switch]$BuildOnly,[switch]$NoiseStudy,[switch]$DraftStudy)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$app = Join-Path $root 'out\AirPilot.exe'
$cache = Join-Path $root '.build\sense'
$output = Join-Path $root '.build\portable-speech-tests'
New-Item -ItemType Directory -Force -Path $output | Out-Null
$exe = Join-Path $output 'PortableSpeechTests.exe'
$extra = @()
if ($DraftStudy -and $NoiseStudy) { throw 'Run only one study at a time.' }
if ($NoiseStudy -or $DraftStudy) {
    $exe = Join-Path $output 'CommandNoiseStudy.exe'
    $voice = Join-Path $root 'src\Voice'
    $extra = @('/define:COMMAND_NOISE_STUDY','/r:System.Web.Extensions.dll',
        "$voice\SpeechAudio.cs","$voice\CommandNoise.cs","$voice\VoiceInput.cs",
        "$voice\WhisperQueue.cs","$voice\LoopbackWhisper.cs",
        "$PSScriptRoot\SpeechBackground.cs","$PSScriptRoot\CommandNoiseStudy.cs")
    if ($DraftStudy) {
        $exe = Join-Path $output 'CommandDraftStudy.exe'
        $extra += @('/define:COMMAND_DRAFT_STUDY',"$root\src\Contracts.cs",
            "$voice\SpokenCommand.cs","$voice\SpokenPause.cs","$PSScriptRoot\CommandDraftStudy.cs")
    }
}
& "$fx\csc.exe" /nologo /platform:x64 /langversion:5 /codepage:65001 /optimize+ /main:PortableSpeechTests `
    /r:System.IO.Compression.dll /r:System.Net.Http.dll "/r:$fx\WPF\System.Speech.dll" `
    "/out:$exe" "$root\src\Portable\*.cs" "$PSScriptRoot\PortableSpeechTests.cs" @extra
if ($LASTEXITCODE) { throw 'Portable speech test build failed.' }
if ($BuildOnly) { return }
if (!(Test-Path -LiteralPath $app -PathType Leaf)) { throw 'Build out\AirPilot.exe first.' }
if (!(Test-Path -LiteralPath $cache -PathType Container)) { throw 'Expected the existing offline .build\sense cache.' }
$run = Join-Path $output ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
try {
    & $exe $app $cache $run
    if ($LASTEXITCODE) { throw 'Portable speech worker tests failed.' }
} finally {
    $item = Get-Item -LiteralPath $run -Force
    if ($item.Parent.FullName -eq $output -and $item.Name -match '^[0-9a-f]{32}$' -and !$item.LinkType) {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
}
