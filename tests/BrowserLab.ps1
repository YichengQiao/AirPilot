# Each case gets an isolated WPF session. Panel-only settings cases don't need Edge.
[CmdletBinding()]
param(
    [ValidateSet('both','zh','en')][string]$Language='both',
    [ValidateScript({($_ -ge 1 -and $_ -le 10) -or $_ -in 15,16,18,27,28,29,30})][int[]]$Case=((1..10)+15+16+18),
    [ValidateScript({($_ -ge 501 -and $_ -le 524) -or ($_ -ge 527 -and $_ -le 531) -or ($_ -ge 533 -and $_ -le 543) -or $_ -in 546,547 -or ($_ -ge 549 -and $_ -le 559) -or ($_ -ge 562 -and $_ -le 568) -or $_ -eq 571})][int[]]$GuideCase,
    [ValidateRange(601,613)][int[]]$PictureCase,
    [ValidateRange(701,743)][int[]]$DictationCase,
    [ValidateScript({($_ -ge 801 -and $_ -le 848) -or $_ -eq 850 -or $_ -eq 851})][int[]]$VoiceScrollCase,
    [ValidateRange(901,915)][int[]]$TrailCase,
    [ValidateRange(1001,1008)][int[]]$DisplayCase,
    [ValidateRange(1101,1115)][int[]]$RevisionCase,
    [ValidateRange(1201,1215)][int[]]$HandoffCase,
    [ValidateScript({($_ -ge 1301 -and $_ -le 1399) -or ($_ -ge 1501 -and $_ -le 1599) -or ($_ -ge 1801 -and $_ -le 1825) -or ($_ -ge 1841 -and $_ -le 1850) -or ($_ -ge 1901 -and $_ -le 1912)})][int[]]$SwitchCase,
    [ValidateRange(1401,1440)][int[]]$VoiceToggleCase,
    [ValidateRange(1601,1613)][int[]]$PlannerCase,
    [ValidateRange(1701,1704)][int[]]$PointerCase,
    [ValidateRange(1705,1711)][int[]]$PointerDriveCase,
    [ValidateScript({ ($_ -ge 1826 -and $_ -le 1838) -or $_ -in @(
        2011,2012,2013,2014,2026,2111,2113,2126,2213,2313,2525,2526,2532,2544,2545,2548,2560,2561,2569,2570
        2701,2703,2707,2709,2713,2720,2721,2723,2724,2730,2732
        2803,2820,2832,2835,2836,2840,2841,2842,2843,2849
        2739,3109,3333,3362,3368,3573,3807,3808,3841,3842,3843,3901,3908,3909
        3403,3410,3411,3414,3417,3418,3425,3426,3430,3431,3435,3436
    ) })][int[]]$OfflineSpeechCase,
    [switch]$HandoffAudioOnly,
    [switch]$PrivateDesktop,
    [ValidateSet('auto','primary','secondary')][string]$LabMonitor='auto',
    [switch]$ScrollSafetyOnly,
    [switch]$ChoiceSafetyOnly,
    [switch]$ChoiceReplyOnly,
    [switch]$SpokenChoiceOnly,
    [switch]$ListMutationOnly,
    [switch]$SpokenWatchOnly,
    [switch]$ListeningOnly,
    [switch]$SteeringOnly,
    [switch]$SpokenSteeringOnly,
    [switch]$WatchCopyOnly,
    [switch]$WatchTypingOnly,
    [switch]$SpokenWatchCopyOnly,
    [switch]$RestartStressOnly,
    [ValidateSet(24,25)][int[]]$TakeoverCase,
    [switch]$ManualTakeover,
    [switch]$AttendedDrive,
    [ValidateRange(324,337)][int[]]$DriveSignalCase,
    [switch]$Sense,
    [switch]$Bilingual,
    [ValidateSet('Quiet','Hiss','Hum')][string]$VoiceNoise,
    [ValidateSet(22,23)][int[]]$SheetCase,
    [ValidateSet(11,12,13,14,26)][int[]]$SpokenCase,
    [switch]$PictureOnly,
    [switch]$PictureSafetyOnly,
    [ValidateRange(1024,65535)][int]$VisionPort=18335,
    [switch]$BuildOnly
)
$ErrorActionPreference='Stop'
if ($PSBoundParameters.ContainsKey('PointerCase') -and (!$PrivateDesktop -or !$PointerCase)) {
    throw 'Pointer settings cases require -PrivateDesktop and one or more case numbers.'
}
if ($PSBoundParameters.ContainsKey('PointerDriveCase') -and (!$PrivateDesktop -or !$PointerDriveCase)) {
    throw 'Simulated pointer input requires -PrivateDesktop and one or more case numbers.'
}
if (($PointerCase -contains 1704 -or $PointerDriveCase -contains 1709) -and !$Bilingual) {
    throw 'Spoken pointer interruption requires -Bilingual.'
}
if ($PSBoundParameters.ContainsKey('PlannerCase') -and (!$PrivateDesktop -or !$PlannerCase)) {
    throw 'Planner consent cases require -PrivateDesktop and one or more case numbers.'
}
if (($PlannerCase -contains 1608 -or $PlannerCase -contains 1613) -and !$Bilingual) {
    throw 'Spoken model consent uses both local recognizers. Specify -Bilingual.'
}
if ($PSBoundParameters.ContainsKey('VoiceToggleCase') -and (!$PrivateDesktop -or !$VoiceToggleCase)) {
    throw 'Voice toggle cases require -PrivateDesktop and one or more case numbers.'
}
if (!$Bilingual -and ($VoiceToggleCase | Where-Object { $_ -in 1402,1410,1411,1417,1418,1422,1423,1425,1426,1427,1430,1431,1435,1436,1437 })) {
    throw 'Spoken checkbox cases 1402, 1410, 1411, 1417, 1418, 1422, 1423, 1425, 1426, 1427, 1430, 1431, 1435, 1436 and 1437 require -Bilingual with both local recognizers running.'
}
if ($PSBoundParameters.ContainsKey('SwitchCase') -and (!$PrivateDesktop -or !$SwitchCase)) {
    throw 'Window switch cases require -PrivateDesktop and one or more case numbers.'
}
$spokenSwitch=1301,1312,1321,1333,1346,1360,1362,1386,1398,1518,1529,1539,1548,1549,1550,1557,1558,1573,1578,1581,1582,1590,1592,1801,1802,1807,1808,1811,1812,1813,1814,1815,1816,1901,1908
if (($SwitchCase | Where-Object { $_ -in $spokenSwitch }) -and !$Bilingual) {
    throw 'Spoken window switching, copying, checkbox and listening commands require -Bilingual with both local recognizers running.'
}
if ($PSBoundParameters.ContainsKey('VoiceNoise')) {
    $nativeCommands=@(1831..1838)+@(3109,3333,3362,3573,3807,3808,3841,3842,3843,3901,3908,3909)
    $nativeNoise=$OfflineSpeechCase -and !$Sense -and !$Bilingual -and
        !($OfflineSpeechCase | Where-Object { $_ -notin $nativeCommands })
    $switchNoise=$Bilingual -and $SwitchCase -and !($SwitchCase | Where-Object { $_ -notin $spokenSwitch })
    if (!$PrivateDesktop -or !($switchNoise -or $nativeNoise)) {
        throw 'Voice noise requires private synthesized bilingual switch commands or offline command cases.'
    }
}
if (!$PrivateDesktop -and ($GuideCase -ge 516)) {
    throw 'Guide cases from 516 onward require -PrivateDesktop.'
}
if (!$PrivateDesktop -and ($VoiceScrollCase -ge 817)) {
    throw 'Voice scroll cases from 817 onward require -PrivateDesktop.'
}
if (!$PrivateDesktop -and ($DictationCase -ge 719)) {
    throw 'Dictation cases 719 through 743 require -PrivateDesktop.'
}
if (!$Bilingual -and ($DictationCase | Where-Object { $_ -in 720,721,723,724,730 -or ($_ -ge 732 -and $_ -le 740) })) {
    throw 'Dictation cases 720, 721, 723, 724, 730 and 732 through 740 require -Bilingual with both local recognizers running.'
}
if ($PSBoundParameters.ContainsKey('OfflineSpeechCase') -and (!$PrivateDesktop -or !$OfflineSpeechCase -or $Sense -or $Bilingual)) {
    throw 'Offline speech cases require a private desktop without external speech services.'
}
if (($OfflineSpeechCase -contains 3909) -and $Language -ne 'en') {
    throw 'Paired copy recovery case 3909 requires -Language en.'
}
if (($OfflineSpeechCase -contains 2113 -or $OfflineSpeechCase -contains 2213 -or $OfflineSpeechCase -contains 2313) -and $Language -ne 'en') {
    throw 'Offline transcript alternative cases 2113, 2213 and 2313 require -Language en.'
}
$panelOnly=($OfflineSpeechCase -and !($OfflineSpeechCase -ge 1831)) -or $PointerCase -or ($PointerDriveCase -and $PointerDriveCase -notcontains 1711) -or
    ($DisplayCase -and $DisplayCase.Count -eq 1 -and $DisplayCase[0] -in 1007,1008)
