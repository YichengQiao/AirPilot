[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
$root = Split-Path -Parent $PSScriptRoot
$files = [ordered]@{
    'AirPilot.exe'     = Join-Path $root 'out\AirPilot.exe'
    'AirPilot.Mcp.exe' = Join-Path $root 'out\AirPilot.Mcp.exe'
    'LICENSE'          = Join-Path $root 'LICENSE'
    'START-HERE.txt'   = Join-Path $PSScriptRoot 'START-HERE.txt'
    'Install.ps1'      = Join-Path $PSScriptRoot 'Install.ps1'
    'Uninstall.ps1'    = Join-Path $PSScriptRoot 'Uninstall.ps1'
}
$version = [version](Get-Item -LiteralPath $files['AirPilot.exe']).VersionInfo.FileVersion
$label = (Get-Item -LiteralPath $files['AirPilot.exe']).VersionInfo.ProductVersion
if ($label -notin @($version.ToString(3), ($version.ToString(3) + '-dev'))) { throw 'Unexpected release label.' }
$name = 'AirPilot-' + $label + '-win-x64.zip'
$folder = Join-Path $root 'dist'
[IO.Directory]::CreateDirectory($folder) | Out-Null
$zip = Join-Path $folder $name
foreach ($path in @($folder, $zip, "$zip.sha256")) {
    if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing redirected package path: $path"
    }
}

# A fixed allowlist excludes local state, API keys, test recordings and build debris.
$payload = [ordered]@{}
$sha = [Security.Cryptography.SHA256]::Create()
try {
    $manifest = foreach ($entry in $files.GetEnumerator()) {
        $bytes = [IO.File]::ReadAllBytes($entry.Value)
        if (!$bytes.Length) { throw "Empty package input: $($entry.Key)" }
        $payload[$entry.Key] = $bytes
        $hex = [BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-', '').ToLowerInvariant()
        "$hex  $($entry.Key)"
    }
} finally { $sha.Dispose() }
$payload['SHA256SUMS.txt'] = [Text.Encoding]::ASCII.GetBytes(($manifest -join "`n") + "`n")

$stream = [IO.File]::Open($zip, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
try {
    $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($entry in $payload.GetEnumerator()) {
            $item = $archive.CreateEntry($entry.Key, [IO.Compression.CompressionLevel]::Optimal)
            # The same input files produce the same ZIP on the same toolchain.
            $item.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $writer = $item.Open()
            try { $writer.Write($entry.Value, 0, $entry.Value.Length) } finally { $writer.Dispose() }
        }
    } finally { $archive.Dispose() }
} finally { $stream.Dispose() }
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText("$zip.sha256", "$digest  $name`n", [Text.Encoding]::ASCII)
Write-Output "Built $zip"
Write-Output "SHA256 $digest"
