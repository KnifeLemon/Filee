<#
.SYNOPSIS
  Verto: bungkus paket publish + menu Windows 11 jadi bundle installer
  per-user (zip) tanpa signing berbayar.

.DESCRIPTION
  Mengambil folder hasil build/verto-publish.ps1 (default
  Releases/Verto-1.0-win-x64) dan hasil build/verto-build-explorer-
  menu.ps1(.new) (default build/.cache/verto-explorer-menu), lalu membuat:

    Releases/Verto-<Version>-win-x64-Setup/
      Install-Verto.ps1     (dari build/verto-installer.ps1(.new))
      PANDUAN-INSTALL.md    (panduan singkat untuk pengguna, dibuat skrip
                             ini; termasuk batas SmartScreen unsigned dan
                             menu Win11 -Win11Menu sebagai langkah UAC
                             terpisah)
      VERTO-INSTALLER.md    (dari docs/VERTO-INSTALLER.md(.new), bila ada)
      SHA256SUMS.txt        (hash semua file bundle selain dirinya,
                             jalur relatif terhadap folder bundle)
      app/                  (payload: Verto.exe, DLL, engines,
                             VertoExplorerMenu.dll/.msix)
    Releases/Verto-<Version>-win-x64-Setup.zip

  Untuk zip rilis publik satu perintah (publish + menu + bundle +
  Verto-1.0-win-x64.zip) pakai build/verto-release.ps1; skrip ini hanya
  langkah membungkusnya dan tetap bisa dipakai sendiri.

  Skrip ini hanya MEMBUNGKUS. Ia tidak publish ulang, tidak memasang, tidak
  mendaftarkan paket, dan tidak menandatangani apa pun. Bundle dan isinya
  unsigned: SmartScreen/Smart App Control dapat memperingatkan atau
  memblokir bila bundle diunduh dari internet. Itu batas jalur gratis;
  SHA256SUMS hanya membuktikan file sama dengan yang dibungkus di PC ini,
  bukan identitas penerbit. Lihat docs/VERTO-INSTALLER.md.

  Penolakan keras: payload berisi Filee.exe, FileeExplorerMenu.*,
  Juanvert.exe, JuanvertExplorerMenu.* (identitas lama sebelum rename),
  filee.portable, atau uninstall.exe (penanda Filee asli/portable upstream);
  folder bundle/zip tujuan sudah ada (tidak ditimpa, tidak dihapus).

.EXAMPLE
  pwsh -ExecutionPolicy Bypass -File build/verto-build-installer.ps1.new
  pwsh -ExecutionPolicy Bypass -File build/verto-build-installer.ps1.new -Version 1.0.0 -PublishDir Releases/Verto-1.0-win-x64
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$PublishDir,
    [string]$ExplorerMenuDir,
    [string]$OutputRoot,
    [switch]$SkipWin11Menu,
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) {
    throw "Butuh PowerShell 7 (pwsh), sekarang $($PSVersionTable.PSVersion). Jalankan dengan pwsh -ExecutionPolicy Bypass -File build/verto-build-installer.ps1"
}
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $PublishDir) { $PublishDir = Join-Path $root 'Releases\Verto-1.0-win-x64' }
if (-not $ExplorerMenuDir) { $ExplorerMenuDir = Join-Path $PSScriptRoot '.cache\verto-explorer-menu' }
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

if (-not (Test-Path -LiteralPath (Join-Path $PublishDir 'Verto.exe'))) {
    throw "Folder publish tidak valid, Verto.exe tidak ada di $PublishDir. Jalankan dulu build/verto-publish.ps1 atau arahkan -PublishDir."
}
foreach ($forbidden in @('Filee.exe', 'FileeExplorerMenu.dll', 'FileeExplorerMenu.msix', 'Juanvert.exe', 'juanvert-cli.exe', 'JuanvertExplorerMenu.dll', 'JuanvertExplorerMenu.msix', 'filee.portable', 'uninstall.exe')) {
    if (Test-Path -LiteralPath (Join-Path $PublishDir $forbidden)) {
        throw "Folder publish mengandung $forbidden (penanda Filee asli/portable upstream atau identitas Juanvert lama). Bundle Verto menolak membungkusnya."
    }
}
foreach ($required in $(if ($SkipWin11Menu) { @() } else { @('VertoExplorerMenu.dll', 'VertoExplorerMenu.msix') })) {
    if (-not (Test-Path -LiteralPath (Join-Path $ExplorerMenuDir $required))) {
        throw "$required tidak ada di $ExplorerMenuDir. Jalankan dulu build/verto-build-explorer-menu.ps1(.new)."
    }
}
$installerSource = Resolve-SourceFile $PSScriptRoot 'verto-installer.ps1' 'verto-installer.ps1.new'
$docsSource = $null
try { $docsSource = Resolve-SourceFile (Join-Path $root 'docs') 'VERTO-INSTALLER.md' 'VERTO-INSTALLER.md.new' }
catch { Write-Warning 'docs/VERTO-INSTALLER.md(.new) tidak ada; bundle dibuat tanpa dokumentasi installer.' }

