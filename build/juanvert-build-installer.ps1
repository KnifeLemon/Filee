<#
.SYNOPSIS
  Juanvert: bungkus paket publish + menu Windows 11 jadi bundle installer
  per-user (zip) tanpa signing berbayar.

.DESCRIPTION
  Mengambil folder hasil build/juanvert-publish.ps1 (default
  Releases/Juanvert-1.0-win-x64) dan hasil build/juanvert-build-explorer-
  menu.ps1(.new) (default build/.cache/juanvert-explorer-menu), lalu membuat:

    Releases/Juanvert-<Version>-win-x64-Setup/
      Install-Juanvert.ps1     (dari build/juanvert-installer.ps1(.new))
      JUANVERT-INSTALLER.md    (dari docs/JUANVERT-INSTALLER.md(.new), bila ada)
      SHA256SUMS.txt           (hash semua file di app\, jalur relatif app/...)
      app/                     (payload: Juanvert.exe, DLL, engines,
                                JuanvertExplorerMenu.dll/.msix)
    Releases/Juanvert-<Version>-win-x64-Setup.zip

  Skrip ini hanya MEMBUNGKUS. Ia tidak publish ulang, tidak memasang, tidak
  mendaftarkan paket, dan tidak menandatangani apa pun. Bundle dan isinya
  unsigned: SmartScreen/Smart App Control dapat memperingatkan atau
  memblokir bila bundle diunduh dari internet. Itu batas jalur gratis;
  SHA256SUMS hanya membuktikan file sama dengan yang dibungkus di PC ini,
  bukan identitas penerbit. Lihat docs/JUANVERT-INSTALLER.md.new.

  Penolakan keras: payload berisi Filee.exe, FileeExplorerMenu.*,
  filee.portable, atau uninstall.exe (penanda Filee asli/portable upstream);
  folder bundle/zip tujuan sudah ada (tidak ditimpa, tidak dihapus).

.EXAMPLE
  pwsh -ExecutionPolicy Bypass -File build/juanvert-build-installer.ps1.new
  pwsh -ExecutionPolicy Bypass -File build/juanvert-build-installer.ps1.new -Version 1.0.0 -PublishDir Releases/Juanvert-1.0-win-x64
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$PublishDir,
    [string]$ExplorerMenuDir,
    [string]$OutputRoot,
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $PublishDir) { $PublishDir = Join-Path $root 'Releases\Juanvert-1.0-win-x64' }
if (-not $ExplorerMenuDir) { $ExplorerMenuDir = Join-Path $PSScriptRoot '.cache\juanvert-explorer-menu' }
if (-not $OutputRoot) { $OutputRoot = Join-Path $root 'Releases' }
$PublishDir = [IO.Path]::GetFullPath($PublishDir)
$ExplorerMenuDir = [IO.Path]::GetFullPath($ExplorerMenuDir)

function Resolve-SourceFile([string]$folder, [string]$plain, [string]$newName) {
    $plainPath = Join-Path $folder $plain
    if (Test-Path -LiteralPath $plainPath) { return $plainPath }
    $newPath = Join-Path $folder $newName
    if (Test-Path -LiteralPath $newPath) { return $newPath }
    throw "Tidak ketemu: $plainPath maupun $newPath"
}

