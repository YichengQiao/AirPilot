# Optional CPU trial or -Gpu comparison. Both use local pinned files and text only.
# Keep each run, including failed proposals, in its own output directory.
param([switch]$Gpu)
$ErrorActionPreference='Stop'
$trialRoot=Split-Path -Parent $PSScriptRoot
$trialDir=Join-Path $trialRoot ('.build\planner-preference-trial\'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $trialDir -Force | Out-Null
$trialExe=Join-Path $trialDir 'PlannerPreferenceTrial.exe'
$trialSources=(Get-ChildItem -LiteralPath "$trialRoot\src\Models" -Filter '*.cs' -File).FullName
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /platform:x64 /warnaserror+ /codepage:65001 /langversion:5 `
    "/out:$trialExe" /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll `
    "$trialRoot\src\Contracts.cs" @trialSources "$PSScriptRoot\PlannerPreferenceTrial.cs"
if($LASTEXITCODE) { throw 'Planner preference trial build failed.' }
$trialOptions=@()
if($Gpu) { $trialOptions+='--gpu' }
$runTrial={
    & $trialExe @trialOptions
    if($LASTEXITCODE) { throw "Planner preference trial failed. See $trialDir\results.jsonl" }
}
if($Gpu) {
    & "$trialRoot\tools\LocalVision.ps1" -Port 18342 -Threads 4 -Device Auto -TextTrial -OnReady $runTrial
} else {
    & "$trialRoot\tools\LocalPlanner.ps1" -Port 18341 -Threads 4 -OnReady $runTrial
}
