<#
.SYNOPSIS
Run Qwen3-VL locally using the Vulkan build of llama.cpp. See docs/models.md.
.EXAMPLE
.\tools\LocalVision.ps1 -Test
.EXAMPLE
.\tools\LocalVision.ps1 -Serve
.EXAMPLE
.\tools\LocalVision.ps1 -Device Vulkan1 -OnReady { Write-Host 'Ready for local evaluation.' }
#>
[CmdletBinding(DefaultParameterSetName='Test')]
param(
    [Parameter(ParameterSetName='Test')][switch]$Test,
    [Parameter(ParameterSetName='Callback', Mandatory=$true)][scriptblock]$OnReady,
    [Parameter(ParameterSetName='Callback')][switch]$TextTrial,
    [Parameter(ParameterSetName='Serve', Mandatory=$true)][switch]$Serve,
    [ValidateRange(1024,65535)][int]$Port = 18332,
    [ValidateRange(1,64)][int]$Threads = [Math]::Max(1, [Math]::Min(4, [Environment]::ProcessorCount - 1)),
    [ValidatePattern('^(Auto|Vulkan[0-9]+)$')][string]$Device = 'Auto'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lab = Join-Path $root '.build\vision'
$zip = 'llama-b13368-bin-win-vulkan-x64.zip'
$model = 'Qwen3VL-4B-Instruct-Q4_K_M.gguf'
$projector = 'mmproj-Qwen3VL-4B-Instruct-Q8_0.gguf'
$hashes = @{
    $zip = '77549767d85ad0fa04d8c5823394baad7b24ee032e2f444b065c65d51e125a07'
    $model = '66358cb18bb6b3b1b6675aa412c7a88ef01d228f481184d13668e5201c730a0a'
    $projector = '30ba2c7dd3127a4561b6cba9d13d0f711c91bdb38742e2f56d73c8cb596bd06d'
}

function Test-VisionImage([int]$Port, [string]$Color) {
    # Same prompt, different pixels. No screenshot, file, credentials or external service.
    Add-Type -AssemblyName System.Drawing
    Add-Type -AssemblyName System.Net.Http
    $image = [Drawing.Bitmap]::new(384,256)
    $graphics = [Drawing.Graphics]::FromImage($image)
    $bytes = [IO.MemoryStream]::new()
    try {
        $graphics.Clear([Drawing.Color]::White)
        $graphics.FillRectangle([Drawing.Brushes]::$Color,48,48,288,160)
        $image.Save($bytes,[Drawing.Imaging.ImageFormat]::Png)
        $data = 'data:image/png;base64,' + [Convert]::ToBase64String($bytes.ToArray())
    } finally {
        $bytes.Dispose()
        $graphics.Dispose()
        $image.Dispose()
    }
    $body = @{
        model = 'airpilot-vision'
        messages = @(@{role='user'; content=@(
            @{type='image_url'; image_url=@{url=$data}}
            @{type='text'; text='What color is the rectangle on the white background? Reply with one English color word.'}
        )})
        max_tokens=16; temperature=0; stream=$false
    } | ConvertTo-Json -Depth 8 -Compress
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $request = [Net.Http.StringContent]::new($body,[Text.Encoding]::UTF8,'application/json')
    $reply = $null
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $reply = $client.PostAsync("http://127.0.0.1:$Port/v1/chat/completions",$request).GetAwaiter().GetResult()
        $null = $reply.EnsureSuccessStatusCode()
        $result = $reply.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        $answer = $result.choices[0].message.content.Trim().TrimEnd('.')
        if ($answer -ne $Color) { throw "Expected $Color, received '$answer'." }
        Write-Host "PASS synthetic rectangle $Color ($($watch.ElapsedMilliseconds) ms)"
    } finally {
        if ($reply) { $reply.Dispose() }
        $request.Dispose()
        $client.Dispose()
    }
}

if (!$Serve -and !$OnReady) {
    $OnReady = {
        Test-VisionImage $Port 'Blue'
        Test-VisionImage $Port 'Red'
    }
}
# The text-only comparison must not opt in to the image locator's contract.
$modelAlias = if ($TextTrial) { 'airpilot-text-4b' } else { 'airpilot-vision' }
& "$PSScriptRoot\LocalServer.ps1" -Lab $lab -Archive $zip -Hashes $hashes -Port $Port `
    -Alias $modelAlias -Model $model -Projector $projector -Device $Device -Threads $Threads -OnReady $OnReady
