<#
.SYNOPSIS
  Verto: satu perintah untuk membuat zip rilis publik Windows x64.

.DESCRIPTION
  Orkestrasi tiga langkah yang sudah ada, tanpa mengubah perilakunya:
    1. build/verto-publish.ps1          publish self-contained win-x64
    2. build/verto-build-explorer-menu.ps1
                                        DLL + paket sparse menu Win11
    3. build/verto-build-installer.ps1  bundle installer per-user
  lalu folder bundle diganti nama dan dizip menjadi:

    Releases/Verto-1.0-win-x64.zip
      Verto-1.0-win-x64/
        Install-Verto.ps1     installer per-user (tanpa admin)
        PANDUAN-INSTALL.md    panduan install singkat untuk pengguna
        VERTO-INSTALLER.md    dokumentasi installer lengkap
        SHA256SUMS.txt        SHA-256 semua file bundle selain dirinya
        app/                  payload (Verto.exe, verto-cli.exe, DLL,
                              engines/rhwp, VertoExplorerMenu.dll/.msix)
    Releases/Verto-1.0-win-x64.zip.sha256
                              hash zip, untuk diterbitkan di samping zip
                              supaya pengunduh bisa memverifikasi unduhan

  Ini zip rilis untuk dibagikan. Zip payload-only dari
  verto-publish.ps1 -Zip namanya Verto-1.0-win-x64-portable.zip dan isinya
  berbeda (tanpa installer), sengaja dibedakan supaya tidak tertukar.

  Yang SENGAJA tidak dilakukan skrip ini:
    - Tidak memasang apa pun, tidak menulis registry/shortcut/PATH, dan
      tidak mendaftarkan paket menu Windows 11. Pemasangan adalah urusan
      Install-Verto.ps1 di PC pengguna; menu tingkat atas Windows 11
      adalah langkah terpisah di sana (-Win11Menu, satu prompt UAC,
      karena paket sparse unsigned dipasang Windows untuk semua user).
      Tanpa -Win11Menu tidak ada UAC sama sekali.
    - Tidak menandatangani apa pun. Bundle unsigned: SmartScreen dapat
      memperingatkan Unknown publisher dan Smart App Control dapat
      memblokir sesudah zip diunduh dari internet. Itu batas jujur jalur
      gratis tanpa sertifikat code-signing; SHA256SUMS dan file .sha256
      hanya membuktikan file sama dengan yang dibangun di PC ini, bukan
      identitas penerbit. Lihat PANDUAN-INSTALL.md di dalam zip dan
      docs/VERTO-INSTALLER.md.
    - Tidak menghapus atau menimpa apa pun. Bila zip, file .sha256, atau
      folder kerja sudah ada, skrip berhenti. Folder kerja
      Releases/Verto-<versi>-win-x64-work (hasil publish, menu, dan
      bundle sebelum dizip) dibiarkan sesudah selesai untuk diperiksa;
      hapus manual bila sudah tidak perlu, dan pindahkan/ganti nama
      folder itu sebelum menjalankan rilis versi yang sama lagi.
    - Tidak memakai -RegisterIntegration pada publish: integrasi
      didaftarkan installer dengan nama Verto, bukan aplikasi sendiri.

  Prasyarat sama dengan langkah-langkahnya: PowerShell 7, .NET SDK,
  engines/rhwp sudah di-fetch, dan Zig sudah ada di build/.cache
  (pernah menjalankan build/build-explorer-menu.ps1). Skrip memeriksa
  semuanya di awal, sebelum publish yang lama dimulai.

.PARAMETER SkipWin11Menu
  Lewati menu tingkat atas Windows 11: tidak butuh Zig, zip rilis tetap
  jadi tanpa VertoExplorerMenu.dll/.msix. Installer di dalam zip tetap
  memasang menu klik kanan klasik; -Win11Menu di sana akan menolak
  dengan jelas karena paketnya tidak disertakan.

.PARAMETER DryRun
  Hanya periksa prasyarat dan cetak rencana (path, langkah, perintah
  anak). Tidak publish, tidak menulis file apa pun.

