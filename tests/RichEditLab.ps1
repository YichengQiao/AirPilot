# Only a disposable native control, never the user's Notepad process or profile.
[CmdletBinding()]
param([switch]$BuildOnly,[switch]$SystemOnly,[switch]$VerifyOnly)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\rich-edit'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$exe=Join-Path $out 'RichEditLab.exe'
$refs='UIAutomationClient','UIAutomationTypes','WindowsBase' |
    ForEach-Object { "/r:$fx\WPF\$_.dll" }
& "$fx\csc.exe" /nologo /codepage:65001 /langversion:5 /platform:x64 @refs /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll "/win32manifest:$root\src\App.manifest" "/out:$exe" `
    "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\RichEditLab.cs"
if ($LASTEXITCODE) { throw 'Cannot compile the native RichEdit lab.' }
if ($BuildOnly) { return }
if ($VerifyOnly) {
    & $exe --verify-system
    if ($LASTEXITCODE) { throw 'System RichEdit signature check failed.' }
    return
}
if ($SystemOnly) {
    Write-Output 'System RICHEDIT50W only. Not a Notepad application test.'
    & $exe --run system
    if ($LASTEXITCODE) { throw 'System RichEdit checks failed.' }
    return
}
if (!(Get-Command Get-AppxPackage -ErrorAction SilentlyContinue)) {
    Write-Output 'SKIP - Cannot verify installed application packages.'
    return
}
$packages=@(Get-AppxPackage -Name Microsoft.WindowsNotepad | Where-Object {
    $_.PackageFamilyName -ceq 'Microsoft.WindowsNotepad_8wekyb3d8bbwe' -and
    $_.Publisher -ceq 'CN=Microsoft Corporation, O=Microsoft Corporation, L=Redmond, S=Washington, C=US' -and
    $_.SignatureKind -eq 'Store' -and $_.Status -eq 'Ok' -and !$_.IsDevelopmentMode -and
    $_.PackageFullName -cmatch '^Microsoft\.WindowsNotepad_\d+\.\d+\.\d+\.\d+_x64__8wekyb3d8bbwe$'
})
if ($packages.Count -ne 1) {
    Write-Output 'SKIP - Need one installed Microsoft Store x64 Windows Notepad package.'
    return
}
$pkg=$packages[0]
$expected=Join-Path ([Environment]::GetFolderPath('ProgramFiles')) "WindowsApps\$($pkg.PackageFullName)"
if ($pkg.InstallLocation -ne $expected) {
    Write-Output 'SKIP - Package is outside the system WindowsApps directory.'
    return
}
foreach ($file in 'riched20.dll','msptls.dll') {
    if (!(Test-Path -LiteralPath (Join-Path $expected "Notepad\$file") -PathType Leaf)) {
        Write-Output "SKIP - Package does not provide the required $file."
        return
    }
}
Write-Output "Native control only, package $($pkg.Version). Not a Notepad application test."
& $exe --run $pkg.PackageFullName
if ($LASTEXITCODE) { throw 'Native RichEdit checks failed.' }
