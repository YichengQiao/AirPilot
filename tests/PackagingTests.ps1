[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$version = [version](Get-Item -LiteralPath (Join-Path $root 'out\AirPilot.exe')).VersionInfo.FileVersion
$label = (Get-Item -LiteralPath (Join-Path $root 'out\AirPilot.exe')).VersionInfo.ProductVersion
if ($label -notin @($version.ToString(3), ($version.ToString(3) + '-dev'))) { throw 'Unexpected release label.' }
$zip = Join-Path $root ("dist\AirPilot-{0}-win-x64.zip" -f $label)
$id = [Guid]::NewGuid().ToString('N')
$test = [IO.Path]::GetFullPath((Join-Path $root ".build\package-$id"))
$extract = Join-Path $test 'unpacked'
$apps = Join-Path $test 'Programs\AirPilot Test'
$menu = Join-Path $test 'Start menu'
$link = Join-Path $menu 'AirPilot.lnk'
$installer = Join-Path $extract 'Install.ps1'
$uninstaller = Join-Path $apps 'Uninstall.ps1'
$options = @{ InstallDir = $apps; ShortcutDir = $menu; Confirm = $false }
function Assert-AirPilotTest([bool]$Condition, [string]$Description) {
    if (!$Condition) { throw "Packaging test failed: $Description" }
}
function Assert-AirPilotRefusal([scriptblock]$Action, [string]$Reason) {
    try { & $Action } catch {
        if ($_.Exception.Message -like "*$Reason*") { return }
        throw
    }
    throw "Expected refusal: $Reason"
}
Assert-AirPilotTest (!(Test-Path -LiteralPath $test)) 'isolated workspace'
Assert-AirPilotTest ($test.StartsWith([IO.Path]::GetFullPath((Join-Path $root '.build\')))) 'scratch folder scope'
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Assert-AirPilotTest ((Get-Content -LiteralPath "$zip.sha256" -Raw).Trim() -eq "$digest  $([IO.Path]::GetFileName($zip))") 'ZIP checksum'
Expand-Archive -LiteralPath $zip -DestinationPath $extract
$expected = @('AirPilot.exe','AirPilot.Mcp.exe','LICENSE','START-HERE.txt','SHA256SUMS.txt','Install.ps1','Uninstall.ps1')
$entries = @(Get-ChildItem -LiteralPath $extract -Force | ForEach-Object Name)
Assert-AirPilotTest (!(Compare-Object $expected $entries)) 'exact ZIP contents'
$manifest = [xml](Get-Content -LiteralPath (Join-Path $root 'src\App.manifest') -Raw)
Assert-AirPilotTest ($manifest.assembly.assemblyIdentity.version -eq $version.ToString()) 'Windows manifest version'
Assert-AirPilotTest ((Get-Content -LiteralPath (Join-Path $extract 'START-HERE.txt') -TotalCount 1 -Encoding UTF8).EndsWith($label)) 'quick start version'
foreach ($name in 'AirPilot.exe','AirPilot.Mcp.exe') {
    $item = Get-Item -LiteralPath (Join-Path $extract $name)
    Assert-AirPilotTest ($item.VersionInfo.ProductVersion -eq $label) "release label of $name"
    Assert-AirPilotTest ($item.VersionInfo.FileVersion -eq $version.ToString() -and [Reflection.AssemblyName]::GetAssemblyName($item.FullName).Version -eq $version) "version of $name"
    $a = (Get-FileHash -LiteralPath (Join-Path $extract $name)).Hash
    $b = (Get-FileHash -LiteralPath (Join-Path $root "out\$name")).Hash
    Assert-AirPilotTest ($a -eq $b) "compiled $name"
}
& $installer @options -WhatIf
Assert-AirPilotTest (!(Test-Path -LiteralPath $apps)) 'WhatIf created nothing'
& $installer @options
Assert-AirPilotTest (Test-Path -LiteralPath $link -PathType Leaf) 'scratch shortcut created'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
Assert-AirPilotTest ($shortcut.TargetPath -eq (Join-Path $apps 'AirPilot.exe')) 'shortcut points to test folder'
$keep = Join-Path $apps 'notes.txt'
[IO.File]::WriteAllText($keep, 'keep me')
& $installer @options
Assert-AirPilotTest ([IO.File]::ReadAllText($keep) -eq 'keep me') 'extra file survives update'
$readme = Join-Path $apps 'START-HERE.txt'
[IO.File]::AppendAllText($readme, 'edited')
Assert-AirPilotRefusal { & $installer @options } 'modified file'
Assert-AirPilotRefusal { & $uninstaller -ShortcutDir $menu -Confirm:$false } 'changed file'
Assert-AirPilotTest (Test-Path -LiteralPath $link) 'failed uninstall preserved shortcut'
[IO.File]::Copy((Join-Path $extract 'START-HERE.txt'), $readme, $true)
& $uninstaller -ShortcutDir $menu -Confirm:$false
Assert-AirPilotTest (!(Test-Path -LiteralPath $link)) 'scratch shortcut removed'
Assert-AirPilotTest (@(Get-ChildItem -LiteralPath $apps -Force).Count -eq 1) 'only test data retained'
Assert-AirPilotTest ([IO.File]::ReadAllText($keep) -eq 'keep me') 'test data survives removal'
Assert-AirPilotRefusal { & $installer @options } 'empty folder'
$plain = Join-Path $test 'No link'
& $installer -InstallDir $plain -NoShortcut -Confirm:$false
& (Join-Path $plain 'Uninstall.ps1') -ShortcutDir $menu -Confirm:$false
Assert-AirPilotTest (!(Test-Path -LiteralPath $plain)) 'uninstall removes empty managed directory'

# Simulate an older managed version, then lock a later file. Staging must
# restore the old file in response to a mid-update sharing violation.
$prev = Join-Path $test 'Earlier version'
& $installer -InstallDir $prev -NoShortcut -Confirm:$false
$oldReadme = Join-Path $prev 'START-HERE.txt'
$recordPath = Join-Path $prev 'AirPilot.install.json'
$record = Get-Content -LiteralPath $recordPath -Raw -Encoding UTF8 | ConvertFrom-Json
[IO.File]::WriteAllText($oldReadme, 'previous version')
$record.Hashes.'START-HERE.txt' = (Get-FileHash -LiteralPath $oldReadme).Hash
[IO.File]::WriteAllText($recordPath, ($record | ConvertTo-Json -Depth 3), [Text.Encoding]::UTF8)
$oldUninstall = Join-Path $prev 'Uninstall.ps1'
$held = [IO.File]::Open($oldUninstall, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $failed = $false
    try { & $installer -InstallDir $prev -NoShortcut -Confirm:$false -WarningAction SilentlyContinue } catch { $failed = $true }
    Assert-AirPilotTest $failed 'update must fail while an installed file is locked'
    Assert-AirPilotTest ([IO.File]::ReadAllText($oldReadme) -eq 'previous version') 'restore after update failure'
    Assert-AirPilotRefusal { & $oldUninstall -ShortcutDir $menu -Confirm:$false } 'File in use'
    Assert-AirPilotTest (Test-Path -LiteralPath (Join-Path $prev 'AirPilot.exe')) 'locked uninstall preserved program'
} finally { $held.Dispose() }
& $installer -InstallDir $prev -NoShortcut -Confirm:$false
Assert-AirPilotTest ([IO.File]::ReadAllText($oldReadme) -ne 'previous version') 'update replaced earlier version'
& $oldUninstall -ShortcutDir $menu -Confirm:$false
[IO.File]::AppendAllText((Join-Path $extract 'LICENSE'), 'changed')
Assert-AirPilotRefusal { & $installer @options } 'verification failed'
Write-Output "PASS package, checksums, install/update/rollback guards and uninstall under $test"
