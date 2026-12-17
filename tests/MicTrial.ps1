# The default invocation is informational. Only -Manual may present a record button.
[CmdletBinding(DefaultParameterSetName='Help')]
param(
    [Parameter(ParameterSetName='Build',Mandatory=$true)][switch]$BuildOnly,
    [Parameter(ParameterSetName='Check',Mandatory=$true)][switch]$SelfTest,
    [Parameter(ParameterSetName='Synthetic',Mandatory=$true)][switch]$Synthetic,
    [Parameter(ParameterSetName='Record')][switch]$Manual,
    [Parameter(ParameterSetName='Record')][ValidateSet('zh','en','both')][string]$Language='both',
    [Parameter(ParameterSetName='Record')][ValidateSet('Hold','Continuous','Both')][string]$Mode='Hold'
)
$ErrorActionPreference='Stop'
if (!$BuildOnly -and !$SelfTest -and !$Manual -and !$Synthetic) {
    Write-Output @'
No recording or services started. Use -BuildOnly or -SelfTest for offline checks.
Use -Synthetic to check both modes with cached speech services and in-memory audio.
Close other speech services first. The trial starts verified, cached services for this session.
  .\tests\MicTrial.ps1 -Manual -Language both -Mode Hold
  .\tests\MicTrial.ps1 -Manual -Language both -Mode Continuous
Each selected language and mode has 20 prompts. The operator starts each prompt.
Close the trial to stop those services and see counts in this console.
'@
    return
}
$root=Split-Path -Parent $PSScriptRoot
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out=Join-Path $root '.build\voice'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$exe=Join-Path $out 'MicTrial.exe'
& "$fx\csc.exe" /nologo /platform:x64 /codepage:65001 /langversion:5 /main:MicTrial "/out:$exe" `
    "/r:$fx\WPF\System.Speech.dll" /r:System.Net.Http.dll /r:System.Web.Extensions.dll `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll "$root\src\Voice\*.cs" "$root\src\Contracts.cs" `
    "$root\src\Local.cs" "$PSScriptRoot\LocalSpeech.cs" "$PSScriptRoot\MicTrial.cs"
if ($LASTEXITCODE) { throw 'MicTrial build failed.' }
if ($BuildOnly) { return }
if ($SelfTest) {
    & $exe --self-test
    if ($LASTEXITCODE) { throw 'MicTrial self-test failed.' }
    return
}
[string[]]$trialArgs=if($Synthetic) { @('--synthetic') }
    elseif($Manual) { @('--manual',$Language.ToLowerInvariant(),$Mode.ToLowerInvariant()) }
    else { throw 'Choose a trial mode.' }
$runTrial={
    & $exe @trialArgs
    if ($LASTEXITCODE) { throw 'MicTrial failed.' }
}.GetNewClosure()
# Use the same checksum and listener-ownership checks as the local launcher.
$start=$runTrial
if($Synthetic -or $Language -ne 'en' -or $Mode -ne 'Hold') {
    $start={ & "$root\tools\LocalSense.ps1" -Port 18244 -OnReady $runTrial }.GetNewClosure()
}
if($Synthetic -or $Language -ne 'zh') {
    & "$root\tools\LocalSpeech.ps1" -EnglishOnly -OnReady $start
} else { & $start }
