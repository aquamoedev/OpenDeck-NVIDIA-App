# Build and test using the Windows x64 .NET Framework compiler.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $csc -PathType Leaf)) { throw "Windows x64 .NET Framework compiler is missing: $csc" }

$plugin = Join-Path $root 'plugin'
$dist = Join-Path $root 'dist'
$sources = @(Get-ChildItem -LiteralPath (Join-Path $root 'src') -Filter '*.cs' -File | Sort-Object Name | ForEach-Object FullName)
$tests = @(Get-ChildItem -LiteralPath (Join-Path $root 'tests') -Filter '*.cs' -File | Sort-Object Name | ForEach-Object FullName)
if (!$sources.Count -or !$tests.Count) { throw 'Both src and tests must contain C# files.' }

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -AssemblyName System.Drawing

function Test-PackagedIcon($zip, $prefix, $icon, $size) {
    foreach ($scale in 1, 2) {
        $suffix = if ($scale -eq 1) { '.png' } else { '@2x.png' }
        $path = $prefix + $icon + $suffix
        $entry = $zip.GetEntry($path)
        if (!$entry) { throw "Missing icon: $path" }
        $stream = $entry.Open()
        try {
            $image = [Drawing.Image]::FromStream($stream, $false, $true)
            try {
                $pixels = $size * $scale
                if ($image.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid -or $image.Width -ne $pixels -or $image.Height -ne $pixels) {
                    throw "Expected a $pixels x $pixels PNG: $path"
                }
            } finally { $image.Dispose() }
        } finally { $stream.Dispose() }
    }
}

$null = New-Item -ItemType Directory -Force $dist
# Keep each build isolated and publish the archive only after verification.
$stage = Join-Path $dist ('.build-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory $stage
try {
    $exeName = 'NvidiaDeck.exe'
    $exe = Join-Path $stage $exeName
    $testExe = Join-Path $stage 'NvidiaDeck.Tests.exe'
    $flags = @('/nologo', '/platform:x64', '/optimize+', '/warnaserror+', '/codepage:65001', '/r:System.Web.Extensions.dll')
    & $csc @flags /target:exe /main:NvidiaDeck.Program "/out:$exe" @sources
    if ($LASTEXITCODE -ne 0) { throw "Plugin compilation failed ($LASTEXITCODE)." }
    & $csc @flags /target:exe /main:NvidiaDeck.Tests "/out:$testExe" @sources @tests
    if ($LASTEXITCODE -ne 0) { throw "Test compilation failed ($LASTEXITCODE)." }
    & $testExe
    if ($LASTEXITCODE -ne 0) { throw "Plugin tests failed ($LASTEXITCODE)." }

    $pluginId = 'com.local.nvidiaapp'
    $prefix = "$pluginId.sdPlugin/"
    $package = Join-Path $stage 'plugin.zip'
    $zip = [IO.Compression.ZipFile]::Open($package, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $files = @(Get-Item -LiteralPath (Join-Path $plugin 'manifest.json')) + @(Get-ChildItem -LiteralPath (Join-Path $plugin 'icons') -Filter '*.png' -File | Sort-Object Name)
        foreach ($file in $files) {
            $relative = $file.FullName.Substring($plugin.Length + 1).Replace('\', '/')
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $file.FullName, ($prefix + $relative))
        }
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $exe, ($prefix + $exeName))
    } finally { $zip.Dispose() }

    $zip = [IO.Compression.ZipFile]::OpenRead($package)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry($prefix + 'manifest.json').Open(), [Text.Encoding]::UTF8)
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
        if ($manifest.UUID -cne $pluginId -or $manifest.Category -cne 'NVIDIA App' -or $manifest.Version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid plugin identity, category or version.' }
        if ($manifest.CodePath -cne $exeName -or $manifest.CodePathWin -cne $exeName -or $manifest.CodePaths.'x86_64-pc-windows-msvc' -cne $exeName -or $zip.GetEntry($prefix + $exeName).Length -ne (Get-Item -LiteralPath $exe).Length) { throw 'Invalid Windows executable or manifest code path.' }
        Test-PackagedIcon $zip $prefix $manifest.Icon 256
        Test-PackagedIcon $zip $prefix $manifest.CategoryIcon 28
        $expectedStates = [ordered]@{
            overlay = @('icons/overlay')
            screenshot = @('icons/screenshot')
            record = @('icons/record-ready', 'icons/record-active', 'icons/record-unknown')
        }
        if ($manifest.Actions.Count -ne $expectedStates.Count) { throw 'Expected exactly three actions.' }
        foreach ($name in $expectedStates.Keys) {
            $id = "$pluginId.$name"
            $matchesForId = @($manifest.Actions | Where-Object UUID -ceq $id)
            if ($matchesForId.Count -ne 1) { throw "Expected one action: $id" }
            $action = $matchesForId[0]
            if ($action.Controllers -cnotcontains 'Keypad') { throw "Missing keypad support: $id" }
            if ($name -eq 'record' -and $action.DisableAutomaticStates -isnot [bool]) { throw 'DisableAutomaticStates must be a boolean.' }
            if ($name -eq 'record' -and !$action.DisableAutomaticStates) { throw 'Recording state must be controlled by the plugin.' }
            Test-PackagedIcon $zip $prefix $action.Icon 20
            $states = $expectedStates[$name]
            if ($action.States.Count -ne $states.Count) { throw "Unexpected state count: $id" }
            for ($i = 0; $i -lt $states.Count; $i++) {
                if ($action.States[$i].Image -cne $states[$i]) { throw "Unexpected state image: $id [$i]" }
                Test-PackagedIcon $zip $prefix $action.States[$i].Image 72
            }
        }
        $entryCount = $zip.Entries.Count
    } finally { $zip.Dispose() }

    $archive = Join-Path $dist ("NVIDIA-App-OpenDeck-{0}-Windows-x64.streamDeckPlugin" -f $manifest.Version)
    Move-Item -LiteralPath $package -Destination $archive -Force
    Write-Output "Verified $entryCount entries in $archive"
} finally { Remove-Item -LiteralPath $stage -Recurse -Force }
