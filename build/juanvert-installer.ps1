<#
.SYNOPSIS
  Juanvert: installer per-user tanpa admin dan tanpa signing berbayar.

.DESCRIPTION
  Memasang paket Juanvert (folder hasil juanvert-publish.ps1, biasanya folder
  app\ di samping skrip ini di dalam bundle installer) ke
  %LocalAppData%\Programs\Juanvert, lalu mendaftarkan integrasi per-user:
    - shortcut Start Menu + Send To (Desktop hanya dengan -DesktopIcon)
    - verb klik kanan klasik HKCU\Software\Classes\*\shell\Juanvert
      (muncul di "Show more options" Windows 11)
    - entri uninstall HKCU\...\Uninstall\Juanvert (nama polos, BUKAN GUID
      Filee asli, jadi tidak pernah menimpa entri Filee)
    - Run\Juanvert hanya dengan -Startup
    - menu tingkat atas Windows 11 hanya dengan -Win11Menu: mendaftarkan
      paket sparse unsigned Juanvert.ExplorerMenu (identitas baru, CLSID
      baru) dengan external location = folder install. Windows memasang
      paket unsigned berisi executable untuk SEMUA user, jadi langkah ini
      saja yang meminta satu prompt UAC. Tanpa -Win11Menu tidak ada UAC,
      tidak ada admin, tidak ada yang ditulis di luar profil user ini.

  Keamanan terhadap instalasi portable yang sedang jalan:
    - Menolak jalan bila Juanvert.exe dari folder tujuan sedang berjalan
      (termasuk di tray). Skrip tidak pernah membunuh proses.
    - Payload diverifikasi dulu (file wajib ada, identitas Filee asli tidak
      ada, SHA256SUMS.txt dicek bila disertakan).
    - Payload disalin ke folder staging saudara, baru ditukar: folder lama
      diganti nama jadi Juanvert.backup-<timestamp> (tidak dihapus kecuali
      -DeleteBackupAfterSuccess), staging diganti nama jadi folder install.
      Bila tukar gagal di tengah, folder lama dikembalikan (rollback).
    - Data %APPDATA%\Juanvert tidak pernah disentuh, termasuk saat -Remove.
    - Folder tujuan yang berisi Filee.exe/FileeExplorerMenu.msix ditolak:
      itu folder Filee asli, bukan Juanvert.

  Tanpa signing berbayar berarti: file ini dan Juanvert.exe tidak
  bertanda tangan Authenticode. Bila bundle diunduh dari internet, Windows
  SmartScreen dapat menampilkan "Windows protected your PC / Unknown
  publisher" dan Smart App Control dapat memblokir. Itu batas jujur jalur
  gratis ini, bukan sesuatu yang bisa diakali skrip. Sertifikat self-signed
  TIDAK mengubah perilaku SmartScreen. Lihat docs/JUANVERT-INSTALLER.md.new.

.EXAMPLE
  pwsh -ExecutionPolicy Bypass -File .\Install-Juanvert.ps1 -DryRun
  pwsh -ExecutionPolicy Bypass -File .\Install-Juanvert.ps1
  pwsh -ExecutionPolicy Bypass -File .\Install-Juanvert.ps1 -Win11Menu -DesktopIcon
  pwsh -ExecutionPolicy Bypass -File .\Install-Juanvert.ps1 -Remove
#>
[CmdletBinding()]
param(
    [string]$PayloadDir,
    [string]$InstallDir = (Join-Path $env:LocalAppData 'Programs\Juanvert'),
    [string]$Version = '1.0.0',
    [switch]$DesktopIcon,
    [switch]$Startup,
    [switch]$Win11Menu,
    [switch]$Remove,
    [switch]$DryRun,
    [switch]$DeleteBackupAfterSuccess
)

$ErrorActionPreference = 'Stop'
$label = 'Konversi dengan Juanvert'
$packageName = 'Juanvert.ExplorerMenu'
$verbKey = 'HKCU:\Software\Classes\*\shell\Juanvert'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Juanvert'
$sendTo = Join-Path ([Environment]::GetFolderPath('SendTo')) 'Juanvert.lnk'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Juanvert.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Juanvert.lnk'
$titleFile = Join-Path $env:APPDATA 'Juanvert\explorer-menu.txt'
$InstallDir = [IO.Path]::GetFullPath($InstallDir)
$exe = Join-Path $InstallDir 'Juanvert.exe'