if (($DisplayCase -contains 1008) -and !$PrivateDesktop) {
    throw 'The primary display panel check requires -PrivateDesktop.'
}
if ($PrivateDesktop) {
    # Resolve conflicting selectors before any optional fixture preparation.
    $selectors=@($PSBoundParameters.Keys | Where-Object { $_ -ne 'BuildOnly' -and $_ -match '(Case|Only)$' })
    if ($ManualTakeover -or $AttendedDrive -or $selectors.Count -ne 1 -or
        $selectors[0] -notin 'GuideCase','DictationCase','HandoffCase','RevisionCase','SwitchCase','VoiceScrollCase','VoiceToggleCase','PlannerCase','PointerCase','PointerDriveCase','DisplayCase','OfflineSpeechCase' -or
        !($OfflineSpeechCase -or $GuideCase -or $DictationCase -or $HandoffCase -or $RevisionCase -or $SwitchCase -or $VoiceScrollCase -or $VoiceToggleCase -or $PlannerCase -or $PointerDriveCase -or $panelOnly)) {
        throw 'Choose one private case group, including pointer settings, or display panel case 1007 or 1008.'
    }
    if (!$Bilingual -and ($VoiceScrollCase | Where-Object { $_ -in 802,817,820,831,832,834,835,836,840,841,842 })) {
        throw 'Spoken scrolling requires -Bilingual with both local recognizers running.'
    }
}
if ($Sense -and $Bilingual) { throw 'Choose one speech profile.' }
if ($HandoffCase -and ($ManualTakeover -or $AttendedDrive -or $DriveSignalCase -or $TakeoverCase -or $SheetCase -or $DisplayCase -or $RevisionCase)) {
    throw 'Spoken handoff checks require their own isolated Edge run.'
}
if (!$BuildOnly -and !$Bilingual -and ($HandoffCase -contains 1211)) {
    throw 'The two-phrase audio check needs -Bilingual and both local recognizers.'
}
if ($RevisionCase -and ($ManualTakeover -or $AttendedDrive -or $DriveSignalCase -or $TakeoverCase -or $SheetCase -or $DisplayCase)) {
    throw 'Revision checks require their own isolated Edge run.'
}
if (!$BuildOnly -and !$Bilingual -and ($RevisionCase -contains 1109)) {
    throw 'Spoken revision requires -Bilingual with both local recognizers running.'
}
if ($DisplayCase -and ($ManualTakeover -or $AttendedDrive -or $DriveSignalCase -or $TakeoverCase -or $SheetCase)) {
    throw 'Display checks require their own isolated Edge run.'
}
if (!$BuildOnly -and !$Bilingual -and ($DisplayCase -contains 1005 -or $DisplayCase -contains 1006)) {
    throw 'Spoken display cases require -Bilingual with both local recognizers running.'
}
if ($ManualTakeover -and !$TakeoverCase) { throw 'Choose a -TakeoverCase for the manual test.' }
if (($GuideCase -or $PictureCase -or $DictationCase -or $VoiceScrollCase -or $TrailCase) -and ($AttendedDrive -or $DriveSignalCase -or $ManualTakeover -or $TakeoverCase)) {
    throw 'Guide checks require a separate run.'
}
if ($AttendedDrive -and ($ManualTakeover -or $DriveSignalCase -or $TakeoverCase.Count -ne 1 -or $Language -eq 'both')) {
    throw 'Attended Drive requires one language and one -TakeoverCase 24 or 25 on a dedicated desktop.'
}
if ($DriveSignalCase -and ($ManualTakeover -or $TakeoverCase)) { throw 'Do not mix Drive simulation and takeover tests.' }
$base=Split-Path -Parent $PSScriptRoot
$out=Join-Path $base '.build\browser-lab'
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs=@('WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech') |
    ForEach-Object { "/r:$fx\WPF\$_.dll" }
