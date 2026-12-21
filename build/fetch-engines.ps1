<#
.SYNOPSIS
  Juanvert (fork pribadi Juan): downloads and prepares rhwp, the only external conversion engine.

.DESCRIPTION
  Produces this layout (next to Juanvert.exe in a published build, or in the repo root for development):

    engines/
      rhwp/          rhwp command line (MIT), HWP/HWPX -> PDF, with the Microsoft C++ runtime DLLs next to rhwp.exe
      vcruntime/     Microsoft C++ runtime DLLs on their own, only when -Only vcruntime is asked for

  No optional engine is downloaded here or offered in the app: every upstream optional package served a
  converter that Fase 1 removed from the registry, so engines.json pins rhwp and vcruntime only.

  Every download is pinned to a version and verified with SHA-256 (src/Filee.Engines/Infrastructure/engines.json,
  shared with the app). Downloads are cached in build/.cache. There is no mirror fallback: a failed pinned
  URL fails the fetch instead of silently taking a copy from upstream infrastructure.

  The Microsoft C++ runtime (the "vcruntime" component: MSVCP140.dll, VCRUNTIME140.dll, ...) is copied next to
  rhwp.exe, which does not ship it itself, so it also runs on PCs without the Visual C++ Redistributable.
  -RuntimeTo copies it into more folders (build-installer.ps1: next to the app exe, for unhwp.dll).

.PARAMETER Destination
  Target "engines" folder. Default: <repo>/engines (picked up automatically by debug builds).

.PARAMETER Only
  Restrict to some engines: rhwp and/or vcruntime. Default: both. Fetching rhwp always copies the
  C++ runtime DLLs next to rhwp.exe, whether or not vcruntime is listed.

.PARAMETER RuntimeTo
  More folders that get the Microsoft C++ runtime DLLs, e.g. the published app folder.

.PARAMETER Runtime
  win-x64 only. win-arm64 is accepted so old callers fail with a clear message instead of a parameter
  error: the ARM64 rhwp/unhwp builds were hosted on upstream infrastructure and are not part of Juanvert.

.PARAMETER MissingPins
  Kept for old callers; Juanvert pins everything it fetches, so it lists nothing and downloads nothing.

.EXAMPLE
  pwsh build/fetch-engines.ps1
  pwsh build/fetch-engines.ps1 -Only rhwp
  pwsh build/fetch-engines.ps1 -Destination publish/win-x64/engines
#>
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\engines'),
    # Accepts an array (-Only rhwp,vcruntime from PowerShell) or one comma-separated string (pwsh -File ... -Only rhwp,vcruntime).
    [string[]]$Only,
    [string[]]$RuntimeTo,
    [ValidateSet('win-x64', 'win-arm64')][string]$Runtime = 'win-x64',
    [switch]$MissingPins
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue' # Invoke-WebRequest is ~10x faster without the progress bar

if ($MissingPins) {
    return
}
if ($Runtime -ne 'win-x64') {
    throw "Juanvert only fetches win-x64 engines; -Runtime $Runtime is not supported (the ARM64 builds came from upstream hosting)."
}

# Versions, URLs and hashes come from the same list the app embeds.
$manifest = Get-Content (Join-Path $PSScriptRoot '..\src\Filee.Engines\Infrastructure\engines.json') -Raw | ConvertFrom-Json
$engines = [ordered]@{}
foreach ($component in $manifest.components.PSObject.Properties) {
    $engines[$component.Name] = @{ Url = $component.Value.url; Sha256 = $component.Value.sha256 }
}
foreach ($name in $engines.Keys) {
    if ($name -notin @('rhwp', 'vcruntime')) {
        throw "engines.json pins '$name', which Juanvert does not fetch. Only rhwp and vcruntime belong there."
    }
}

$cache = Join-Path $PSScriptRoot '.cache'
New-Item -ItemType Directory -Force -Path $cache, $Destination | Out-Null
$Destination = (Resolve-Path $Destination).Path

# The pinned download for $name, from the cache when its SHA-256 already matches.
function Get-Engine([string]$name) {
    $info = $engines[$name]
    $file = Join-Path $cache ([Uri]::UnescapeDataString(($info.Url -split '/')[-1]))
    if ((Test-Path $file) -and (Get-FileHash $file -Algorithm SHA256).Hash -eq $info.Sha256) {
        Write-Host "ok   $name (cached)"
        return $file
    }
    Write-Host "get  $name  $($info.Url)"
    # GitHub's release downloads answer 504 for minutes at a time, which stopped whole CI runs: try again a few times.
    Invoke-WebRequest -Uri $info.Url -OutFile $file -UseBasicParsing -UserAgent 'Juanvert-build' -MaximumRetryCount 5 -RetryIntervalSec 20
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash
    if ($hash -ne $info.Sha256) {
        Remove-Item $file
        throw "Checksum mismatch for $name from $($info.Url). Expected $($info.Sha256), got $hash."
    }
    return $file
}

