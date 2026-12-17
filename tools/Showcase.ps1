param([switch]$Walkthrough)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $refs = 'WindowsBase','PresentationCore','PresentationFramework','UIAutomationTypes' | ForEach-Object { "/r:$fx\WPF\$_.dll" }
    & "$fx\csc.exe" /nologo /platform:x64 /codepage:65001 @refs /r:System.Xaml.dll /out:.build\Showcase.exe src\Ui.cs tools\Showcase.cs
    if ($LASTEXITCODE) { throw 'Build the showcase renderer first' }
    if ($Walkthrough) { & .\.build\Showcase.exe --walkthrough }
    else { & .\.build\Showcase.exe }
    if ($LASTEXITCODE) { throw 'Capture the desktop tests in both languages before rendering' }
} finally { Pop-Location }
