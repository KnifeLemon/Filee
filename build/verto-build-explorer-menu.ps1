<#
.SYNOPSIS
  Verto: bangun VertoExplorerMenu.dll + VertoExplorerMenu.msix untuk
  menu klik kanan tingkat atas Windows 11, dengan identitas Verto baru.

.DESCRIPTION
  DLL menu Filee asli (src/Filee.ExplorerMenu/FileeExplorerMenu.c) TIDAK bisa
  dipakai apa adanya untuk Verto: CLSID-nya milik Filee, ia menjalankan
  Filee.exe di samping DLL, dan membaca judul menu dari
  %APPDATA%\Filee\explorer-menu.txt. Skrip ini TIDAK mem-fork file C itu.
  Ia menyalin sumbernya ke build/.cache, menerapkan penggantian identitas
  yang terdaftar eksplisit di bawah (masing-masing wajib ketemu, kalau tidak
  skrip berhenti), memverifikasi tidak ada sisa identitas fungsional Filee,
  lalu mengompilasi dengan resep yang sama seperti build-explorer-menu.ps1
  upstream (Zig, -nostdlib, tanpa C runtime di dalam explorer.exe) dan
  mengepak paket sparse unsigned lewat build/tools/
  make-verto-explorer-package.cs(.new) + manifest
  build/verto-explorer-menu-AppxManifest.xml(.new).

  Identitas Verto (jangan diubah sesudah pernah terdaftar di PC mana pun,
  mengubahnya berarti paket/CLSID lain dan registrasi lama jadi yatim).
  CLSID Verto SENGAJA baru, bukan warisan Juanvert
  (Juanvert.ExplorerMenu / 32E9C8F6-8FD7-4BFB-A06B-3D0F7E9293B5), supaya
  paket lama dan baru tidak berebut CLSID yang sama selama migrasi;
  installer melepas paket Juanvert lama saat memasang Verto:
    Paket  : Verto.ExplorerMenu
    CLSID  : 14F8E9BC-682E-4487-8398-258DA3B7BFAF
    Exe    : Verto.exe (di samping DLL, external location paket)
    Judul  : %APPDATA%\Verto\explorer-menu.txt, baris pertama = judul menu;
             file tidak ada = entri menu disembunyikan DLL.
    Prefix file daftar seleksi besar: Verto-convert- (di %TEMP%).
             CATATAN: app harus menghapus file daftar berprefix
             Verto-convert- (CommandLine.ListFilePrefix), dan idealnya juga
             membersihkan sisa Juanvert-convert-/Filee-convert- lama.
             Membaca daftar tetap jalan; tanpa itu, file daftar seleksi
             sangat besar tertinggal di %TEMP%. Lihat
             docs/VERTO-INSTALLER.md.

  Skrip ini hanya MEMBANGUN file ke folder tujuan. Ia tidak mendaftarkan
  paket, tidak menulis registry, dan tidak menyentuh instalasi Verto
  yang sedang jalan. Registrasi dilakukan installer dengan -Win11Menu
  (satu prompt UAC, paket unsigned berisi executable dipasang untuk semua
  user oleh Windows).

  Zig: memakai toolchain yang sudah diunduh build-explorer-menu.ps1 ke
  build/.cache/zig-x86_64-windows-0.16.0. Skrip ini sengaja tidak mengunduh
  apa pun. Bila Zig belum ada, jalankan sekali build/build-explorer-menu.ps1
  (hasil Filee-nya boleh diabaikan/dihapus) atau arahkan -ZigPath ke zig.exe.

.EXAMPLE
  pwsh -ExecutionPolicy Bypass -File build/verto-build-explorer-menu.ps1.new
  pwsh -ExecutionPolicy Bypass -File build/verto-build-explorer-menu.ps1.new -Force