function Reset-Folder([string]$path) {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $path | Out-Null
}

# Moves the content of the single top-level folder of an extracted archive up one level.
function Expand-Flat([string]$zip, [string]$target) {
    $tmp = Join-Path $cache ('x-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    Expand-Archive -Path $zip -DestinationPath $tmp
    $items = Get-ChildItem $tmp
    $root = if ($items.Count -eq 1 -and $items[0].PSIsContainer) { $items[0].FullName } else { $tmp }
    Reset-Folder $target
    Get-ChildItem $root -Force | Move-Item -Destination $target
    Remove-Item $tmp -Recurse -Force
}

# Unpacks the Windows binaries (Library/bin) of a conda-forge package: a zip holding pkg-*.tar.zst. Windows' own
# tar.exe (bsdtar with zstd, Windows 10 1803 and later) reads the tarball; the app uses a managed decompressor.
function Expand-Conda([string]$conda, [string]$target) {
    $tmp = Join-Path $cache ('c-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::ExtractToDirectory($conda, $tmp)
    $pkg = Get-ChildItem $tmp -Filter 'pkg-*.tar.zst' | Select-Object -First 1
    if (-not $pkg) { throw "$conda is not a conda package." }
    $files = Join-Path $tmp 'files'
    New-Item -ItemType Directory -Force -Path $files | Out-Null
    & (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $pkg.FullName -C $files
    if ($LASTEXITCODE -ne 0) { throw "tar.exe could not unpack $($pkg.Name) (it needs zstd support)." }
    Reset-Folder $target
    Get-ChildItem (Join-Path $files 'Library\bin') -Force | Move-Item -Destination $target
    Remove-Item $tmp -Recurse -Force
}

# Copies the Microsoft C++ runtime DLLs (the "vcruntime" component, unpacked once per run into build/.cache) into
# $target, next to a program built with Visual C++: Windows looks for its DLLs in the program's folder first, so it
# runs on PCs without the Visual C++ Redistributable.
$script:vcRuntime = $null
function Copy-VcRuntime([string]$target) {
    if (-not $script:vcRuntime) {
        $script:vcRuntime = Join-Path $cache 'vcruntime'
        Expand-Conda (Get-Engine 'vcruntime') $script:vcRuntime
    }
    Copy-Item (Join-Path $script:vcRuntime '*.dll') $target -Force
    foreach ($dll in 'msvcp140.dll', 'vcruntime140.dll', 'vcruntime140_1.dll') {
        if (-not (Test-Path (Join-Path $target $dll))) { throw "$dll is missing in $target after copying the C++ runtime." }
    }
}

$selected = if ($Only) { @($Only -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ }) } else { @($engines.Keys) }
foreach ($name in $selected) {
    if ($name -notin @($engines.Keys)) { throw "Unknown engine '$name' for $Runtime. Valid: $(@($engines.Keys) -join ', ')" }
}

if ('rhwp' -in $selected) {
    $zip = Get-Engine 'rhwp'
    Expand-Flat $zip (Join-Path $Destination 'rhwp')
    if (-not (Get-ChildItem (Join-Path $Destination 'rhwp') -Recurse -Filter 'rhwp.exe')) { throw 'rhwp.exe not found in the archive.' }
    # Keep rhwp.exe directly in engines/rhwp.
    $exe = Get-ChildItem (Join-Path $Destination 'rhwp') -Recurse -Filter 'rhwp.exe' | Select-Object -First 1
    if ($exe.DirectoryName -ne (Join-Path $Destination 'rhwp')) {
        Get-ChildItem $exe.DirectoryName -Force | Move-Item -Destination (Join-Path $Destination 'rhwp') -Force
    }
    # rhwp.exe imports MSVCP140.dll and VCRUNTIME140.dll; without them Windows does not start it (#248).
    Copy-VcRuntime (Join-Path $Destination 'rhwp')
}

if ('vcruntime' -in $selected) {
    Expand-Conda (Get-Engine 'vcruntime') (Join-Path $Destination 'vcruntime')
}

foreach ($folder in $RuntimeTo) {
    if (-not (Test-Path $folder -PathType Container)) { throw "-RuntimeTo: $folder is not a folder." }
    Copy-VcRuntime $folder
}

Write-Host "Engines ready in $Destination"