if (-not (Test-Path -LiteralPath (Join-Path $PublishDir 'Juanvert.exe'))) {
    throw "Folder publish tidak valid, Juanvert.exe tidak ada di $PublishDir. Jalankan dulu build/juanvert-publish.ps1 atau arahkan -PublishDir."
}
foreach ($forbidden in @('Filee.exe', 'FileeExplorerMenu.dll', 'FileeExplorerMenu.msix', 'filee.portable', 'uninstall.exe')) {
    if (Test-Path -LiteralPath (Join-Path $PublishDir $forbidden)) {
        throw "Folder publish mengandung $forbidden (penanda Filee asli/portable upstream). Bundle Juanvert menolak membungkusnya."
    }
}
foreach ($required in @('JuanvertExplorerMenu.dll', 'JuanvertExplorerMenu.msix')) {
    if (-not (Test-Path -LiteralPath (Join-Path $ExplorerMenuDir $required))) {
        throw "$required tidak ada di $ExplorerMenuDir. Jalankan dulu build/juanvert-build-explorer-menu.ps1(.new)."
    }
}
$installerSource = Resolve-SourceFile $PSScriptRoot 'juanvert-installer.ps1' 'juanvert-installer.ps1.new'
$docsSource = $null
try { $docsSource = Resolve-SourceFile (Join-Path $root 'docs') 'JUANVERT-INSTALLER.md' 'JUANVERT-INSTALLER.md.new' }
catch { Write-Warning 'docs/JUANVERT-INSTALLER.md(.new) tidak ada; bundle dibuat tanpa dokumentasi installer.' }

New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null
$bundle = Join-Path $OutputRoot "Juanvert-$Version-win-x64-Setup"
$zip = "$bundle.zip"
if (Test-Path -LiteralPath $bundle) { throw "Folder bundle sudah ada: $bundle. Pindahkan/ganti nama dulu; skrip ini tidak menimpa atau menghapus." }
if (-not $NoZip -and (Test-Path -LiteralPath $zip)) { throw "Zip sudah ada: $zip. Pindahkan/ganti nama dulu; skrip ini tidak menimpa atau menghapus." }

$appDir = Join-Path $bundle 'app'
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
Copy-Item -Path (Join-Path $PublishDir '*') -Destination $appDir -Recurse -Force
Copy-Item -LiteralPath (Join-Path $ExplorerMenuDir 'JuanvertExplorerMenu.dll') -Destination $appDir -Force
Copy-Item -LiteralPath (Join-Path $ExplorerMenuDir 'JuanvertExplorerMenu.msix') -Destination $appDir -Force
Copy-Item -LiteralPath $installerSource -Destination (Join-Path $bundle 'Install-Juanvert.ps1') -Force
if ($docsSource) { Copy-Item -LiteralPath $docsSource -Destination (Join-Path $bundle 'JUANVERT-INSTALLER.md') -Force }

# Hash sesudah semua file payload final, jalur relatif terhadap bundle.
$lines = Get-ChildItem -LiteralPath $appDir -Recurse -File | Sort-Object FullName | ForEach-Object {
    $relative = $_.FullName.Substring($bundle.Length + 1).Replace('\', '/')
    "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $relative"
}
Set-Content -LiteralPath (Join-Path $bundle 'SHA256SUMS.txt') -Value $lines -Encoding ascii

$files = @(Get-ChildItem -LiteralPath $bundle -Recurse -File)
$total = ($files | Measure-Object Length -Sum).Sum
Write-Host ("Bundle: {0}`nFile: {1}  Ukuran: {2:N1} MB" -f $bundle, $files.Count, ($total / 1MB))
if (-not $NoZip) {
    Compress-Archive -LiteralPath $bundle -DestinationPath $zip
    Write-Host ("Zip: {0}  ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
    Write-Host ("SHA-256 zip: {0}" -f (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant())
}
Write-Warning 'Bundle ini UNSIGNED. SmartScreen dapat memperingatkan (Unknown publisher) dan Smart App Control dapat memblokir, terutama sesudah diunduh. Jangan janjikan sebaliknya ke siapa pun.'
Write-Host @"

Uji di PC ini (tidak menyentuh instalasi yang jalan sampai langkah pasang):
  pwsh -ExecutionPolicy Bypass -File "$bundle\Install-Juanvert.ps1" -DryRun
Pasang per-user (tutup Juanvert dulu):
  pwsh -ExecutionPolicy Bypass -File "$bundle\Install-Juanvert.ps1"
Pasang + menu tingkat atas Windows 11 (satu UAC):
  pwsh -ExecutionPolicy Bypass -File "$bundle\Install-Juanvert.ps1" -Win11Menu
"@
