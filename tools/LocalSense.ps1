<#
.SYNOPSIS
Runs a verified local SenseVoiceSmall int8 service for AirPilot. Windows x64, CPython 3.13 and uv.
.PARAMETER SystemScheduling
Keep Windows CPU scheduling unchanged even on supported hybrid processors.
.EXAMPLE
.\tools\LocalSense.ps1 -Download -Test
.EXAMPLE
.\tools\LocalSense.ps1 -Serve
.EXAMPLE
.\tools\LocalSense.ps1 -OnReady { & .\out\AirPilot.exe }
#>
[CmdletBinding(DefaultParameterSetName='Test')]
param(
    [switch]$Download,
    [switch]$UseHfMirror,
    [Parameter(ParameterSetName='Test')][switch]$Test,
    [Parameter(ParameterSetName='Benchmark',Mandatory=$true)][switch]$Benchmark,
    [Parameter(ParameterSetName='Serve',Mandatory=$true)][switch]$Serve,
    [Parameter(ParameterSetName='OnReady',Mandatory=$true)][scriptblock]$OnReady,
    [ValidateRange(1024,65535)][int]$Port=18244,
    [ValidateRange(1,32)][int]$Threads=[Math]::Max(1,[Math]::Min(4,[int]([Environment]::ProcessorCount/2))),
    [switch]$NoItn,
    [switch]$SystemScheduling
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root=Split-Path -Parent $PSScriptRoot
$cache=Join-Path $root '.build\sense'
if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $Port) {
    throw "Port $Port is busy. Choose a different -Port."
}
$uv=(Get-Command uv.exe -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
New-Item -ItemType Directory -Force -Path $cache | Out-Null
$cache=(Resolve-Path -LiteralPath $cache).Path

function Get-SenseAsset([string]$Name,[string]$Url,[string]$Hash) {
    $path=Join-Path $cache $Name
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        if (!$Download) { throw "Missing $Name. Run tools\LocalSense.ps1 -Download -Test first." }
        $part=$path+'.'+[guid]::NewGuid().ToString('N')+'.part'
        try {
            Write-Host "Downloading $Name"
            Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $part -TimeoutSec 360
            if ((Get-FileHash -LiteralPath $part -Algorithm SHA256).Hash -ne $Hash) { throw "SHA256 mismatch for $Name" }
            Move-Item -LiteralPath $part -Destination $path
        } finally {
            if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force }
        }
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Hash) {
        throw "SHA256 mismatch for $Name. Check the cached file before retrying."
    }
}

# Upstream model license and conversion metadata are separate from the runtime.
# https://k2-fsa.github.io/sherpa/onnx/sense-voice/pretrained.html
# https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE
$modelHost=if ($UseHfMirror) { 'hf-mirror.com' } else { 'huggingface.co' }
$revision='2365baeacb507f821a0c8120fcee3d484dba7a07'
$hf="https://$modelHost/csukuangfj/sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/resolve/$revision"
Get-SenseAsset 'LICENSE' "$hf/LICENSE" '221c6df10b0931a5629adad671ea48fb7747e034c414b6d2bfa275bc3dd4ea17'
Get-SenseAsset 'tokens.txt' "$hf/tokens.txt" 'f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb731a31429a1dc'
Get-SenseAsset 'model.int8.onnx' "$hf/model.int8.onnx" 'c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51'
# Wheel names, URLs and hashes from PyPI's versioned JSON metadata.
$packages=@(
    @('sherpa_onnx-2.0.4-cp313-cp313-win_amd64.whl',
      '2a/75/c07ceae87b318f2dd462fb43914a4311ec2b050897a3708b603a390b724e',
      'b2ebde323122c5fc999fc12c86c928366345821b919055b6b46e5d172fea17c8'),
    @('sherpa_onnx_core-2.0.4-py3-none-win_amd64.whl',
      '17/1c/c257f40d17c228c627961f7d65fbb2aa4397c7393cb6779b99eeb32f9947',
      'c4ae7a06bedc35b52f1278c2dbddd5d33758ae0573a11357bcf87577c8502574'),
    @('numpy-2.2.6-cp313-cp313-win_amd64.whl',
      'cb/3b/d58c12eafcb298d4e6d0d40216866ab15f59e55d148a5658bb3132311fcf',
      'b0544343a702fa80c95ad5d3d608ea3599dd54d4632df855e4c8d24eb6ecfa1c')
)
$wheels=@()
foreach ($package in $packages) {
    Get-SenseAsset $package[0] "https://files.pythonhosted.org/packages/$($package[1])/$($package[0])" $package[2]
    $wheels+=Join-Path $cache $package[0]
}