$sources=Get-ChildItem -LiteralPath "$base\src" -Recurse -Filter '*.cs' -File | ForEach-Object FullName
$exe=Join-Path $out 'BrowserLab.exe'
if ($VoiceNoise) { $exe=Join-Path $out 'BrowserLabNoise.exe' }
if ($DriveSignalCase) { $exe=Join-Path $out 'DriveLab.exe' }
if ($PointerDriveCase) { $exe=Join-Path $out 'PointerDriveLab.exe' }
# Calc may expand dictionary help files beyond MAX_PATH. The framework reads
# these switches before Main. Never change the machine-wide long path policy.
'<configuration><runtime><AppContextSwitchOverrides value="Switch.System.IO.UseLegacyPathHandling=false;Switch.System.IO.BlockLongPaths=false" /></runtime></configuration>' |
    Set-Content -LiteralPath "$exe.config" -Encoding Ascii
$worker=Join-Path $out 'WorkerTest.py'
$labSources=@("/resource:$worker,AirPilot.CalcWorker","$PSScriptRoot\SheetLab.cs","$PSScriptRoot\SheetBrowser.cs","$PSScriptRoot\BrowserSafety.cs")
if ($VoiceNoise) {
    $labSources+=@("/define:AIRPILOT_LAB_NOISE,AIRPILOT_NOISE_$($VoiceNoise.ToUpperInvariant())","$PSScriptRoot\SpeechBackground.cs")
}
$labSources+="$PSScriptRoot\TakeoverLab.cs"
$labSources+="$PSScriptRoot\AttendedDrive.cs"
if ($DriveSignalCase) { $labSources+=@('/define:AIRPILOT_DRIVE_LAB',"$PSScriptRoot\DriveLab.cs") }
if ($PointerDriveCase) { $labSources+=@('/define:AIRPILOT_DRIVE_LAB,AIRPILOT_POINTER_LAB',"$PSScriptRoot\PointerDriveLab.cs") }
$labSources+="$PSScriptRoot\ListeningLab.cs"
$labSources+="$PSScriptRoot\SteeringLab.cs"
$labSources+="$PSScriptRoot\RevisionLab.cs"
$labSources+="$PSScriptRoot\CountdownLab.cs"
$labSources+="$PSScriptRoot\SpokenRevisionLab.cs"
$labSources+="$PSScriptRoot\SpokenHandoffLab.cs"
$labSources+="$PSScriptRoot\HandoffLab.cs"
$labSources+="$PSScriptRoot\WindowSwitchLab.cs"
$labSources+="$PSScriptRoot\PairedCopyLab.cs"
$labSources+="$PSScriptRoot\SpokenWindowSwitchLab.cs"
$labSources+="$PSScriptRoot\PairedCommandLab.cs"
$labSources+="$PSScriptRoot\PairedPageLab.cs"
$labSources+="$PSScriptRoot\OfflineSetupLab.cs"
$labSources+="$PSScriptRoot\OfflineCommandLab.cs"
$labSources+="$PSScriptRoot\SpokenWindowCopyLab.cs"
$labSources+="$PSScriptRoot\CopyRevisionLab.cs"
$labSources+="$PSScriptRoot\ChoiceLab.cs"
$labSources+="$PSScriptRoot\RevealFieldLab.cs"
$labSources+="$PSScriptRoot\RevealFieldVoiceLab.cs"
$labSources+="$PSScriptRoot\DeliveryPracticeLab.cs"
$labSources+="$PSScriptRoot\GroupFieldLab.cs"
$labSources+="$PSScriptRoot\GroupFieldVoiceLab.cs"
$labSources+="$PSScriptRoot\ChoiceVisibilityLab.cs"
$labSources+="$PSScriptRoot\ChoiceVoiceLab.cs"
$labSources+="$PSScriptRoot\ChoiceBoundaryLab.cs"
$labSources+="$PSScriptRoot\GuideLab.cs"
$labSources+="$PSScriptRoot\TrailLab.cs"
$labSources+="$PSScriptRoot\LabReadiness.cs"
$labSources+="$PSScriptRoot\DisplayLab.cs"
$labSources+="$PSScriptRoot\LivePictureLab.cs"
$labSources+="$PSScriptRoot\DictationLab.cs"
$labSources+="$PSScriptRoot\PairedGuardLab.cs"
$labSources+="$PSScriptRoot\SpokenPairStopLab.cs"
$labSources+="$PSScriptRoot\FixtureDesktop.cs"
$labSources+="$PSScriptRoot\VoiceScrollLab.cs"
$labSources+="$PSScriptRoot\VoiceToggleLab.cs"
$labSources+="$PSScriptRoot\CheckboxStateLab.cs"
$labSources+="$PSScriptRoot\ListeningControlLab.cs"
$labSources+="$PSScriptRoot\FieldEditLab.cs"
$labSources+="$PSScriptRoot\SpokenValueLab.cs"
$labSources+="$PSScriptRoot\ValueEditLab.cs"
$labSources+="$PSScriptRoot\HintRefreshLab.cs"
$labSources+="$PSScriptRoot\PreviewReviewLab.cs"
$labSources+="$PSScriptRoot\PreviewCheckboxLab.cs"
$labSources+="$PSScriptRoot\PreviewRevisionLab.cs"
$labSources+="$PSScriptRoot\LiveCaptionLab.cs"
$labSources+="$PSScriptRoot\SpokenCaptionLab.cs"
$labSources+="$PSScriptRoot\TranscriptEditLab.cs"
$labSources+="$PSScriptRoot\FieldChangeLab.cs"
$labSources+="$PSScriptRoot\PairedFieldChangeLab.cs"
$labSources+="$PSScriptRoot\QuickAudioLab.cs"
$labSources+="$PSScriptRoot\QuickCorrectionLab.cs"
$labSources+="$PSScriptRoot\QuickRetirementLab.cs"
$labSources+="$PSScriptRoot\PairedSpokenChangeLab.cs"
$labSources+="$PSScriptRoot\ScrollTraceLab.cs"
$labSources+="$PSScriptRoot\WatchLab.cs"
$labSources+="$PSScriptRoot\InstructionSettingsLab.cs"
$labSources+="$PSScriptRoot\InstructionReviewLab.cs"
$labSources+="$PSScriptRoot\PointerSettingsLab.cs"
$labSources+="$PSScriptRoot\PointerAuthorityLab.cs"
$code=[IO.File]::ReadAllText("$base\src\CalcWorker.py")+[Environment]::NewLine+[IO.File]::ReadAllText("$PSScriptRoot\CalcFixture.py")
[IO.File]::WriteAllText($worker,$code,[Text.UTF8Encoding]::new($false))
& "$fx\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /langversion:5 /main:AirPilot.BrowserLab @refs `
    /r:System.Xaml.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll "/win32manifest:$base\src\App.manifest" "/out:$exe" @sources "$PSScriptRoot\BrowserLab.cs" `
    "$PSScriptRoot\InteractiveTests.cs" "$PSScriptRoot\SpokenDesktop.cs" "$PSScriptRoot\PictureLab.cs" "$PSScriptRoot\SpokenLab.cs" @labSources
if ($LASTEXITCODE) { throw 'Browser lab failed to build.' }
if ($BuildOnly) { return }
if ($HandoffAudioOnly) {
    if (!$Bilingual -or $HandoffCase -or $RevisionCase -or $ManualTakeover -or $AttendedDrive) {
        throw 'Use -HandoffAudioOnly with -Bilingual as a separate check.'
    }
    $failed=0
    foreach ($lang in 'zh','en') {
        if ($Language -ne 'both' -and $Language -ne $lang) { continue }
        & $exe --handoff-audio $lang
        if ($LASTEXITCODE) { $failed++ }
    }
    if ($failed) { throw "$failed audio-only checks failed." }
    return
}
$edge=@("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$edge) {
    if (($SheetCase -and $SheetCase -notcontains 23) -or $panelOnly) { $edge='unused' }
    else { throw 'Microsoft Edge is required.' }
}
$languages=if ($Language -eq 'both') { 'zh','en' } else { $Language.ToLowerInvariant() }
$log=Join-Path $out ('results-'+[guid]::NewGuid().ToString('N')+'.tsv')
"language`tcase`tstatus`tfirst_review_ms`tresult_ms`tapproved`tcancelled`tevents`tfirst_marker_ms" | Set-Content -LiteralPath $log -Encoding UTF8
if ($panelOnly) { $edge='unused'; Write-Output "Panel - $log" }
elseif ($edge -eq 'unused') { Write-Output "Calc - $log" }
else { Write-Output "Edge $((Get-Item -LiteralPath $edge).VersionInfo.ProductVersion) - $log" }
$failed=0
$ids=if ($TrailCase) { $TrailCase } elseif ($VoiceScrollCase) { $VoiceScrollCase } elseif ($DictationCase) { $DictationCase } elseif ($PictureCase) { $PictureCase } elseif ($GuideCase) { $GuideCase } elseif ($DriveSignalCase) { $DriveSignalCase } elseif ($TakeoverCase) { $TakeoverCase } elseif ($SheetCase) { $SheetCase } elseif ($ScrollSafetyOnly) { 0 } elseif ($ChoiceSafetyOnly) { 109 } elseif ($ListMutationOnly) { 118..120 }
    elseif($ChoiceReplyOnly) { 209,210 } elseif($SpokenChoiceOnly) { 309,409 }
    elseif($WatchTypingOnly) { 318,319 } elseif($WatchCopyOnly) { 316,317 } elseif($SpokenWatchCopyOnly) { 416 }
    elseif($SpokenSteeringOnly) { 415 } elseif($SteeringOnly) { 215 } elseif($ListeningOnly) { 216 } elseif($SpokenWatchOnly) { 116 } elseif($RestartStressOnly) { 126 } elseif($SpokenCase) { $SpokenCase }
    elseif($PictureOnly) { 117 } elseif($PictureSafetyOnly) { 217 } else { $Case }
if ($DisplayCase) { $ids=$DisplayCase }
if ($RevisionCase) { $ids=$RevisionCase }
if ($HandoffCase) { $ids=$HandoffCase }
if ($SwitchCase) { $ids=$SwitchCase }
if ($VoiceToggleCase) { $ids=$VoiceToggleCase }
if ($PlannerCase) { $ids=$PlannerCase }
if ($PointerCase) { $ids=$PointerCase }
if ($PointerDriveCase) { $ids=$PointerDriveCase }
if ($OfflineSpeechCase) { $ids=$OfflineSpeechCase }
$savedHome=$env:AIRPILOT_CALC_HOME
try {
    if ($SheetCase) { $env:AIRPILOT_CALC_HOME=Join-Path (& "$base\tools\Prepare-Calc.ps1") 'program' }
    foreach ($lang in $languages) {
        foreach ($id in $ids) {
            $extra=@()
            if ($PrivateDesktop) { $extra+='--private' }
            $browser=if (($id -ge 1705 -and $id -le 1710) -or ($id -ge 1826 -and $id -le 1830)) { 'unused' } else { $edge }
            & $exe $browser "$PSScriptRoot\fixtures\lab.html" $lang $id $log $VisionPort $Sense.IsPresent $Bilingual.IsPresent $ManualTakeover.IsPresent $AttendedDrive.IsPresent $LabMonitor @extra
            if ($LASTEXITCODE) { $failed++ }
        }
    }
} finally { [Environment]::SetEnvironmentVariable('AIRPILOT_CALC_HOME',$savedHome,'Process') }
if ($failed) { throw "$failed browser lab cases failed. See $log" }