#>
[CmdletBinding()]
param(
    [string]$Destination,
    [string]$Version = '1.0.0',
    [string]$ZigPath,
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$cache = Join-Path $PSScriptRoot '.cache'
if (-not $Destination) { $Destination = Join-Path $cache 'verto-explorer-menu' }
$work = Join-Path $cache 'verto-explorer-menu-obj'

function Resolve-SourceFile([string]$plain, [string]$newName) {
    # File .new adalah kandidat yang belum diaktifkan Juan; nama polos menang
    # bila Juan sudah mengganti namanya. Keduanya tidak ada = berhenti.
    $plainPath = Join-Path $PSScriptRoot $plain
    if (Test-Path -LiteralPath $plainPath) { return $plainPath }
    $newPath = Join-Path $PSScriptRoot $newName
    if (Test-Path -LiteralPath $newPath) { return $newPath }
    throw "Tidak ketemu: $plainPath maupun $newPath"
}

$manifestSource = Resolve-SourceFile 'verto-explorer-menu-AppxManifest.xml' 'verto-explorer-menu-AppxManifest.xml.new'
$toolSource = Resolve-SourceFile 'tools\make-verto-explorer-package.cs' 'tools\make-verto-explorer-package.cs.new'
$logo = Join-Path $root 'src\Filee.App\Assets\Icons\filee.png'
if (-not (Test-Path -LiteralPath $logo)) { throw "Logo paket tidak ada: $logo" }
$sourceC = Join-Path $root 'src\Filee.ExplorerMenu\FileeExplorerMenu.c'
if (-not (Test-Path -LiteralPath $sourceC)) { throw "Sumber DLL tidak ada: $sourceC" }

if (-not $ZigPath) { $ZigPath = Join-Path $cache 'zig-x86_64-windows-0.16.0\zig.exe' }
if (-not (Test-Path -LiteralPath $ZigPath)) {
    throw "zig.exe tidak ada di $ZigPath. Jalankan sekali build/build-explorer-menu.ps1 untuk mengunduh Zig terpin (hasil Filee-nya abaikan), atau pakai -ZigPath <path zig.exe>. Skrip ini tidak mengunduh apa pun."
}

$dllOut = Join-Path $Destination 'VertoExplorerMenu.dll'
$msixOut = Join-Path $Destination 'VertoExplorerMenu.msix'
if ((Test-Path -LiteralPath $dllOut) -or (Test-Path -LiteralPath $msixOut)) {
    if (-not $Force) { throw "Hasil sudah ada di $Destination. Pakai -Force untuk menimpa folder cache ini (instalasi yang jalan tidak disentuh)." }
}
New-Item -ItemType Directory -Force -Path $Destination, $work | Out-Null

# --- Transformasi identitas: eksplisit, terhitung, gagal keras bila meleset ---
$text = Get-Content -LiteralPath $sourceC -Raw
$replacements = @(
    @('{6DB0E670-807F-4D22-BE3F-20492D0F4AB1}', '{14F8E9BC-682E-4487-8398-258DA3B7BFAF}'),
    @('{0x6db0e670, 0x807f, 0x4d22, {0xbe, 0x3f, 0x20, 0x49, 0x2d, 0x0f, 0x4a, 0xb1}}',
      '{0x14f8e9bc, 0x682e, 0x4487, {0x83, 0x98, 0x25, 0x8d, 0xa3, 0xb7, 0xbf, 0xaf}}'),
    @('Convert with Filee', 'Konversi dengan Verto'),
    @('Filee\\explorer-menu.txt', 'Verto\\explorer-menu.txt'),
    @('Filee-convert-', 'Verto-convert-'),
    @('Filee.exe', 'Verto.exe'),
    @('StartFilee', 'StartVerto'),
    @('%APPDATA%\\Filee', '%APPDATA%\\Verto')
)
foreach ($pair in $replacements) {
    $count = ([regex]::Matches($text, [regex]::Escape($pair[0]))).Count
    if ($count -lt 1) { throw "Penggantian identitas tidak ketemu di sumber DLL: '$($pair[0])'. Sumber upstream berubah; periksa manual, jangan lanjut membabi buta." }
    $text = $text.Replace($pair[0], $pair[1])
    Write-Host ("identitas: {0} -> {1}  ({2}x)" -f $pair[0], $pair[1], $count)
}
foreach ($forbidden in @('6DB0E670', '0x6db0e670', 'Filee.exe', 'Filee\\explorer-menu', 'Filee-convert-', 'Convert with Filee')) {
    if ($text.Contains($forbidden)) { throw "Sisa identitas Filee masih ada di DLL Verto: $forbidden. Berhenti." }
}
foreach ($required in @('14F8E9BC-682E-4487-8398-258DA3B7BFAF', 'Verto.exe', 'Verto\\explorer-menu.txt', 'Konversi dengan Verto')) {
    if (-not $text.Contains($required)) { throw "Identitas Verto hilang dari DLL: $required. Berhenti." }
}
$banner = "// DIBANGKITKAN oleh build/verto-build-explorer-menu.ps1 dari src/Filee.ExplorerMenu/FileeExplorerMenu.c`r`n// dengan penggantian identitas Verto terverifikasi. Jangan edit file hasil ini; edit sumbernya.`r`n"
$genC = Join-Path $work 'VertoExplorerMenu.c'
Set-Content -LiteralPath $genC -Value ($banner + $text) -Encoding utf8NoBOM -NoNewline

$genDef = Join-Path $work 'VertoExplorerMenu.def'
Set-Content -LiteralPath $genDef -Encoding ascii -Value @'
; Exports of the Verto Explorer context-menu COM server.
LIBRARY VertoExplorerMenu
EXPORTS
    DllGetClassObject PRIVATE
    DllCanUnloadNow PRIVATE
'@

$parts = ($Version -split '[-+]')[0].Split('.') + @('0', '0', '0')
$major, $minor, $patch = [int]$parts[0], [int]$parts[1], [int]$parts[2]
$genRc = Join-Path $work 'VertoExplorerMenu.rc'
Set-Content -LiteralPath $genRc -Encoding utf8NoBOM -Value @"
#include <winver.h>
VS_VERSION_INFO VERSIONINFO
FILEVERSION $major, $minor, $patch, 0
PRODUCTVERSION $major, $minor, $patch, 0
FILEFLAGSMASK VS_FFI_FILEFLAGSMASK
FILEFLAGS 0
FILEOS VOS_NT_WINDOWS32
FILETYPE VFT_DLL
FILESUBTYPE VFT2_UNKNOWN
BEGIN
    BLOCK "StringFileInfo"
    BEGIN
        BLOCK "040904B0"
        BEGIN
            VALUE "CompanyName", "Verto"
            VALUE "FileDescription", "Verto File Explorer context menu"
            VALUE "FileVersion", "$Version"
            VALUE "InternalName", "VertoExplorerMenu"
            VALUE "LegalCopyright", "Copyright (c) Filee contributors. MIT License."
            VALUE "OriginalFilename", "VertoExplorerMenu.dll"
            VALUE "ProductName", "Verto"
            VALUE "ProductVersion", "$Version"
        END
    END
    BLOCK "VarFileInfo"
    BEGIN
        VALUE "Translation", 0x0409, 1200
    END
END
"@

# --- Kompilasi: resep sama dengan upstream (x64 saja, Verto win-x64) ---
$env:ZIG_GLOBAL_CACHE_DIR = Join-Path $cache 'zig-cache'
$env:ZIG_LOCAL_CACHE_DIR = Join-Path $cache 'zig-cache'
$zigDir = Split-Path $ZigPath
$dllTmp = Join-Path $work 'VertoExplorerMenu.dll'
Write-Host "build VertoExplorerMenu.dll $Version (x64)"
& $ZigPath cc -target x86_64-windows-gnu -shared -O2 -s -nostdlib -Wall -Wextra -Werror `
    -isystem (Join-Path $zigDir 'lib\libc\include\any-windows-any') `
    $genC $genDef $genRc `
    -lkernel32 -luser32 -lole32 -lshell32 -lshlwapi '-Wl,--entry=DllMain' -o $dllTmp
if ($LASTEXITCODE -ne 0) { throw "zig cc gagal, exit code $LASTEXITCODE" }
Copy-Item -LiteralPath $dllTmp -Destination $dllOut -Force

# --- Paket sparse unsigned: manifest + logo saja, DLL/exe di external location ---
$manifestTmp = Join-Path $work 'AppxManifest.xml'
Copy-Item -LiteralPath $manifestSource -Destination $manifestTmp -Force
$toolTmp = Join-Path $work 'make-verto-explorer-package.cs'
Copy-Item -LiteralPath $toolSource -Destination $toolTmp -Force
Write-Host 'pack VertoExplorerMenu.msix (unsigned)'
& dotnet run $toolTmp -- $Destination $manifestTmp $logo
if ($LASTEXITCODE -ne 0) { throw "make-verto-explorer-package gagal, exit code $LASTEXITCODE" }
if (-not (Test-Path -LiteralPath $msixOut)) { throw "Paket tidak tertulis: $msixOut" }

Write-Host "`nMenu Windows 11 Verto siap di $Destination"
Write-Host 'Belum terdaftar dan belum terpasang. Berikutnya: build/verto-build-installer.ps1(.new), lalu installer -Win11Menu (satu UAC).'
