# Run -Inspect for metadata-only diagnostics, without a model or a window image.
[CmdletBinding(DefaultParameterSetName='Edge')]
param(
    [ValidateRange(1024,65535)][int]$Port=18335,
    [ValidateSet('both','zh','en')][string]$Language='both',
    [Parameter(ParameterSetName='Edge')][switch]$Inspect,
    [Parameter(ParameterSetName='Edge')][switch]$App,
    [Parameter(ParameterSetName='Edge')][switch]$SoftwareRendering,
    [Parameter(ParameterSetName='Canvas')][switch]$Canvas,
    [switch]$BuildOnly
)
$ErrorActionPreference='Stop'
if ($SoftwareRendering -and !$Inspect) { throw 'Use -Inspect to compare rendering metadata without image capture.' }
$root=Split-Path -Parent $PSScriptRoot
$out=Join-Path $root '.build\browser-grounding'
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs=@('WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech') |
    ForEach-Object { "/r:$fx\WPF\$_.dll" }
$sources=Get-ChildItem -LiteralPath "$root\src" -Recurse -Filter '*.cs' -File | ForEach-Object FullName
$exe=Join-Path $out 'BrowserGrounding.exe'
& "$fx\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /langversion:5 /main:AirPilot.BrowserGrounding @refs `
    /r:System.Xaml.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Drawing.dll `
    /r:System.Management.dll /r:System.Windows.Forms.dll "/win32manifest:$root\src\App.manifest" "/out:$exe" @sources "$PSScriptRoot\BrowserGrounding.cs"
if ($LASTEXITCODE) { throw 'Browser grounding build failed.' }
if ($BuildOnly) { return }
$edge=@("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$edge -and !$Canvas) { throw 'Microsoft Edge is required.' }
$languages=if ($Language -eq 'both') { 'zh','en' } else { $Language }
if (!$Canvas) { Write-Output "Edge $((Get-Item -LiteralPath $edge).VersionInfo.ProductVersion)" }
$failed=0
foreach ($lang in $languages) {
    if ($Canvas) { & $exe --fixture $lang $Port }
    else { & $exe $edge "$PSScriptRoot\fixtures\lab.html" $lang $Port $Inspect.IsPresent $App.IsPresent $SoftwareRendering.IsPresent }
    if ($LASTEXITCODE) { $failed++ }
}
if ($failed) { throw "$failed browser grounding tests did not pass." }
