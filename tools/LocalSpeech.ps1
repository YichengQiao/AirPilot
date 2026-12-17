<#
.SYNOPSIS
Tests local Whisper with synthetic speech, or serves it until Ctrl+C. See docs/local-speech.md.
.EXAMPLE
.\tools\LocalSpeech.ps1 -Download -Test
.EXAMPLE
.\tools\LocalSpeech.ps1 -Serve
.EXAMPLE
.\tools\LocalSpeech.ps1 -Benchmark
.EXAMPLE
.\tools\LocalSpeech.ps1 -OnReady { Start-Process .\out\AirPilot.exe -Wait }
#>
[CmdletBinding(DefaultParameterSetName='Test')]
param(
    [switch]$Download,
    [switch]$UseHfMirror,
    [switch]$EnglishOnly,
    [Parameter(ParameterSetName='Test')][switch]$Test,
    [Parameter(ParameterSetName='Benchmark', Mandatory=$true)][switch]$Benchmark,
    [Parameter(ParameterSetName='Serve', Mandatory=$true)][switch]$Serve,
    [Parameter(ParameterSetName='OnReady', Mandatory=$true)][scriptblock]$OnReady,
    [ValidateRange(1024,65535)][int]$Port = 18237,
    [ValidateRange(1,32)][int]$Threads = [Math]::Max(1, [Math]::Min(6, [int]([Environment]::ProcessorCount / 2)))
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root '.build\whisper'
if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $Port) {
    throw "Port $Port is busy. Choose a different -Port."
}
New-Item -ItemType Directory -Force -Path $cache | Out-Null

function Get-SpeechAsset([string]$Name, [string]$Url, [string]$Sha256) {
    $path = Join-Path $cache $Name
    if (!(Test-Path -LiteralPath $path)) {
        if (!$Download) { throw "Missing $Name. Run tools\LocalSpeech.ps1 -Download -Test to fetch the pinned files." }
        $part = "$path.$([guid]::NewGuid()).part"
        try {
            Write-Host "Downloading $Url"
            Invoke-WebRequest -Uri $Url -OutFile $part -UseBasicParsing -TimeoutSec 300
            if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $Sha256) { throw "SHA256 mismatch for $Name" }
            Move-Item -LiteralPath $part -Destination $path
        } finally {
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part }
        }
    } elseif ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Sha256) {
        throw "SHA256 mismatch for $path. Check the cached file before retrying."
    }
}

$modelHost = if ($UseHfMirror) { 'hf-mirror.com' } else { 'huggingface.co' }
Get-SpeechAsset 'whisper-bin-x64.zip' 'https://github.com/ggml-org/whisper.cpp/releases/download/b5907/whisper-bin-x64.zip' 'ecca07b277d943e9b9f4712856a144b857271a6b333104e511e1988e80db582b'
$weights = if ($EnglishOnly) { 'ggml-base.en.bin' } else { 'ggml-base.bin' }
$digest = if ($EnglishOnly) { 'a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002' }
    else { '60ed5bc3dd14eea856493d334349b405782ddcaf0028d4b5df4088345fba2efe' }
Get-SpeechAsset $weights "https://$modelHost/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/$weights" $digest

# Extract verified binaries into a clean directory. Keep the original archive for offline restarts.
$run = Join-Path $cache ([guid]::NewGuid().ToString('N'))
$server = $null
try {
    Expand-Archive -LiteralPath "$cache\whisper-bin-x64.zip" -DestinationPath $run
    $bin = Join-Path $run 'Release'
    $exe = Join-Path $bin 'whisper-server.exe'
    $url = "http://127.0.0.1:$Port/v1/audio/transcriptions"
    $options = @('--host','127.0.0.1','--port',"$Port",'--threads',"$Threads",'--no-gpu',
        '--model',"..\..\$weights",'--inference-path','/v1/audio/transcriptions')
    $server = Start-Process -FilePath $exe -ArgumentList $options -WorkingDirectory $bin -PassThru -WindowStyle Hidden
    $timeout = [DateTime]::UtcNow.AddSeconds(30)
    do {
        if ($server.HasExited) { throw "Whisper failed to start. Check port $Port and the Windows x64 runtime." }
        if ([DateTime]::UtcNow -gt $timeout) { throw 'Whisper startup timed out.' }
        Start-Sleep -Milliseconds 200
        $listeners = @(Get-NetTCPConnection -State Listen -OwningProcess $server.Id -ErrorAction SilentlyContinue)
    } until ($listeners.Count)
    if ($listeners.Count -ne 1 -or $listeners[0].LocalAddress -ne '127.0.0.1' -or $listeners[0].LocalPort -ne $Port) {
        throw 'Unexpected Whisper listener.'
    }
    Write-Host "Whisper $weights (CPU, $Threads threads) | AirPilot URL $url"
    if ($OnReady) {
        & $OnReady
        return
    }
    if ($Serve) {
        Write-Host 'Keep this console open. Press Ctrl+C to stop.'
        while (!$server.WaitForExit(500)) {}
        if ($server.ExitCode) { throw "Whisper exited with code $($server.ExitCode)." }
        return
    }
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    & "$fx\csc.exe" /nologo /platform:x64 /codepage:65001 /langversion:5 /r:"$fx\WPF\System.Speech.dll" `
        /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$run\LocalSpeech.exe" `
        "$root\src\Voice\*.cs" "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\tests\LocalSpeech.cs"
    if ($LASTEXITCODE) { throw 'Could not compile the local speech test.' }
    $testArgs = @($url)
    if ($Benchmark) { $testArgs += '--benchmark' }
    if ($EnglishOnly) { $testArgs += '--english-only' }
    & "$run\LocalSpeech.exe" @testArgs
    if ($LASTEXITCODE) { throw 'Local speech test failed. Check the reported command matches and installed synthesis voices.' }
} finally {
    if ($null -ne $server) {
        if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
        $server.Dispose()
    }
    if (Test-Path -LiteralPath $run) {
        $item = Get-Item -LiteralPath $run
        if ($item.Parent.FullName -eq $cache -and $item.Name -match '^[0-9a-f]{32}$' -and !$item.LinkType) {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
        }
    }
}
