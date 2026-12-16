[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [string]$ShortcutDir = [Environment]::GetFolderPath('Programs')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Test-AirPilotFile([string]$Path, [string]$Hash) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Hash) {
        throw "Preserving a changed file. Move it aside before retrying: $Path"
    }
}
$root = [IO.Path]::GetFullPath($PSScriptRoot).TrimEnd('\')
$marker = Join-Path $root 'AirPilot.install.json'
if (!(Test-Path -LiteralPath $marker -PathType Leaf)) {
    throw 'Run the copy of Uninstall.ps1 in the installed AirPilot folder. Portable copies need no uninstaller.'
}
foreach ($path in @($root, $marker)) {
    if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Refusing a redirected installation: $path"
    }
}
$record = Get-Content -Raw -Encoding UTF8 -LiteralPath $marker | ConvertFrom-Json
if ($record.Layout -ne 'AirPilot.win.v1' -or $record.Root -ne $root) {
    throw 'Unrecognized installation. No files were removed.'
}
$remove = @()
if ($record.Shortcut) {
    $shortcut = Join-Path ([IO.Path]::GetFullPath($ShortcutDir)) 'AirPilot.lnk'
    if ($record.Shortcut -ne $shortcut) { throw 'Pass the original -ShortcutDir to remove this installation.' }
    if (Test-Path -LiteralPath $shortcut) {
        Test-AirPilotFile $shortcut $record.ShortcutHash
        $remove += $shortcut
    }
}
foreach ($name in 'AirPilot.exe','AirPilot.Mcp.exe','LICENSE','START-HERE.txt','Uninstall.ps1') {
    $path = Join-Path $root $name
    if (Test-Path -LiteralPath $path) {
        Test-AirPilotFile $path $record.Hashes.$name
        $remove += $path
    }
}
if (!$PSCmdlet.ShouldProcess($root, 'Remove managed AirPilot files and shortcut only. Keep settings and other files')) { return }
# Check for a running app, an open MCP helper or a locked script before
# deleting anything. Never terminate a running application to uninstall it.
foreach ($file in $remove + $marker) {
    try { [IO.File]::Open($file, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None).Dispose() }
    catch { throw "File in use or read-only. Close AirPilot and MCP clients first: $file" }
}
foreach ($file in $remove + $marker) { Remove-Item -LiteralPath $file -ErrorAction Stop }
if (!(Get-ChildItem -LiteralPath $root -Force | Select-Object -First 1)) {
    [IO.Directory]::Delete($root, $false)
} else {
    Write-Output "Unrelated files retained in $root"
}
Write-Output 'AirPilot uninstalled. Per-user settings were preserved.'