.EXAMPLE
  pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1 -DryRun
  pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1
  pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1 -Version 1.0.0
  pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1 -SkipWin11Menu
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$OutputRoot,
    [switch]$SkipWin11Menu,
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) {
    throw "Butuh PowerShell 7 (pwsh), sekarang $($PSVersionTable.PSVersion). Jalankan: pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1"
}
if ($Version -notmatch '^\d+\.\d+(\.\d+)?$') {
    throw "Versi tidak valid: '$Version'. Pakai bentuk 1.0 atau 1.0.0."
}
$label = ($Version -split '\.')[0..1] -join '.'
$releaseName = "Verto-$label-win-x64"
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $OutputRoot) { $OutputRoot = Join-Path $root 'Releases' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$work = Join-Path $OutputRoot "$releaseName-work"
$publishRoot = Join-Path $work 'publish'
$publishDir = Join-Path $publishRoot $releaseName
$explorerDir = Join-Path $work 'verto-explorer-menu'
$bundleRoot = Join-Path $work 'bundle'
$bundleSetup = Join-Path $bundleRoot "$releaseName-Setup"
$bundleFinal = Join-Path $bundleRoot $releaseName
$zip = Join-Path $OutputRoot "$releaseName.zip"
$zipSums = "$zip.sha256"

function Resolve-SourceFile([string]$plain, [string]$newName) {
    # File .new adalah kandidat rename yang belum diaktifkan; nama polos
    # menang bila sudah diaktifkan. Keduanya tidak ada = berhenti.
    $plainPath = Join-Path $PSScriptRoot $plain
    if (Test-Path -LiteralPath $plainPath) { return $plainPath }
    $newPath = Join-Path $PSScriptRoot $newName
    if (Test-Path -LiteralPath $newPath) { return $newPath }
    throw "Tidak ketemu: $plainPath maupun $newPath"
}

$publishScript = Resolve-SourceFile 'verto-publish.ps1' 'verto-publish.ps1.new'
$explorerScript = Resolve-SourceFile 'verto-build-explorer-menu.ps1' 'verto-build-explorer-menu.ps1.new'
$bundleScript = Resolve-SourceFile 'verto-build-installer.ps1' 'verto-build-installer.ps1.new'

# Periksa semua prasyarat dan tabrakan nama SEBELUM publish dimulai,
# supaya kegagalan murah tidak ditemukan sesudah publish yang lama.
foreach ($existing in @($zip, $zipSums, $work)) {
    if (Test-Path -LiteralPath $existing) {
        throw "Sudah ada: $existing`nSkrip ini tidak menimpa atau menghapus apa pun. Pindahkan/ganti nama dulu, atau pakai -OutputRoot lain."
    }
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'dotnet tidak ketemu di PATH. Pasang .NET SDK (lihat global.json) dulu.'
}
$rhwpExe = Join-Path $root 'engines\rhwp\rhwp.exe'
if (-not (Test-Path -LiteralPath $rhwpExe)) {
    throw "engines\rhwp\rhwp.exe tidak ada di clone. Jalankan dulu: pwsh build\fetch-engines.ps1 -Only rhwp"
}
$zigExe = Join-Path $PSScriptRoot '.cache\zig-x86_64-windows-0.16.0\zig.exe'
if (-not $SkipWin11Menu -and -not (Test-Path -LiteralPath $zigExe)) {
    throw "zig.exe tidak ada di $zigExe. Jalankan sekali build/build-explorer-menu.ps1 untuk mengunduh Zig terpin (hasil Filee-nya abaikan). Skrip ini tidak mengunduh apa pun."
}

$pwshExe = (Get-Process -Id $PID).Path
$bundleArgs = @('-Version', $label, '-PublishDir', $publishDir,
    '-OutputRoot', $bundleRoot, '-NoZip')
if ($SkipWin11Menu) { $bundleArgs += '-SkipWin11Menu' }
else { $bundleArgs += @('-ExplorerMenuDir', $explorerDir) }
# Objek, bukan array bersarang: @(@(...)) di PowerShell ter-flatten satu
# tingkat, sehingga langkah pertama terbaca per huruf ("P", "u", ...).
$steps = @(
    [pscustomobject]@{ What = 'Publish paket mandiri win-x64'; Script = $publishScript;
        Args = @('-Version', $Version, '-OutputRoot', $publishRoot) }
)
if (-not $SkipWin11Menu) {
    $steps += [pscustomobject]@{ What = 'Bangun menu Windows 11 (DLL + paket sparse unsigned)';
        Script = $explorerScript; Args = @('-Destination', $explorerDir, '-Version', $Version) }
}
$steps += [pscustomobject]@{ What = 'Bungkus bundle installer per-user';
    Script = $bundleScript; Args = $bundleArgs }

if ($DryRun) {
    Write-Host "[DryRun] Rilis $releaseName (versi aplikasi $Version), tidak ada yang ditulis."
    Write-Host "[DryRun] Folder kerja : $work"
    Write-Host "[DryRun] Zip rilis    : $zip"
    Write-Host "[DryRun] Hash zip     : $zipSums"
    foreach ($step in $steps) {
        Write-Host "[DryRun] $($step.What):"
        Write-Host "           pwsh -ExecutionPolicy Bypass -File $($step.Script) $($step.Args -join ' ')"
    }
    Write-Host '[DryRun] Lalu folder bundle diganti nama jadi nama rilis dan dizip; SHA256SUMS.txt di dalam bundle dibuat langkah 3.'
    Write-Host '[DryRun] Prasyarat lolos: PowerShell 7, dotnet, engines/rhwp, Zig, tidak ada tabrakan nama.'
    return
}

function Invoke-Step([string]$what, [string]$script, [string[]]$arguments) {
    Write-Host "`n== $what =="
    & $pwshExe -NoLogo -NoProfile -ExecutionPolicy Bypass -File $script @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$what gagal, exit code $LASTEXITCODE. Folder kerja dibiarkan untuk diperiksa: $work"
    }
}

