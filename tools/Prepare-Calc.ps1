<#
.SYNOPSIS
Prepares the isolated LibreOffice 26.8.3 Calc test image on Windows x64.
.DESCRIPTION
Returns the absolute path to .build\calc\office. An existing image is only
verified. Missing or changed files cause an error and are never repaired.
A first extraction uses Windows Installer's administrative image mode.
No LibreOffice process is started.
.EXAMPLE
.\tools\Prepare-Calc.ps1 -Download
.EXAMPLE
$office = .\tools\Prepare-Calc.ps1
#>
[CmdletBinding()]
param([switch]$Download)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'

$build=Join-Path (Split-Path -Parent $PSScriptRoot) '.build'
$cache=Join-Path $build 'calc'
$office=Join-Path $cache 'office'
$name='LibreOffice_26.8.3_Win_x86-64.msi'
$msi=Join-Path $cache $name
$url="https://download.documentfoundation.org/libreoffice/stable/26.8.3/win/x86_64/$name"
# The Document Foundation publishes the digest at "$url.mirrorlist".
$packageHash='0E6918C273EABBDBBD800EE0DACBBF130A14C13C2E4CEC861B06DD59E015BF94'

function Assert-CalcPath([string]$Path,[bool]$Directory) {
    $item=Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected file type or redirected path in the Calc cache: $Path"
    }
}

function Assert-CalcFile([string]$Path,[string]$Expected) {
    Assert-CalcPath $Path $false
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Expected) {
        throw "Calc SHA-256 mismatch. The cached file was left unchanged: $Path"
    }
}

function Assert-CalcPackage([string]$Path) {
    Assert-CalcFile $Path $packageHash
    $signature=Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid' -or !$signature.SignerCertificate -or
        $signature.SignerCertificate.Subject -notmatch '(^|,\s*)CN=The Document Foundation(,|$)') {
        throw "The Calc MSI must have a valid signature from The Document Foundation: $Path"
    }
}

function Assert-CalcImage {
    Assert-CalcPath $office $true
    foreach ($subdir in 'program','program\python-core-3.13.18','program\python-core-3.13.18\bin',
        'program\services','program\types','share','share\calc','share\registry') {
        Assert-CalcPath (Join-Path $office $subdir) $true
    }
    # Digests of key files in the administrative image of the signed x64 MSI.
    $files=@{
        'python.exe'='EA71FFF0710D5C5E65A8128631EC9369812F36F985A5A7A98DE8AEC8E9F8EDEB'
        'python-core-3.13.18\bin\python.exe'='80E115814ED01D9D83425A5C769877FE10F5FB05754E76521F0AE4FFE3DB44F2'
        'python313.dll'='8FAB79C43A99A3E3AEABB69AA2540BC02D2A85A8E87284D75DEFE4AAE01D9375'
        'pyuno.pyd'='32D98B1700FE1D903698432587579AFD848500568C4CFCC68BD035529FC63266'
        'uno.py'='B3595C91A0660AD99E85F82504B9EFE1092F2DD6FA9300E27D02180A42AA4183'
        'soffice.exe'='B5C4D2AE9FB6F83813D8BFFAF0256FF232313431194487D87BD0169D526DB91F'
        'soffice.bin'='B96AA13D0BF7569A28FBA0E50350679E2D9C3632593FC04382390F0D0C41F7E4'
        'scalc.exe'='4CC8CF50C9552B604B798D353EF664563FEB970F34B893E776C76B5FE10C48BF'
        'sclo.dll'='A5595D3E72D02EAAD2045D31744B6C1AB797B485405CF2D80FEE59F851FEFB2F'
        'mergedlo.dll'='40A5E60882A382578E9FEDDAD0094E52FC1C6BC9F1550F97DB01F918D23C2BFE'
    }
    $program=Join-Path $office 'program'
    foreach ($file in $files.Keys) { Assert-CalcFile (Join-Path $program $file) $files[$file] }
}

foreach ($folder in $build,$cache) {
    if (!(Test-Path -LiteralPath $folder)) {
        if (!$Download) { throw 'Calc is not cached. Run tools\Prepare-Calc.ps1 -Download first.' }
        New-Item -ItemType Directory -Path $folder | Out-Null
    }
    Assert-CalcPath $folder $true
}

if (Test-Path -LiteralPath $office) {
    # Even -Download cannot replace an active or incomplete deployment.
    Assert-CalcImage
    Assert-CalcPackage $msi
} else {
    if (!(Test-Path -LiteralPath $msi)) {
        if (!$Download) { throw "Missing $name. Run tools\Prepare-Calc.ps1 -Download first." }
        # Keep the .msi extension so Windows uses the MSI signature provider.
        $temporary=Join-Path $cache ([guid]::NewGuid().ToString('N')+'.part.msi')
        try {
            Write-Host "Downloading $name (376 MB)"
            Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temporary -TimeoutSec 600
            Assert-CalcPackage $temporary
            [IO.File]::Move($temporary,$msi)
        } finally {
            if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary }
        }
    }
    Assert-CalcPackage $msi
    # Reserve a fresh directory. A concurrent extraction must fail here.
    New-Item -ItemType Directory -Path $office | Out-Null
    Assert-CalcPath $office $true
    $arguments=@('/a',('"'+$msi+'"'),'/qn','/norestart',('TARGETDIR="'+$office+'"'))
    $installer=Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\msiexec.exe') -ArgumentList $arguments `
        -WorkingDirectory $cache -WindowStyle Hidden -Wait -PassThru
    if ($installer.ExitCode -ne 0) {
        throw "Calc image extraction failed with Windows Installer code $($installer.ExitCode). Inspect $office before retrying."
    }
    Assert-CalcImage
}
Write-Host 'Verified LibreOffice 26.8.3 Calc test image.'
Write-Output $office