New-Item -ItemType Directory -Force -Path $OutputRoot | Out-Null
$bundle = Join-Path $OutputRoot "Verto-$Version-win-x64-Setup"
$zip = "$bundle.zip"
if (Test-Path -LiteralPath $bundle) { throw "Folder bundle sudah ada: $bundle. Pindahkan/ganti nama dulu; skrip ini tidak menimpa atau menghapus." }
if (-not $NoZip -and (Test-Path -LiteralPath $zip)) { throw "Zip sudah ada: $zip. Pindahkan/ganti nama dulu; skrip ini tidak menimpa atau menghapus." }

$appDir = Join-Path $bundle 'app'
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
Copy-Item -Path (Join-Path $PublishDir '*') -Destination $appDir -Recurse -Force
if (-not $SkipWin11Menu) {
    Copy-Item -LiteralPath (Join-Path $ExplorerMenuDir 'VertoExplorerMenu.dll') -Destination $appDir -Force
    Copy-Item -LiteralPath (Join-Path $ExplorerMenuDir 'VertoExplorerMenu.msix') -Destination $appDir -Force
}
Copy-Item -LiteralPath $installerSource -Destination (Join-Path $bundle 'Install-Verto.ps1') -Force
if ($docsSource) { Copy-Item -LiteralPath $docsSource -Destination (Join-Path $bundle 'VERTO-INSTALLER.md') -Force }

# Panduan singkat untuk pengguna akhir, dibuat di sini supaya setiap
# bundle selalu membawanya (bukan bergantung file docs terpisah).
$panduan = @"
# Panduan install Verto $Version (Windows x64)

Verto adalah converter file yang berjalan lokal dan offline. File kamu
tidak diunggah ke server mana pun.

## Syarat

- Windows 10/11 x64. Paket ini self-contained, tidak perlu memasang .NET.
- PowerShell 7 (perintah ``pwsh``) untuk menjalankan installer.
- Model hapus background AI (RMBG-1.4) tidak ikut di zip ini. Fitur itu
  mengunduh modelnya sendiri (sekitar 168 MB) hanya sesudah persetujuan
  eksplisit di dalam aplikasi.

## Isi zip

- ``Install-Verto.ps1``: installer per-user.
- ``PANDUAN-INSTALL.md``: file ini.
- ``VERTO-INSTALLER.md``: dokumentasi installer lengkap.
- ``SHA256SUMS.txt``: hash SHA-256 semua file bundle selain dirinya.
  Installer memeriksanya sebelum memasang; payload yang rusak atau
  berubah ditolak.
- ``app\``: aplikasi Verto dan engine-nya.

## Pasang (per-user, tanpa admin, tanpa UAC)

1. Ekstrak zip ke folder mana pun. Jangan jalankan installer dari dalam
   zip yang belum diekstrak.
2. Tutup Verto (dan Juanvert lama, bila ada) dari jendela dan tray.
3. Buka PowerShell 7 di folder hasil ekstrak, lalu jalankan:

   ``````powershell
   pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1 -DryRun
   pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1
   ``````

   ``-DryRun`` hanya mencetak rencana, tidak mengubah apa pun. Perintah
   kedua memasang Verto ke ``%LocalAppData%\Programs\Verto``, membuat
   shortcut Start Menu dan Send To, menu klik kanan klasik (di Windows
   11 muncul di Show more options), dan entri uninstall sendiri.
   Instalasi Verto sebelumnya disimpan sebagai folder
   ``Verto.backup-<timestamp>``, tidak dihapus. Instalasi Juanvert lama
   (nama Verto sebelumnya) dibersihkan entrinya dan foldernya disimpan
   sebagai ``Juanvert.backup-<timestamp>``. Data di ``%APPDATA%`` tidak
   dipindah dan tidak dihapus installer.