New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null
foreach ($step in $steps) { Invoke-Step $step.What $step.Script $step.Args }

# Verifikasi isi bundle sebelum dizip: yang dijanjikan ke pengunduh harus
# benar-benar ada, dan identitas lama tidak boleh ikut.
$requiredFiles = @('Install-Verto.ps1', 'PANDUAN-INSTALL.md', 'SHA256SUMS.txt',
    'app\Verto.exe', 'app\verto-cli.exe',
    'app\engines\rhwp\rhwp.exe', 'app\LICENSE', 'app\THIRD-PARTY-NOTICES.md')
if (-not $SkipWin11Menu) {
    $requiredFiles += @('app\VertoExplorerMenu.dll', 'app\VertoExplorerMenu.msix')
}
foreach ($required in $requiredFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $bundleSetup $required))) {
        throw "Bundle tidak lengkap, hilang: $required (di $bundleSetup). Zip tidak dibuat."
    }
}
foreach ($forbidden in @('app\Filee.exe', 'app\Juanvert.exe', 'app\juanvert-cli.exe',
        'app\JuanvertExplorerMenu.dll', 'app\JuanvertExplorerMenu.msix',
        'app\filee.portable', 'app\uninstall.exe')) {
    if (Test-Path -LiteralPath (Join-Path $bundleSetup $forbidden)) {
        throw "Bundle mengandung $forbidden (identitas Filee asli/Juanvert lama). Zip tidak dibuat."
    }
}

Write-Host "`n== Zip rilis =="
Rename-Item -LiteralPath $bundleSetup -NewName $releaseName
Compress-Archive -LiteralPath $bundleFinal -DestinationPath $zip
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $zipSums -Encoding ascii -Value "$zipHash  $releaseName.zip"
$zipSize = (Get-Item -LiteralPath $zip).Length
Write-Host ("Zip rilis : {0}  ({1:N1} MB)" -f $zip, ($zipSize / 1MB))
Write-Host "SHA-256   : $zipHash"
Write-Host "Hash file : $zipSums (terbitkan di samping zip)"
Write-Warning 'Zip ini UNSIGNED. SmartScreen dapat memperingatkan (Unknown publisher) dan Smart App Control dapat memblokir sesudah diunduh. Jangan janjikan sebaliknya; PANDUAN-INSTALL.md di dalam zip menjelaskannya ke pengguna.'
Write-Host @"

Isi zip: folder $releaseName berisi Install-Verto.ps1, PANDUAN-INSTALL.md,
VERTO-INSTALLER.md, SHA256SUMS.txt, dan payload app\.
Folder kerja dibiarkan untuk diperiksa (hapus manual bila tidak perlu):
  $work

Uji sebelum dibagikan (ekstrak zip ke folder lain dulu, lalu):
  pwsh -ExecutionPolicy Bypass -File .\$releaseName\Install-Verto.ps1 -DryRun
Pasang per-user di PC pengguna (tanpa admin, tanpa UAC):
  pwsh -ExecutionPolicy Bypass -File .\$releaseName\Install-Verto.ps1
Menu tingkat atas Windows 11 adalah langkah terpisah (satu UAC):
  pwsh -ExecutionPolicy Bypass -File .\$releaseName\Install-Verto.ps1 -Win11Menu
"@
