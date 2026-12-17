# No screenshot, model or input. -Live adds temporary, isolated Edge fixtures.
param(
    [switch]$Live,
    [switch]$App,
    [switch]$NoTranslation,
    [ValidateSet('both','zh','en')][string]$Language='both'
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\edge-surface'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs=@('UIAutomationClient','UIAutomationTypes','WindowsBase') | ForEach-Object { "/r:$fx\WPF\$_.dll" }
$exe=Join-Path $out 'EdgeSurface.exe'
$options=@('/nologo','/warnaserror+','/codepage:65001','/langversion:5','/platform:x64',
    '/r:System.Drawing.dll','/r:System.Windows.Forms.dll',"/win32manifest:$root\src\App.manifest","/out:$exe")
& "$fx\csc.exe" @options @refs "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\EdgeSurface.cs"
if ($LASTEXITCODE) { throw 'Edge ownership tests failed to build.' }
& $exe
if ($LASTEXITCODE) { throw 'Edge ownership rejection checks failed.' }
if (!$Live) { return }
$edge=@('ProgramFilesX86','ProgramFiles') | ForEach-Object {
    Join-Path ([Environment]::GetFolderPath($_)) 'Microsoft\Edge\Application\msedge.exe'
} | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$edge) { throw 'A standard installed version of Microsoft Edge is required.' }
Write-Output "Edge $((Get-Item -LiteralPath $edge).VersionInfo.ProductVersion)"
$languages=if ($Language -eq 'both') { 'zh','en' } else { $Language }
foreach ($lang in $languages) {
    & $exe $edge "$PSScriptRoot\fixtures\lab.html" $lang $App.IsPresent $NoTranslation.IsPresent
    if ($LASTEXITCODE) { throw "Edge $lang ownership checks failed." }
}
