param([switch]$Drive)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\native'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs = @('UIAutomationClient.dll','UIAutomationTypes.dll','WindowsBase.dll') |
    ForEach-Object { "/r:$fw\WPF\$_" }
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 /platform:x64 @refs /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$out\NativeSmoke.exe" "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\NativeSmoke.cs"
if ($LASTEXITCODE -ne 0) { throw 'Native tests failed to build.' }
$options = @('--run')
if ($Drive) { $options += '--drive' }
& "$out\NativeSmoke.exe" @options
if ($LASTEXITCODE -ne 0) { throw 'Native tests failed.' }