$run=Join-Path $cache ('run-'+[guid]::NewGuid().ToString('N'))
$server=$null
try {
    New-Item -ItemType Directory -Path $run | Out-Null
    # Fresh isolated imports. Never install packages into the user's Python.
    $oldTemp=$env:TEMP
    $oldTmp=$env:TMP
    try {
        $env:TEMP=$env:TMP=$run
        $python=& $uv --no-config --offline --no-cache python find --system 3.13
        if ($LASTEXITCODE -or !$python) { throw 'Install x64 CPython 3.13 and uv first.' }
        & $python -I -S -B -c "import sys,struct; sys.exit(not (sys.implementation.name=='cpython' and sys.version_info[:2]==(3,13) and struct.calcsize('P')==8))"
        if ($LASTEXITCODE) { throw 'Expected 64-bit CPython 3.13.' }
        & $uv --no-config --offline --no-cache pip install --no-index --no-build --no-deps --link-mode copy `
            --python $python --target "$run\packages" @wheels
        if ($LASTEXITCODE) { throw 'Could not isolate the verified SenseVoice runtime.' }
    } finally {
        $env:TEMP=$oldTemp
        $env:TMP=$oldTmp
    }
    $itn=if ($NoItn) { 0 } else { 1 }
    $argsText="-I -S -B `"$PSScriptRoot\SenseServer.py`" $Port $Threads $itn"
    if (!$SystemScheduling) { $argsText+=' --performance-cores' }
    $start=New-Object Diagnostics.ProcessStartInfo($python,$argsText)
    $start.UseShellExecute=$false
    $start.CreateNoWindow=$true
    $start.WindowStyle='Hidden'
    $start.WorkingDirectory=$run
    $start.RedirectStandardInput=$true
    $start.EnvironmentVariables['OPENBLAS_NUM_THREADS']='1'
    $start.EnvironmentVariables['TEMP']=$run
    $start.EnvironmentVariables['TMP']=$run
    $server=[Diagnostics.Process]::Start($start)
    $deadline=[DateTime]::UtcNow.AddSeconds(40)
    do {
        if ($server.HasExited) { throw "SenseVoice startup failed (exit $($server.ExitCode))." }
        if ([DateTime]::UtcNow -gt $deadline) { throw 'SenseVoice startup timed out.' }
        Start-Sleep -Milliseconds 250
        $listening=@(Get-NetTCPConnection -State Listen -OwningProcess $server.Id -ErrorAction SilentlyContinue)
    } until ($listening.Count)
    if ($server.HasExited -or $listening.Count -ne 1 -or $listening[0].LocalPort -ne $Port -or
        $listening[0].LocalAddress -ne '127.0.0.1') { throw 'Unexpected SenseVoice listener.' }
    Set-Content -LiteralPath "$cache\ready" -Value $revision -Encoding Ascii
    $url="http://127.0.0.1:$Port/v1/audio/transcriptions"
    Write-Host "SenseVoiceSmall int8 (CPU, $Threads threads, ITN $itn) | AirPilot URL $url"
    if ($OnReady) {
        & $OnReady
        if ($server.HasExited) { throw "SenseVoice exited unexpectedly (exit $($server.ExitCode))." }
    } elseif ($Serve) {
        Write-Host 'Press Ctrl+C to stop the local recognizer.'
        while (!$server.WaitForExit(500)) {}
        if ($server.ExitCode) { throw "SenseVoice exited with code $($server.ExitCode)." }
    } else {
        $fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
        & "$fx\csc.exe" /nologo /platform:x64 /langversion:5 /codepage:65001 "/r:$fx\WPF\System.Speech.dll" `
            /r:System.Net.Http.dll /r:System.Web.Extensions.dll "/out:$run\SenseTests.exe" /main:SenseTests `
            "$root\src\Voice\*.cs" "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\tests\SenseTests.cs"
        if ($LASTEXITCODE) { throw 'Could not compile SenseVoice tests.' }
        $testArgs=@($url)
        if ($Benchmark) { $testArgs+='--benchmark' }
        & "$run\SenseTests.exe" @testArgs
        if ($LASTEXITCODE) { throw 'SenseVoice test failed.' }
    }
} finally {
    if ($server) {
        if (!$server.HasExited) {
            $server.StandardInput.Close()
            if (!$server.WaitForExit(2500)) { $server.Kill(); $server.WaitForExit() }
        }
        $server.Dispose()
    }
    if (Test-Path -LiteralPath $run) {
        $item=Get-Item -LiteralPath $run
        if ($item.Parent.FullName -eq $cache -and $item.Name -match '^run-[a-f0-9]{32}$' -and !$item.LinkType) {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
        }
    }
}
