# Questions 20 and 21 use real Edge plus a disposable multiline WinForms process.
# The editor is a controlled stand-in, not a test of the installed Notepad.
# -Spoken runs the original prompts. -Rephrased20 runs a separate spoken variant.
# -SpokenDrift changes the editor during #21 and requires refusal before approval.
# English speech uses the cached, verified Whisper assets on port 18239.
[CmdletBinding()]
param(
    [ValidateSet('both','zh','en')][string]$Language='both',
    [ValidateSet(20,21)][int[]]$Case=(20,21),
    [switch]$Spoken,
    [switch]$Sense,
    [switch]$EnglishOnly,
    [switch]$ClarifySpeech,
    [switch]$DirectionReply,
    [Alias('Rephrased')][switch]$Rephrased20,
    [switch]$SpokenDrift,
    [switch]$BuildOnly
)
$ErrorActionPreference='Stop'
if ($ClarifySpeech -and $DirectionReply) { throw 'Choose either manual selection or a spoken direction.' }
if ($ClarifySpeech -or $DirectionReply) {
    if ($Sense -or $Rephrased20 -or $SpokenDrift -or ($PSBoundParameters.ContainsKey('Case') -and
        ($Case.Count -ne 1 -or $Case[0] -ne 20))) { throw 'The guided speech trial uses English case 20 only.' }
    $EnglishOnly=$true
    $Case=@(20)
}
if ($Sense) { $Spoken=$true }
if ($EnglishOnly) {
    if ($Sense -or ($PSBoundParameters.ContainsKey('Language') -and $Language -ne 'en')) { throw 'Choose one speech profile.' }
    $Language='en'
    $Spoken=$true
}
if ($Rephrased20 -and $SpokenDrift) { throw 'Choose a single spoken variant.' }
if ($Rephrased20 -or $SpokenDrift) {
    $variant=if ($Rephrased20) { 20 } else { 21 }
    if ($PSBoundParameters.ContainsKey('Case') -and ($Case.Count -ne 1 -or $Case[0] -ne $variant)) {
        throw "This variant is limited to case $variant."
    }
    $Spoken=$true
    $Case=@($variant)
}
$base=Split-Path -Parent $PSScriptRoot
$out=Join-Path $base '.build\cross-app-tests'
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$out=(Resolve-Path -LiteralPath $out).Path
$refs=@('WindowsBase','PresentationFramework','PresentationCore','UIAutomationClient','UIAutomationTypes','System.Speech') |
    ForEach-Object { "/r:$fx\WPF\$_.dll" }
$sources=Get-ChildItem -LiteralPath "$base\src" -Recurse -Filter '*.cs' -File | ForEach-Object FullName
$exe=Join-Path $out 'CrossAppTests.exe'
& "$fx\csc.exe" /nologo /platform:x64 /target:exe /codepage:65001 /langversion:5 /main:AirPilot.CrossAppTests @refs `
    /r:System.Xaml.dll /r:System.IO.Compression.dll /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:System.Security.dll /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll "/win32manifest:$base\src\App.manifest" "/out:$exe" @sources `
    "$PSScriptRoot\CrossAppTests.cs" "$PSScriptRoot\InteractiveTests.cs" "$PSScriptRoot\SpokenDesktop.cs"
if ($LASTEXITCODE) { throw 'Cross-app tests failed to build.' }
if ($BuildOnly) { return }
$edge=@("${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe","$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe") |
    Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (!$edge) { throw 'Microsoft Edge is required.' }
$languages=if ($Language -eq 'both') { 'zh','en' } else { $Language }
$page=[Uri]::new((Resolve-Path -LiteralPath "$PSScriptRoot\fixtures\lab.html").Path).AbsoluteUri
Write-Output "Edge $((Get-Item -LiteralPath $edge).VersionInfo.ProductVersion), isolated WinForms editor"
$mode=if ($DirectionReply) { 'direction' } elseif ($ClarifySpeech) { 'guided' } elseif ($Rephrased20) { 'rephrased' } elseif ($SpokenDrift) { 'drift' } elseif ($Spoken) { 'spoken' } else { 'typed' }
$runCases={
    $failures=0
    foreach ($lang in $languages) {
        foreach ($id in $Case) {
            $key=[Guid]::NewGuid().ToString('N')
            $dir=New-Item -ItemType Directory -Path (Join-Path $out $key)
            $browser=$null
            $proxy=[Net.Sockets.Socket]::new([Net.Sockets.AddressFamily]::InterNetwork,[Net.Sockets.SocketType]::Stream,[Net.Sockets.ProtocolType]::Tcp)
            try {
                $proxy.ExclusiveAddressUse=$true
                $proxy.Bind([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
                $url="$page`?lang=$lang&id=A&run=$key"
                $launch=@("--user-data-dir=`"$($dir.FullName)`"",'--no-first-run','--no-default-browser-check','--disable-sync',
                    '--disable-background-mode','--disable-background-networking','--disable-component-update','--disable-extensions',
                    '--disable-default-apps','--disable-search-engine-choice-screen','--force-renderer-accessibility',
                    "--proxy-server=http://$($proxy.LocalEndPoint)",'--window-size=1240,800','--new-window',"`"$url`"")
                $browser=Start-Process -FilePath $edge -ArgumentList $launch -PassThru
                & $exe $lang $id $key $url $browser.Id $browser.StartTime.ToUniversalTime().Ticks $mode $Sense.IsPresent
                if ($LASTEXITCODE) { $failures++ }
            } finally {
                $proxy.Dispose()
                if ($browser) {
                    if (!$browser.HasExited) { [void]$browser.CloseMainWindow() }
                    if (!$browser.WaitForExit(5000)) { $browser.Kill(); $browser.WaitForExit() }
                    $browser.Dispose()
                }
                $profile=(Resolve-Path -LiteralPath $dir.FullName).Path
                if ((Split-Path -Parent $profile) -ne $out -or (Split-Path -Leaf $profile) -ne $key) {
                    throw 'Refusing to remove an unexpected profile path.'
                }
                for ($i=0; $i -lt 20 -and (Test-Path -LiteralPath $profile); $i++) {
                    try { Remove-Item -LiteralPath $profile -Recurse -Force }
                    catch { if ($i -eq 19) { throw }; Start-Sleep -Milliseconds 250 }
                }
            }
        }
    }
    if ($failures) { throw "$failures cross-app cases failed." }
}.GetNewClosure()
if ($Sense) {
    & "$base\tools\LocalSense.ps1" -Port 18239 -OnReady $runCases
} elseif ($Spoken -and $languages -contains 'en') {
    & "$base\tools\LocalSpeech.ps1" -EnglishOnly:$EnglishOnly -Port 18239 -OnReady $runCases
} else {
    & $runCases
}
