<#
.SYNOPSIS
Checks the pinned CPU planner offline. See docs/models.md for the two required downloads.
.EXAMPLE
.\tools\LocalPlanner.ps1
.EXAMPLE
.\tools\LocalPlanner.ps1 -Practice
.EXAMPLE
.\tools\LocalPlanner.ps1 -Serve -Port 18331 -Threads 4
#>
[CmdletBinding(DefaultParameterSetName='Test')]
param(
    [Parameter(ParameterSetName='Test')][switch]$Practice,
    [Parameter(ParameterSetName='Callback', Mandatory=$true)][scriptblock]$OnReady,
    [Parameter(ParameterSetName='Serve', Mandatory=$true)][switch]$Serve,
    [ValidateRange(1024,65535)][int]$Port = 18331,
    [ValidateRange(1,64)][int]$Threads = [Math]::Max(1, [Math]::Min(4, [Environment]::ProcessorCount - 1))
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lab = Join-Path $root '.build\model-lab'
$zip = 'llama-b13368-bin-win-cpu-x64.zip'
$model = 'qwen2.5-0.5b-instruct-q4_0.gguf'

if ($Practice -and !(Test-Path -LiteralPath "$root\out\AirPilot.exe")) { throw 'Run .\build.ps1 first.' }
$hashes = @{
    $zip = '6ddc1b22f4d41c191097cb1474e6ccc64d76f006c2b178cb04c61e64cddc103f'
    $model = '7671c0c304e6ce5a7fc577bcb12aba01e2c155cc2efd29b2213c95b18edaf6ed'
}
if (!$Serve -and !$OnReady) {
    $OnReady = {
        & "$root\tests\ModelTests.ps1" -LocalInference -Port $Port
        if ($Practice) { & "$root\tests\ModelPractice.ps1" -Port $Port }
    }
}
& "$PSScriptRoot\LocalServer.ps1" -Lab $lab -Archive $zip -Hashes $hashes -Port $Port `
    -Alias 'airpilot-test' -Model $model -Threads $Threads -OnReady $OnReady
