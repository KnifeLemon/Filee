[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')][string]$Runtime,
    [Parameter(Mandatory)][string]$Destination,
    # 7-Zip, for the archive tests in CI only: Filee doesn't use it. No package contains an engine.
    [ValidateSet('7zip')][string[]]$Only = @('7zip')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
# Pinned here, not in engines.json: the app doesn't know it. build/fetch-engines.ps1 pins it for Windows.
$mac = @{
    url = 'https://github.com/ip7z/7zip/releases/download/25.01/7z2501-mac.tar.xz'
    sha256 = '26AA75BC262BB10BF0805617B95569C3035C2C590A99F7DB55C7E9607B2685E0'
    kind = 'tar.xz'
}
$components = @{
    '7zip' = @{
        'linux-x64' = @{
            url = 'https://github.com/ip7z/7zip/releases/download/26.06/7z2606-linux-x64.tar.xz'
            sha256 = '2B539CF067B2AD48E1BAA5093DBAA8818B73542D1222A0FFDE9DC5F2922EA62E'
            kind = 'tar.xz'
        }
        'linux-arm64' = @{
            url = 'https://github.com/ip7z/7zip/releases/download/26.06/7z2606-linux-arm64.tar.xz'
            sha256 = 'EDCC408AACCE77DA5223728F2ECEB5E9F6DC713B8A9DF934AD21E2A7F7560627'
            kind = 'tar.xz'
        }
        'osx-x64' = $mac
        'osx-arm64' = $mac
    }
}
$cache = Join-Path $PSScriptRoot '.cache/portable-downloads'
New-Item -ItemType Directory -Force -Path $cache, $Destination | Out-Null
$Destination = (Resolve-Path -LiteralPath $Destination).Path

foreach ($name in $Only) {
    $component = $components[$name][$Runtime]
    if (-not $component -or $component.sha256 -notmatch '^[0-9a-fA-F]{64}$') {
        throw "A pinned $name download is missing for $Runtime."
    }
    $target = Join-Path $Destination $name
    if (Test-Path -LiteralPath $target) {
        throw "Engine destination already exists: $target. Use a fresh folder."
    }
    $archive = Join-Path $cache "$($component.sha256).$($component.kind)"
    if (-not (Test-Path -LiteralPath $archive)) {
        $download = "$archive.$([Guid]::NewGuid().ToString('N')).partial"
        # GitHub's release downloads answer 504 for minutes at a time: try again a few times.
        Invoke-WebRequest -Uri $component.url -OutFile $download -MaximumRetryCount 5 -RetryIntervalSec 20
        if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $component.sha256) {
            Remove-Item -LiteralPath $download
            throw "Checksum mismatch for $name ($Runtime)."
        }
        Move-Item -LiteralPath $download -Destination $archive
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $component.sha256) {
        throw "Cached engine checksum mismatch: $archive"
    }
    $members = @(& tar -tf $archive)
    if ($LASTEXITCODE -ne 0) { throw "Cannot read $archive" }
    foreach ($member in $members) {
        if ($member -match '^[/\\]' -or $member -match '(^|[/\\])\.\.([/\\]|$)' -or $member.Contains(':')) {
            throw "Unsafe archive member: $member"
        }
    }
    # The bundle contains only files and directories; reject links before tar can create them.
    $details = @(& tar -tvf $archive)
    if ($LASTEXITCODE -ne 0) { throw "Cannot inspect entry types in $archive" }
    foreach ($entry in $details) {
        if ($entry -notmatch '^[-d]') {
            throw "Unsupported archive entry (links and special files are not allowed): $entry"
        }
    }
    $stage = Join-Path $cache ('extract-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $stage | Out-Null
    & tar -xf $archive -C $stage
    if ($LASTEXITCODE -ne 0) { throw "Cannot extract $archive" }
    $children = @(Get-ChildItem -LiteralPath $stage -Force)
    $payload = if ($children.Count -eq 1 -and $children[0].PSIsContainer) { $children[0].FullName } else { $stage }
    $executable = '7zz'
    if (-not (Test-Path -LiteralPath (Join-Path $payload $executable) -PathType Leaf)) {
        throw "$executable was not found at the expected location in $archive"
    }
    Move-Item -LiteralPath $payload -Destination $target
    if (-not $IsWindows) {
        & chmod +x (Join-Path $target $executable)
        if ($LASTEXITCODE -ne 0) { throw "Could not make $executable executable." }
    }
    if (Test-Path -LiteralPath $stage) {
        Remove-Item -LiteralPath $stage
    }
    Write-Host "$name ready for $Runtime"
}