Opsi lain: ``-DesktopIcon`` untuk ikon Desktop, ``-Startup`` untuk jalan
saat sign in.

## Menu tingkat atas Windows 11 (langkah terpisah, satu UAC)

Menu klik kanan tingkat atas Windows 11 butuh paket identitas sparse.
Paket Verto tidak bertanda tangan, dan Windows memasang paket unsigned
berisi executable untuk semua user, jadi langkah ini saja yang meminta
satu prompt UAC (admin). Ini terpisah dari pemasangan biasa di atas,
boleh dilewati, dan update aplikasi berikutnya tidak butuh UAC lagi:

``````powershell
pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1 -Win11Menu
``````

Bila entri Konversi dengan Verto belum muncul di menu tingkat atas,
restart File Explorer atau sign out/in sekali.

## Peringatan SmartScreen: baca sebelum lanjut

Verto tidak ditandatangani sertifikat code-signing berbayar. Jujur saja
konsekuensinya:

- Bila zip ini diunduh dari internet, Windows SmartScreen dapat
  menampilkan Windows protected your PC / Unknown publisher. Itu wajar
  untuk aplikasi unsigned, dan tombol More info lalu Run anyway hanya
  boleh diklik bila zip ini kamu peroleh dari sumber yang benar-benar
  kamu percaya.
- Smart App Control di Windows 11 dapat memblokir aplikasi unsigned
  tanpa tombol Run anyway. Installer tidak bisa dan tidak akan
  mengakali itu.
- ``SHA256SUMS.txt`` dan file ``.sha256`` di samping zip hanya
  membuktikan file sama persis dengan yang dibangun pembuatnya, bila
  hash pembandingnya kamu ambil dari saluran yang kamu percaya. Itu
  bukan bukti identitas penerbit dan tidak menghilangkan peringatan.
  Periksa hash zip sebelum ekstrak:

  ``````powershell
  Get-FileHash .\<nama-file-zip-yang-kamu-unduh>.zip -Algorithm SHA256
  ``````

- Skrip PowerShell dari internet dapat terblokir execution policy,
  karena itu perintah di atas memakai ``-ExecutionPolicy Bypass``
  secara eksplisit untuk satu perintah itu saja.

## Copot pemasangan

``````powershell
pwsh -ExecutionPolicy Bypass -File "`$env:LocalAppData\Programs\Verto\verto-uninstall.ps1" -Remove
``````

Folder aplikasi diganti nama jadi ``Verto.removed-<timestamp>``, bukan
dihapus permanen. Data di ``%APPDATA%\Verto`` tetap ada; hapus manual
bila memang mau bersih total.

## Lisensi

Verto berlisensi MIT, lihat ``app\LICENSE`` dan
``app\THIRD-PARTY-NOTICES.md``. Verto adalah fork pribadi dari Filee
karya Myeonggu Kim (KnifeLemon) dan tidak berafiliasi dengan proyek
Filee. Model RMBG-1.4 terpisah, lisensinya non-komersial.
"@
Set-Content -LiteralPath (Join-Path $bundle 'PANDUAN-INSTALL.md') -Value $panduan -Encoding utf8NoBOM

# Hash sesudah semua file bundle final (installer, panduan, docs, dan
# payload app\), jalur relatif terhadap bundle. SHA256SUMS.txt sendiri
# satu-satunya yang tidak dihash. Installer memverifikasi baris app/...
# terhadap folder payload dan baris lain terhadap folder bundle.
$sumsPath = Join-Path $bundle 'SHA256SUMS.txt'
$lines = Get-ChildItem -LiteralPath $bundle -Recurse -File |
    Where-Object { $_.FullName -ne $sumsPath } | Sort-Object FullName | ForEach-Object {
    $relative = $_.FullName.Substring($bundle.Length + 1).Replace('\', '/')
    "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $relative"
}
Set-Content -LiteralPath $sumsPath -Value $lines -Encoding ascii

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
  pwsh -ExecutionPolicy Bypass -File "$bundle\Install-Verto.ps1" -DryRun
Pasang per-user (tutup Verto dan Juanvert lama dulu; entri Juanvert lama
dibersihkan installer, folder Juanvert lama disimpan sebagai backup):
  pwsh -ExecutionPolicy Bypass -File "$bundle\Install-Verto.ps1"
Pasang + menu tingkat atas Windows 11 (satu UAC):
  pwsh -ExecutionPolicy Bypass -File "$bundle\Install-Verto.ps1" -Win11Menu
"@