function Quote-Single([string]$value) { "'" + $value.Replace("'", "''") + "'" }

function Assert-InstallDirSafe {
    $root = [IO.Path]::GetPathRoot($InstallDir)
    if ($InstallDir.TrimEnd('\') -eq $root.TrimEnd('\')) { throw "Folder install tidak boleh root drive: $InstallDir" }
    if ($InstallDir -like "$env:ProgramFiles*" -or $InstallDir -like "${env:ProgramFiles(x86)}*") {
        throw "Installer ini per-user dan menolak Program Files: $InstallDir. Pakai folder di profil user, misalnya %LocalAppData%\Programs\Juanvert."
    }
    if (Test-Path -LiteralPath (Join-Path $InstallDir 'Filee.exe')) {
        throw "Folder tujuan berisi Filee.exe: $InstallDir. Itu instalasi Filee asli, installer Juanvert menolak menyentuhnya."
    }
    if (Test-Path -LiteralPath (Join-Path $InstallDir 'FileeExplorerMenu.msix')) {
        throw "Folder tujuan berisi FileeExplorerMenu.msix: $InstallDir. Itu identitas Filee asli, installer Juanvert menolak menyentuhnya."
    }
}

function Assert-NotRunning {
    foreach ($process in @(Get-Process -Name 'Juanvert' -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $process.Path } catch { $path = $null }
        if (-not $path -or $path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Juanvert sedang berjalan (PID $($process.Id)). Tutup dulu dari jendela/tray, lalu jalankan lagi. Installer tidak membunuh proses dan tidak menimpa file yang sedang dipakai."
        }
    }
}

function New-Shortcut([string]$path, [string]$arguments) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($path)
    $shortcut.TargetPath = $exe
    $shortcut.Arguments = $arguments
    $shortcut.WorkingDirectory = $InstallDir
    $shortcut.IconLocation = "$exe,0"
    $shortcut.Description = $label
    $shortcut.Save()
}

function Remove-Win11Package {
    $packages = @(Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue)
    if ($packages.Count -eq 0) { Write-Host "Paket menu Windows 11 $packageName tidak terdaftar untuk user ini."; return }
    try {
        $packages | Remove-AppxPackage -ErrorAction Stop
        Write-Host "Paket menu Windows 11 dilepas: $packageName"
    }
    catch {
        Write-Warning "Paket $packageName belum bisa dilepas tanpa admin (paket unsigned terpasang untuk semua user). Jalankan di PowerShell sebagai administrator: Get-AppxPackage -Name $packageName -AllUsers | Remove-AppxPackage -AllUsers"
    }
}

function Register-Win11Package {
    $build = [Environment]::OSVersion.Version.Build
    if ($build -lt 22000) { throw "Menu tingkat atas butuh Windows 11 (build 22000+); build sekarang $build. Menu klasik tetap terpasang." }
    foreach ($name in @('JuanvertExplorerMenu.dll', 'JuanvertExplorerMenu.msix')) {
        if (-not (Test-Path -LiteralPath (Join-Path $InstallDir $name))) {
            throw "$name tidak ada di $InstallDir. Bangun dulu dengan build/juanvert-build-explorer-menu.ps1(.new) dan sertakan hasilnya di bundle, atau pasang tanpa -Win11Menu."
        }
    }
    $fileePackage = @(Get-AppxPackage -Name 'Filee.ExplorerMenu' -ErrorAction SilentlyContinue)
    if ($fileePackage.Count -gt 0) {
        Write-Warning 'Paket Filee.ExplorerMenu masih terdaftar. Installer Juanvert tidak menyentuhnya; menu Filee dan Juanvert bisa muncul berdampingan sampai paket Filee dilepas manual.'
    }
    # Judul menu: DLL menyembunyikan entri bila file ini tidak ada.
    New-Item -ItemType Directory -Force -Path (Split-Path $titleFile) | Out-Null
    Set-Content -LiteralPath $titleFile -Value $label -Encoding utf8NoBOM
    $msix = Join-Path $InstallDir 'JuanvertExplorerMenu.msix'
    $script = Join-Path $env:TEMP ("juanvert-register-{0}.ps1" -f [guid]::NewGuid().ToString('N'))
    $body = "`$ErrorActionPreference = 'Stop'`r`nAdd-AppxPackage -Path $(Quote-Single $msix) -ExternalLocation $(Quote-Single $InstallDir) -AllowUnsigned -ForceUpdateFromAnyVersion`r`n"
    Set-Content -LiteralPath $script -Value $body -Encoding utf8NoBOM
    try {
        Write-Host 'Mendaftarkan menu Windows 11 (satu prompt UAC; paket unsigned dipasang Windows untuk semua user)...'
        $powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $process = Start-Process -FilePath $powershell -Verb RunAs -Wait -PassThru -ArgumentList @(
            '-NoLogo', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$script`"")
        if ($process.ExitCode -ne 0) { throw "Registrasi paket menu gagal, exit code $($process.ExitCode). Aplikasi dan menu klasik tetap terpasang." }
    }
    finally { Remove-Item -LiteralPath $script -ErrorAction SilentlyContinue }
    $registered = @(Get-AppxPackage -Name $packageName -ErrorAction SilentlyContinue)
    if ($registered.Count -eq 0) {
        throw "Windows menerima paket, tapi $packageName tidak terdaftar untuk user ini (mungkin UAC memakai akun admin lain). Menu tingkat atas belum aktif; aplikasi dan menu klasik tetap terpasang."
    }
    Write-Host "Menu Windows 11 terdaftar: $($registered[0].PackageFullName) -> $InstallDir"
    Write-Host 'Bila entri belum muncul, restart File Explorer atau sign out/in sekali (DLL lama bisa masih termuat di explorer.exe).'
}

Assert-InstallDirSafe

if ($Remove) {
    Assert-NotRunning
    if ($DryRun) {
        Write-Host "[DryRun] Akan melepas integrasi Juanvert dan mengganti nama $InstallDir jadi folder .removed-<timestamp> (tidak dihapus permanen). Data %APPDATA%\Juanvert tidak disentuh."
        return
    }
    Remove-Win11Package
    $command = (Get-ItemProperty -LiteralPath "$verbKey\command" -ErrorAction SilentlyContinue).'(default)'
    if ($command -match 'Juanvert\.exe') { Remove-Item -LiteralPath $verbKey -Recurse -Force; Write-Host "Dihapus: $verbKey" }
    $runValue = (Get-ItemProperty -LiteralPath $runKey -Name 'Juanvert' -ErrorAction SilentlyContinue).Juanvert
    if ($runValue -match 'Juanvert\.exe') { Remove-ItemProperty -LiteralPath $runKey -Name 'Juanvert'; Write-Host 'Dihapus: Run\Juanvert' }
    foreach ($link in @($sendTo, $startMenu, $desktop)) {
        if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link; Write-Host "Dihapus: $link" }
    }
    if (Test-Path -LiteralPath $uninstallKey) { Remove-Item -LiteralPath $uninstallKey -Recurse -Force; Write-Host "Dihapus: $uninstallKey" }
    if ((Test-Path -LiteralPath $titleFile) -and ((Get-Content -LiteralPath $titleFile -TotalCount 1) -eq $label)) {
        Remove-Item -LiteralPath $titleFile; Write-Host "Dihapus: $titleFile"
    }
    if (Test-Path -LiteralPath $InstallDir) {
        $removed = "$InstallDir.removed-" + (Get-Date -Format 'yyyyMMdd-HHmmss')
        Rename-Item -LiteralPath $InstallDir -NewName (Split-Path $removed -Leaf)
        Write-Host "Folder aplikasi dipindah (bukan dihapus): $removed"
        Write-Host 'Hapus folder itu manual bila sudah yakin. Folder backup .backup-* juga tidak disentuh.'
    }
    Write-Host 'Juanvert dilepas. Data %APPDATA%\Juanvert tidak disentuh.'
    return
}

# --- Validasi payload (read-only, juga jalan saat -DryRun) ---
if (-not $PayloadDir) { $PayloadDir = Join-Path $PSScriptRoot 'app' }
$PayloadDir = [IO.Path]::GetFullPath($PayloadDir)
if (-not (Test-Path -LiteralPath (Join-Path $PayloadDir 'Juanvert.exe'))) {
    throw "Payload tidak valid, Juanvert.exe tidak ada di $PayloadDir. Jalankan skrip ini dari bundle installer (folder app\ di sampingnya) atau pakai -PayloadDir <folder hasil juanvert-publish.ps1>."
}
foreach ($forbidden in @('Filee.exe', 'FileeExplorerMenu.dll', 'FileeExplorerMenu.msix', 'filee.portable', 'uninstall.exe')) {
    if (Test-Path -LiteralPath (Join-Path $PayloadDir $forbidden)) {
        throw "Payload mengandung $forbidden. Itu penanda Filee asli/portable upstream; bundle Juanvert harus bersih dari file itu. Berhenti."
    }
}
foreach ($required in @('Filee.dll', 'Filee.deps.json', 'Filee.runtimeconfig.json', 'engines\rhwp\rhwp.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PayloadDir $required))) { throw "Payload tidak lengkap, hilang: $required" }
}
if ($Win11Menu) {
    foreach ($required in @('JuanvertExplorerMenu.dll', 'JuanvertExplorerMenu.msix')) {
        if (-not (Test-Path -LiteralPath (Join-Path $PayloadDir $required))) {
            throw "-Win11Menu butuh $required di payload. Bangun dengan build/juanvert-build-explorer-menu.ps1(.new), atau pasang tanpa -Win11Menu."
        }
    }
}
$sumsPath = @((Join-Path $PayloadDir 'SHA256SUMS.txt'), (Join-Path (Split-Path $PayloadDir) 'SHA256SUMS.txt')) |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if ($sumsPath) {
    $checked = 0
    foreach ($line in Get-Content -LiteralPath $sumsPath) {
        if ($line -notmatch '^([0-9a-fA-F]{64})\s+\*?(.+)$') { continue }
        $expected = $Matches[1].ToLowerInvariant()
        $relative = $Matches[2].Trim().Replace('/', '\')
        if ($relative.StartsWith('app\')) { $relative = $relative.Substring(4) }
        $file = Join-Path $PayloadDir $relative
        if (-not (Test-Path -LiteralPath $file)) { throw "SHA256SUMS menyebut file yang hilang: $relative" }
        $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { throw "SHA-256 tidak cocok untuk $relative. Payload rusak/berubah; jangan pasang." }
        $checked++
    }
    Write-Host "SHA-256 terverifikasi: $checked file ($sumsPath)"
}
else {
    Write-Warning 'SHA256SUMS.txt tidak disertakan; integritas payload tidak terverifikasi kriptografis.'
}

Assert-NotRunning
if ($DryRun) {
    Write-Host "[DryRun] Payload : $PayloadDir"
    Write-Host "[DryRun] Tujuan  : $InstallDir (folder lama jadi .backup-<timestamp>, tidak dihapus)"
    Write-Host "[DryRun] Integrasi: Start Menu, Send To, verb klasik Juanvert, entri uninstall HKCU$(if ($DesktopIcon) { ', Desktop' })$(if ($Startup) { ', Run\Juanvert' })"
    Write-Host "[DryRun] Menu Windows 11: $(if ($Win11Menu) { 'daftar paket Juanvert.ExplorerMenu (satu UAC)' } else { 'tidak didaftarkan' })"
    Write-Host '[DryRun] Tidak ada yang ditulis.'
    return
}

# --- Staging lalu tukar folder (rollback bila tukar gagal) ---
$parent = Split-Path $InstallDir
New-Item -ItemType Directory -Force -Path $parent | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$staging = "$InstallDir.staging-$stamp"
$backup = "$InstallDir.backup-$stamp"
if ((Test-Path -LiteralPath $staging) -or (Test-Path -LiteralPath $backup)) { throw "Folder staging/backup sudah ada ($staging / $backup). Periksa manual, installer tidak menimpa." }
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    Copy-Item -Path (Join-Path $PayloadDir '*') -Destination $staging -Recurse -Force
    if (-not $PSCommandPath) { throw 'Installer harus dijalankan sebagai file .ps1 (untuk menyalin dirinya jadi uninstaller).' }
    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $staging 'juanvert-uninstall.ps1') -Force
    if (-not (Test-Path -LiteralPath (Join-Path $staging 'Juanvert.exe'))) { throw 'Staging tidak lengkap: Juanvert.exe hilang sesudah salin.' }
}
catch {
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    throw
}
$hadPrevious = Test-Path -LiteralPath $InstallDir
try {
    if ($hadPrevious) { Rename-Item -LiteralPath $InstallDir -NewName (Split-Path $backup -Leaf) }
    Rename-Item -LiteralPath $staging -NewName (Split-Path $InstallDir -Leaf)
}
catch {
    if ($hadPrevious -and -not (Test-Path -LiteralPath $InstallDir) -and (Test-Path -LiteralPath $backup)) {
        Rename-Item -LiteralPath $backup -NewName (Split-Path $InstallDir -Leaf)
        Write-Warning "Tukar folder gagal, instalasi lama dikembalikan dari $backup. Penyebab umum: DLL menu masih termuat di explorer.exe; restart Explorer/sign out lalu coba lagi."
    }
    Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue
    throw
}
Write-Host "Terpasang: $InstallDir"
if ($hadPrevious) { Write-Host "Instalasi sebelumnya disimpan di: $backup (rollback: tutup Juanvert, ganti nama folder sekarang, kembalikan nama folder backup)" }

# --- Integrasi per-user (hanya entri bernama Juanvert) ---
New-Item -Path "$verbKey\command" -Force | Out-Null
Set-ItemProperty -LiteralPath $verbKey -Name 'MUIVerb' -Value $label
Set-ItemProperty -LiteralPath $verbKey -Name 'Icon' -Value "`"$exe`",0"
Set-ItemProperty -LiteralPath $verbKey -Name 'MultiSelectModel' -Value 'Player'
Set-ItemProperty -LiteralPath "$verbKey\command" -Name '(default)' -Value "`"$exe`" --convert `"%1`""
New-Shortcut $sendTo '--convert'
New-Shortcut $startMenu ''
if ($DesktopIcon) { New-Shortcut $desktop '' }
if ($Startup) { Set-ItemProperty -LiteralPath $runKey -Name 'Juanvert' -Value "`"$exe`" --background" }

$sizeKb = [int](((Get-ChildItem -LiteralPath $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum) / 1KB)
$powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
New-Item -Path $uninstallKey -Force | Out-Null
Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayName' -Value 'Juanvert'
Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayVersion' -Value $Version
Set-ItemProperty -LiteralPath $uninstallKey -Name 'Publisher' -Value 'Juanvert'
Set-ItemProperty -LiteralPath $uninstallKey -Name 'InstallLocation' -Value $InstallDir
Set-ItemProperty -LiteralPath $uninstallKey -Name 'DisplayIcon' -Value "`"$exe`",0"
Set-ItemProperty -LiteralPath $uninstallKey -Name 'UninstallString' -Value "`"$powershell`" -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\juanvert-uninstall.ps1`" -Remove -InstallDir `"$InstallDir`""
Set-ItemProperty -LiteralPath $uninstallKey -Name 'NoModify' -Value 1 -Type DWord
Set-ItemProperty -LiteralPath $uninstallKey -Name 'NoRepair' -Value 1 -Type DWord
Set-ItemProperty -LiteralPath $uninstallKey -Name 'EstimatedSize' -Value $sizeKb -Type DWord
Write-Host 'Integrasi per-user selesai: Start Menu, Send To, menu klasik, entri uninstall.'

if ($Win11Menu) { Register-Win11Package }

if ($DeleteBackupAfterSuccess -and $hadPrevious -and (Test-Path -LiteralPath (Join-Path $backup 'Juanvert.exe'))) {
    Remove-Item -LiteralPath $backup -Recurse -Force
    Write-Host "Backup lama dihapus atas permintaan eksplisit: $backup"
}
Write-Host "Selesai. Jalankan dari Start Menu: Juanvert. Registrasi Filee asli tidak disentuh."
