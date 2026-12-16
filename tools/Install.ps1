[CmdletBinding(SupportsShouldProcess = $true, ConfirmImpact = 'High')]
param(
    [string]$InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\AirPilot'),
    [string]$ShortcutDir = [Environment]::GetFolderPath('Programs'),
    [switch]$NoShortcut
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-AirPilotDirectory([string]$Path) {
    if ($Path -notmatch '^[a-zA-Z]:[\\/]') { throw 'Choose an absolute local folder.' }
    $folder = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    if ($folder.Length -le 3) { throw 'Choose a dedicated folder below the drive root.' }
    if ((Test-Path -LiteralPath $folder) -and
        ((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Refusing redirected folder: $folder"
    }
    return $folder
}
function Get-AirPilotHash([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a regular file: $Path"
    }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

$dest = Get-AirPilotDirectory $InstallDir
$shortcut = ''
if (!$NoShortcut) {
    $ShortcutDir = Get-AirPilotDirectory $ShortcutDir
    $shortcut = Join-Path $ShortcutDir 'AirPilot.lnk'
}
$files = @('AirPilot.exe','AirPilot.Mcp.exe','LICENSE','START-HERE.txt','Uninstall.ps1')
$hashes = @{}
$checks = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SHA256SUMS.txt') -Encoding Ascii)
foreach ($name in $files + 'Install.ps1') {
    $digest = Get-AirPilotHash (Join-Path $PSScriptRoot $name)
    if ($checks -notcontains "$digest  $name") { throw "Package verification failed for $name" }
    if ($name -ne 'Install.ps1') { $hashes[$name] = $digest }
}

$markerName = 'AirPilot.install.json'
$marker = Join-Path $dest $markerName
$updating = Test-Path -LiteralPath $marker -PathType Leaf
if ($updating) {
    Get-AirPilotHash $marker | Out-Null
    $old = Get-Content -Raw -Encoding UTF8 -LiteralPath $marker | ConvertFrom-Json
    if ($old.Layout -ne 'AirPilot.win.v1' -or $old.Root -ne $dest -or $old.Shortcut -ne $shortcut) {
        throw 'Use the original installation and shortcut options to update this copy.'
    }
    foreach ($name in $files) {
        $path = Join-Path $dest $name
        if ((Test-Path -LiteralPath $path) -and (Get-AirPilotHash $path) -ne $old.Hashes.$name) {
            throw "Preserving modified file. Move it out of the install folder first: $name"
        }
    }
} elseif ((Test-Path -LiteralPath $dest) -and (Get-ChildItem -LiteralPath $dest -Force | Select-Object -First 1)) {
    throw 'Choose an empty folder or an existing managed AirPilot installation.'
}
$hasLink = $shortcut -and (Test-Path -LiteralPath $shortcut)
if ($hasLink -and (!$updating -or (Get-AirPilotHash $shortcut) -ne $old.ShortcutHash)) {
    throw 'Preserving existing Start menu shortcut. Choose -NoShortcut or move the existing link.'
}
if (!$PSCmdlet.ShouldProcess("$dest (shortcut: $shortcut)", 'Install or update AirPilot for this user')) { return }

# Stage verified files first. Replace only previously installed files and
# keep a rollback copy until the new installation record has been written.
[IO.Directory]::CreateDirectory($dest) | Out-Null
$stage = Join-Path $dest ('.setup-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null
$changed = @()
$createdLink = $false
try {
    foreach ($name in $files) {
        $copy = Join-Path $stage $name
        [IO.File]::Copy((Join-Path $PSScriptRoot $name), $copy)
        if ((Get-AirPilotHash $copy) -ne $hashes[$name]) { throw "Staging failed for $name" }
    }
    foreach ($name in $files) {
        $path = Join-Path $dest $name
        $copy = Join-Path $stage $name
        if ($updating -and (Test-Path -LiteralPath $path)) {
            [IO.File]::Replace($copy, $path, "$copy.bak")
        } else {
            [IO.File]::Move($copy, $path)
        }
        $changed += $name
    }
    $linkHash = ''
    if ($shortcut) {
        if (!$hasLink) {
            [IO.Directory]::CreateDirectory($ShortcutDir) | Out-Null
            $shell = New-Object -ComObject WScript.Shell
            $lnk = $shell.CreateShortcut((Join-Path $stage 'AirPilot.lnk'))
            $lnk.TargetPath = Join-Path $dest 'AirPilot.exe'
            $lnk.WorkingDirectory = $dest
            $lnk.Description = 'AirPilot'
            $lnk.Save()
            [IO.File]::Copy((Join-Path $stage 'AirPilot.lnk'), $shortcut)
            $createdLink = $true
        }
        $linkHash = Get-AirPilotHash $shortcut
    }
    $record = [ordered]@{ Layout = 'AirPilot.win.v1'; Root = $dest; Shortcut = $shortcut; ShortcutHash = $linkHash; Hashes = $hashes }
    $draft = Join-Path $stage $markerName
    [IO.File]::WriteAllText($draft, ($record | ConvertTo-Json -Depth 3), [Text.Encoding]::UTF8)
    if ($updating) { [IO.File]::Replace($draft, $marker, "$draft.bak") }
    else { [IO.File]::Move($draft, $marker) }
} catch {
    if ($createdLink) { Remove-Item -LiteralPath $shortcut }
    foreach ($name in $changed) {
        $path = Join-Path $dest $name
        $backup = Join-Path $stage "$name.bak"
        if (Test-Path -LiteralPath $backup) { [IO.File]::Replace($backup, $path, (Join-Path $stage $name)) }
        elseif ((Get-AirPilotHash $path) -eq $hashes[$name]) { Remove-Item -LiteralPath $path }
    }
    Write-Warning "Setup failed. Quit both AirPilot processes before retrying. Staging files retained in $stage"
    throw
}
foreach ($name in $files + $markerName) {
    $backup = Join-Path $stage "$name.bak"
    if (Test-Path -LiteralPath $backup) { Remove-Item -LiteralPath $backup }
}
if ($createdLink) { Remove-Item -LiteralPath (Join-Path $stage 'AirPilot.lnk') }
[IO.Directory]::Delete($stage, $false)
Write-Output "AirPilot installed at $dest"
