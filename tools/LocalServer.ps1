# Internal launcher shared by LocalPlanner.ps1 and LocalVision.ps1.
param(
    [string]$Lab, [string]$Archive, [hashtable]$Hashes, [int]$Port, [int]$Threads,
    [string]$Alias, [string]$Model, [string]$Projector, [string]$Device, [scriptblock]$OnReady
)
$ErrorActionPreference = 'Stop'

if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $Port) {
    throw "Port $Port is busy. Choose a different -Port."
}
foreach ($name in $Hashes.Keys) {
    $path = Join-Path $Lab $name
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Place $name in $Lab first. See docs/models.md."
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Hashes[$name]) {
        throw "SHA-256 mismatch for $name. See docs/models.md."
    }
}
# Use only binaries extracted from the verified archive for this run.
$runtime = Join-Path $lab ('run-' + [guid]::NewGuid().ToString('N'))
$server = $null
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $Lab $Archive), $runtime)
    $exe = Join-Path $runtime 'llama-server.exe'
    $options = @('--host','127.0.0.1','--port',$Port,'-m',$Model,'-a',$Alias,
        '-t',$Threads,'-np',1,'--offline','--no-ui','--temp',0,'--log-disable')
    if ($Projector) {
        # An integrated GPU may be listed first on laptops. Prefer a discrete GPU.
        $devices = @(& $exe --list-devices | Where-Object { $_ -match '^\s*Vulkan\d+:' })
        if ($Device -eq 'Auto') {
            $preferred = $devices | Where-Object { $_ -match 'NVIDIA|Radeon (RX|PRO)|Intel.*Arc' } | Select-Object -First 1
            if (!$preferred) { $preferred = $devices | Select-Object -First 1 }
            if (!$preferred) { throw 'No Vulkan GPU found. Use LocalPlanner.ps1 for CPU inference.' }
            $Device = $preferred.Split(':')[0].Trim()
        }
        $selected = $devices | Where-Object { $_.Split(':')[0].Trim() -eq $Device }
        if (!$selected) { throw "Unknown GPU $Device. Available devices: $devices" }
        Write-Host $selected.Trim()
        $options += @('-c',16384,'--cache-ram',256,'--device',$Device,'-ngl','all',
            '--mmproj',$Projector,'--mmproj-device',$Device,'--image-max-tokens',3072)
    } else {
        $options += @('-c',4096)
    }
    $server = Start-Process -FilePath $exe -ArgumentList $options -WorkingDirectory $lab `
        -PassThru -WindowStyle Hidden
    $url = "http://127.0.0.1:$Port"
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        if ($server.HasExited) { throw "Local planner exited during startup (code $($server.ExitCode))." }
        if ($clock.Elapsed.TotalSeconds -gt 90) { throw 'Local planner startup timed out.' }
        $probe = [Net.WebRequest]::Create("$url/health")
        $probe.Proxy = $null
        $probe.AllowAutoRedirect = $false
        $probe.Timeout = 1000
        try {
            $response = $probe.GetResponse()
            try { if ([int]$response.StatusCode -eq 200) { break } }
            finally { $response.Close() }
        } catch [Net.WebException] {
            if ($_.Exception.Response) { $_.Exception.Response.Close() }
        }
        Start-Sleep -Milliseconds 200
    }
    if ($server.HasExited) { throw 'Local planner stopped unexpectedly.' }
    $listener = Get-NetTCPConnection -LocalAddress 127.0.0.1 -LocalPort $Port -State Listen -OwningProcess $server.Id
    if (!$listener) { throw 'The local planner does not own the expected listener.' }
    Write-Host "Ready: $Alias at $url/v1 ($Threads CPU threads)."
    if ($OnReady) {
        & $OnReady
    } else {
        Write-Host 'Choose OpenAI-compatible in AirPilot. Leave the API key blank.'
        Write-Host 'Press Ctrl+C to stop the local planner.'
        while (!$server.WaitForExit(500)) {}
        if ($server.ExitCode) { throw "Local planner exited with code $($server.ExitCode)." }
    }
} finally {
    if ($server) {
        if (!$server.HasExited) { $server.Kill(); $server.WaitForExit() }
        $server.Dispose()
    }
    if (Test-Path -LiteralPath $runtime) {
        $item = Get-Item -LiteralPath $runtime
        if ($item.Parent.FullName -eq $lab -and $item.Name -match '^run-[a-f0-9]{32}$' -and !$item.LinkType) {
            Remove-Item -LiteralPath $item.FullName -Recurse -Force
        }
    }
}
