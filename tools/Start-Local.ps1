[CmdletBinding()]
param(
    [switch]$Vision,
    [switch]$SpeechOnly,
    [switch]$EnglishOnly,
    [switch]$Sense,
    [switch]$Bilingual,
    [switch]$Demo,
    [switch]$Test,
    [ValidateSet('zh','en')][string]$Language = 'zh'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$toolDir = $PSScriptRoot
$project = Split-Path -Parent $toolDir
$appPath = Join-Path $project 'out\AirPilot.exe'
$runSessionChecks = $Test.IsPresent
$useVision = $Vision.IsPresent
$skipPlanner = $SpeechOnly.IsPresent
if ($skipPlanner -and $useVision) { throw 'Choose either -SpeechOnly or -Vision.' }
$showNote = $Demo.IsPresent
$uiLanguage = $Language
if ($EnglishOnly) { $uiLanguage = 'en' }
$englishModel = $EnglishOnly.IsPresent
$senseModel = $Sense.IsPresent
$twoVoices = $Bilingual.IsPresent
if (([int]$englishModel + [int]$senseModel + [int]$twoVoices) -gt 1) { throw 'Choose only one speech profile.' }
if (!(Test-Path -LiteralPath $appPath)) { & "$project\build.ps1" }
if (!$Test -and (Get-Process -Name AirPilot -ErrorAction SilentlyContinue)) {
    throw 'Close the existing AirPilot window and exit its tray icon before starting a local session.'
}
$plannerScript = if ($Vision) { "$toolDir\LocalVision.ps1" } else { "$toolDir\LocalPlanner.ps1" }
$startSession = {
    if ($runSessionChecks) {
        $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
        & "$compiler\csc.exe" /nologo /platform:x64 /codepage:65001 /langversion:5 /r:"$compiler\WPF\System.Speech.dll" `
            /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$project\.build\LocalSpeech.exe" `
            "$project\src\Voice\*.cs" "$project\src\Contracts.cs" "$project\src\Local.cs" "$project\tests\LocalSpeech.cs"
        if ($LASTEXITCODE) { throw 'Could not compile the local speech test.' }
        $speechArgs = @('http://127.0.0.1:18237/v1/audio/transcriptions')
        if ($englishModel -or $twoVoices) { $speechArgs += '--english-only' }
        & "$project\.build\LocalSpeech.exe" @speechArgs
        if ($LASTEXITCODE) { throw 'Local speech check failed.' }
        if ($twoVoices) {
            & "$project\.build\LocalSpeech.exe" 'http://127.0.0.1:18244/v1/audio/transcriptions' --zh-only
            if ($LASTEXITCODE) { throw 'Local Chinese speech check failed.' }
        }
        if ($skipPlanner) { Write-Output 'PASS speech only, local rules without a planner.' }
        elseif ($useVision) { & "$project\tests\VisionPractice.ps1" }
        else { & "$project\tests\ModelPractice.ps1" -Port 18331 }
        return
    }
    $launchArgs = @('--offline',"--$uiLanguage")
    if ($showNote) { $launchArgs += '--demo' }
    if ($useVision) { $launchArgs += '--vision' }
    if ($skipPlanner) { $launchArgs += '--speech-only' }
    if ($senseModel) { $launchArgs += '--sense' }
    if ($twoVoices) { $launchArgs += '--bilingual' }
    Write-Host 'Local services ready. Exit AirPilot from its tray icon to stop the services.'
    $previousCalc = [Environment]::GetEnvironmentVariable('AIRPILOT_CALC_HOME','Process')
    try {
        [Environment]::SetEnvironmentVariable('AIRPILOT_CALC_HOME',$null,'Process')
        if (Test-Path -LiteralPath "$project\.build\calc\office\program\soffice.exe") {
            try { $env:AIRPILOT_CALC_HOME = Join-Path (& "$toolDir\Prepare-Calc.ps1") 'program' }
            catch { Write-Warning "Calc unavailable. $($_.Exception.Message)" }
        }
        $client = Start-Process -FilePath $appPath -ArgumentList $launchArgs -PassThru
    } finally { [Environment]::SetEnvironmentVariable('AIRPILOT_CALC_HOME',$previousCalc,'Process') }
    try {
        $client.WaitForExit()
        if ($client.ExitCode) { throw "AirPilot exited with code $($client.ExitCode)." }
    } finally { $client.Dispose() }
}
$startPlanner = {
    if ($skipPlanner) { & $startSession }
    else { & $plannerScript -OnReady $startSession }
}
if ($twoVoices) {
    & "$toolDir\LocalSpeech.ps1" -EnglishOnly -OnReady {
        & "$toolDir\LocalSense.ps1" -Port 18244 -OnReady $startPlanner
    }
}
elseif ($senseModel) { & "$toolDir\LocalSense.ps1" -Port 18237 -OnReady $startPlanner }
else { & "$toolDir\LocalSpeech.ps1" -EnglishOnly:$englishModel -OnReady $startPlanner }
