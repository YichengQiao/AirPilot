# Optional foreground CPU service. No changes to Windows or to AirPilot settings.
[CmdletBinding()]
param(
    [switch]$Install,
    [ValidateRange(1024,65535)][int]$Port = 18731,
    [scriptblock]$WhileRunning
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root '.build\whisper'
New-Item -ItemType Directory -Path $cache -Force | Out-Null
$archive = Join-Path $cache 'whisper-bin-x64.zip'
$model = Join-Path $cache 'ggml-small-q5_1.bin'
function Get-WhisperFile([string]$Path, [string]$Uri, [string]$Digest) {
    if (Test-Path -LiteralPath $Path) {
        if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Digest) {
            throw "SHA-256 mismatch. Move aside the unexpected file and retry with -Install. $Path"
        }
        return
    }
    if (!$Install) { throw "Missing $Path. Run tools\Start-Whisper.ps1 -Install first." }
    $temp = "$Path.$([Guid]::NewGuid().ToString('N')).part"
    try {
        Write-Host "Downloading $Uri"
        $ProgressPreference = 'SilentlyContinue'
        Invoke-WebRequest -UseBasicParsing -Uri $Uri -OutFile $temp -TimeoutSec 600
        if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $Digest) { throw 'Download SHA-256 mismatch' }
        [IO.File]::Move($temp, $Path)
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
}
Get-WhisperFile $archive 'https://github.com/ggml-org/whisper.cpp/releases/download/v1.9.2/whisper-bin-x64.zip' '49dcc16de826f20bd53d44f947a1ae49dfa81f86cad67a64d80820cb192d674a'
Get-WhisperFile $model 'https://huggingface.co/ggerganov/whisper.cpp/resolve/5359861c739e955e79d9a303bcbc70fb988958b1/ggml-small-q5_1.bin' 'ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb'

# Never run a previously extracted executable or pick up extra backend DLLs.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$runtime = Join-Path $cache ('server-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $runtime | Out-Null
$files = @()
$server = $null
try {
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($item in $zip.Entries) {
            if ($item.FullName -notmatch '^Release/(whisper-server\.exe|whisper\.dll|ggml[-\w]*\.dll)$') { continue }
            $dest = Join-Path $runtime $item.Name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($item, $dest)
            $files += $dest
        }
    } finally { $zip.Dispose() }

    # Keep the sample server's model-loading route off predictable browser URLs.
    $route = '/' + [Guid]::NewGuid().ToString('N')
    $url = "http://127.0.0.1:$Port$route/inference"
    $options = @('--host','127.0.0.1','--port',$Port,'--request-path',$route,'--no-timestamps','-t',6,'-m','..\ggml-small-q5_1.bin')
    $server = Start-Process -FilePath "$runtime\whisper-server.exe" -WorkingDirectory $runtime -WindowStyle Hidden -ArgumentList $options -PassThru
    $ready = $false
    for ($i = 0; $i -lt 200; $i++) {
        if ($server.HasExited) { throw 'Whisper exited. Check the port and Windows x64 runtime.' }
        $client = [Net.Sockets.TcpClient]::new()
        try { $client.Connect([Net.IPAddress]::Loopback, $Port); $ready = $true }
        catch [Net.Sockets.SocketException] { Start-Sleep -Milliseconds 100 }
        finally { $client.Dispose() }
        if ($ready) { break }
    }
    if (!$ready) { throw 'Whisper startup timed out.' }
    Start-Sleep -Milliseconds 300
    if ($server.HasExited) { throw 'Whisper failed to bind the selected port.' }
    if ($WhileRunning) { & $WhileRunning $url }
    else {
        Write-Host "Paste this address into AirPilot's Loopback Whisper URL field. Press Ctrl+C to stop."
        Write-Host $url
        while (!$server.HasExited) { Start-Sleep -Milliseconds 300 }
        if ($server.ExitCode -ne 0) { throw "Whisper exited with $($server.ExitCode)" }
    }
} finally {
    if ($server) {
        if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
        $server.Dispose()
    }
    foreach ($file in $files) { Remove-Item -LiteralPath $file }
    [IO.Directory]::Delete($runtime, $false)
}
