param([switch]$Editor, [switch]$EditorOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$out = Join-Path $root '.build\apps'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$refs = @('UIAutomationClient.dll','UIAutomationTypes.dll','WindowsBase.dll') |
    ForEach-Object { "/r:$fw\WPF\$_" }
& "$fw\csc.exe" /nologo /codepage:65001 /langversion:5 /platform:x64 @refs /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll "/out:$out\AppTests.exe" "$root\src\Contracts.cs" "$root\src\Local.cs" "$root\src\Native\*.cs" "$PSScriptRoot\AppTests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Cannot build application tests.' }
$options = @()
if (-not $EditorOnly) {
    foreach ($key in 'HKCU:\Software\Policies\Microsoft\Edge','HKLM:\Software\Policies\Microsoft\Edge') {
        if ((Test-Path -LiteralPath $key) -and (Get-ItemProperty -LiteralPath $key).UserDataDir) {
            throw 'Cannot isolate Edge on a machine with managed UserDataDir.'
        }
    }
    Copy-Item -LiteralPath "$PSScriptRoot\AppForm.html" -Destination "$out\AppForm.html"
    $options += '--edge'
}
if ($Editor -or $EditorOnly) {
    # Optional upstream WinForms editor. Only compile the five pinned source files.
    # Do not extract or execute any upstream binaries, resources, projects or scripts.
    $rev = 'd61dfbb5d98a5c3fd9fef542807b5dd59e1e6a96'
    $archive = Join-Path $out "simple-notepad-$rev.zip"
    if (-not (Test-Path -LiteralPath $archive)) {
        Invoke-WebRequest -UseBasicParsing "https://codeload.github.com/Lavertis/simple-notepad/zip/$rev" -OutFile $archive
    }
    $hashes = @{
        'Form1.cs'          = '7C1F23C7CB52DA5BA969171838AC78631BDC0EC18F70FA169C3E9F2DA376B964'
        'Form1.Designer.cs' = 'E21A4BD90DA08C26AA1EA2295D3B5CA02FBD16B7299624F8DFA8187EF82C7237'
        'Form2.cs'          = 'DD722D0D106BC231F9DDF09C5EE68A827A5A4FB3665FA02441559C75EEDED532'
        'Form2.Designer.cs' = '6C84CE3D8BF673034149D1EC950E4235E03B83FC18550CA0954B04CA38C584FE'
        'Program.cs'        = '47CA3BAD62DCA15509EF76EAF4C006AC134479AED7698C6E947CB9BF0D4845F2'
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    $files = @()
    try {
        foreach ($name in $hashes.Keys) {
            $entry = $zip.GetEntry("simple-notepad-$rev/Notepad/$name")
            if (-not $entry -or $entry.Length -gt 32768) { throw "Unexpected editor source $name" }
            $file = Join-Path $out $name
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $true)
            if ((Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash -ne $hashes[$name]) {
                throw "Source hash mismatch for $name"
            }
            # Expand expression-bodied members for the inbox C# 5 compiler.
            # Omit the icon and About illustration so no .resx is deserialized.
            $source = [IO.File]::ReadAllText($file) -replace '=> ([^;]+);', '{ $1; }'
            $source = $source -replace '(?m)^.*resources\.GetObject.*$', ''
            [IO.File]::WriteAllText($file, $source)
            $files += $file
        }
    } finally { $zip.Dispose() }
    & "$fw\csc.exe" /nologo /nowarn:0162,0219 /target:winexe /langversion:5 /platform:x64 /r:System.Drawing.dll /r:System.Windows.Forms.dll "/out:$out\SimpleEditor.exe" @files
    if ($LASTEXITCODE -ne 0) { throw 'Cannot compile optional simple-notepad.' }
    $options += '--editor'
}
& "$out\AppTests.exe" @options
if ($LASTEXITCODE -ne 0) { throw 'App regression failed. Inspect the last case.' }
