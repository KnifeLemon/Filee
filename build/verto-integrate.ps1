<#
.SYNOPSIS
  Verto: integrasi Windows per-user (shortcut + menu klik kanan klasik + Send To),
  semuanya bernama Verto, tanpa menyentuh registrasi Filee asli.

.DESCRIPTION
  Hanya menulis entri Verto:
    - HKCU\Software\Classes\*\shell\Verto  (verb klasik, muncul di
      "Show more options" Windows 11; perintah: Verto.exe --convert "%1")
    - Send To\Verto.lnk
    - Start Menu\Programs\Verto.lnk
    - Desktop\Verto.lnk        (hanya dengan -DesktopIcon)
    - Run\Verto = Verto.exe --background   (hanya dengan -Startup)
  Tidak menulis apa pun bernama Filee, tidak butuh admin, tidak mengubah PATH.
  Menu tingkat atas Windows 11 (paket sparse Verto.ExplorerMenu, identitas
  dan CLSID baru) tidak didaftarkan skrip ini: itu verto-installer.ps1
  -Win11Menu (satu UAC). Skrip ini hanya menu klasik + shortcut.

  Migrasi dari Juanvert: sesudah entri Verto tertulis, entri Juanvert lama
  (verb, Run, shortcut Send To/Start Menu/Desktop) dihapus, masing-masing
  hanya bila isinya memang menunjuk Juanvert.exe. Paket menu
  Juanvert.ExplorerMenu dan folder %LocalAppData%\Programs\Juanvert TIDAK
  disentuh skrip ini (paket unsigned bisa butuh admin; folder lama adalah
  backup rollback). Keduanya dibersihkan verto-installer.ps1 saat pasang,
  atau manual mengikuti docs/VERTO-INSTALLER.md. Data %APPDATA%\Juanvert
  dan %APPDATA%\Verto tidak disentuh sama sekali.

  -Remove menghapus hanya entri Verto di atas, dan hanya bila isinya
  memang menunjuk Verto.exe. Folder aplikasi dan data tidak dihapus.

.EXAMPLE
  pwsh build\verto-integrate.ps1
  pwsh build\verto-integrate.ps1 -DesktopIcon -Startup
  pwsh build\verto-integrate.ps1 -Remove
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LocalAppData 'Programs\Verto'),
    [switch]$DesktopIcon,
    [switch]$Startup,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $InstallDir 'Verto.exe'
$verbKey = 'HKCU:\Software\Classes\*\shell\Verto'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$sendTo = Join-Path ([Environment]::GetFolderPath('SendTo')) 'Verto.lnk'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Verto.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Verto.lnk'
$label = 'Konversi dengan Verto'
$legacyVerbKey = 'HKCU:\Software\Classes\*\shell\Juanvert'
$legacyLinks = @(
    (Join-Path ([Environment]::GetFolderPath('SendTo')) 'Juanvert.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Programs')) 'Juanvert.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'Juanvert.lnk')
)

function Remove-LegacyJuanvertEntries {
    # Hanya entri yang terbukti menunjuk Juanvert.exe; yang lain dibiarkan.
    $command = (Get-ItemProperty -LiteralPath "$legacyVerbKey\command" -ErrorAction SilentlyContinue).'(default)'
    if ($command -match 'Juanvert\.exe') {
        Remove-Item -LiteralPath $legacyVerbKey -Recurse -Force
        Write-Host "Migrasi, dihapus: $legacyVerbKey"
    }
    $runValue = (Get-ItemProperty -LiteralPath $runKey -Name 'Juanvert' -ErrorAction SilentlyContinue).Juanvert
    if ($runValue -match 'Juanvert\.exe') {
        Remove-ItemProperty -LiteralPath $runKey -Name 'Juanvert'
        Write-Host 'Migrasi, dihapus: Run\Juanvert'
    }
    $shell = New-Object -ComObject WScript.Shell
    foreach ($link in $legacyLinks) {
        if (-not (Test-Path -LiteralPath $link)) { continue }
        $target = $null
        try { $target = $shell.CreateShortcut($link).TargetPath } catch { $target = $null }
        if ($target -match 'Juanvert\.exe$') {
            Remove-Item -LiteralPath $link
            Write-Host "Migrasi, dihapus: $link"
        }
        else { Write-Warning "Shortcut lama dibiarkan (target bukan Juanvert.exe): $link -> $target" }
    }
    $legacyPackage = @(Get-AppxPackage -Name 'Juanvert.ExplorerMenu' -ErrorAction SilentlyContinue)
    if ($legacyPackage.Count -gt 0) {
        Write-Warning 'Paket menu Juanvert.ExplorerMenu masih terdaftar. Skrip ini tidak melepasnya (bisa butuh admin); verto-installer.ps1 membersihkannya saat pasang, atau lepas manual sebagai administrator: Get-AppxPackage -Name Juanvert.ExplorerMenu -AllUsers | Remove-AppxPackage -AllUsers'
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

if ($Remove) {
    $command = (Get-ItemProperty -LiteralPath "$verbKey\command" -ErrorAction SilentlyContinue).'(default)'
    if ($command -match 'Verto\.exe') {
        Remove-Item -LiteralPath $verbKey -Recurse -Force
        Write-Host "Dihapus: $verbKey"
    }
    $runValue = (Get-ItemProperty -LiteralPath $runKey -Name 'Verto' -ErrorAction SilentlyContinue).Verto
    if ($runValue -match 'Verto\.exe') {
        Remove-ItemProperty -LiteralPath $runKey -Name 'Verto'
        Write-Host 'Dihapus: Run\Verto'
    }
    foreach ($link in @($sendTo, $startMenu, $desktop)) {
        if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link; Write-Host "Dihapus: $link" }
    }
    Write-Host 'Integrasi Verto dilepas. Folder aplikasi, data, dan sisa Juanvert lama tidak disentuh.'
    return
}

if (-not (Test-Path -LiteralPath $exe)) {
    throw "Verto.exe tidak ada di $InstallDir. Salin dulu folder hasil verto-publish.ps1 ke sana, atau pakai -InstallDir <folder paket>."
}

New-Item -Path "$verbKey\command" -Force | Out-Null
Set-ItemProperty -LiteralPath $verbKey -Name 'MUIVerb' -Value $label
Set-ItemProperty -LiteralPath $verbKey -Name 'Icon' -Value "`"$exe`",0"
Set-ItemProperty -LiteralPath $verbKey -Name 'MultiSelectModel' -Value 'Player'
Set-ItemProperty -LiteralPath "$verbKey\command" -Name '(default)' -Value "`"$exe`" --convert `"%1`""
Write-Host "Menu klik kanan: $verbKey -> $exe --convert"

New-Shortcut $sendTo '--convert'
New-Shortcut $startMenu ''
Write-Host "Shortcut: $sendTo"
Write-Host "Shortcut: $startMenu"
if ($DesktopIcon) { New-Shortcut $desktop ''; Write-Host "Shortcut: $desktop" }
if ($Startup) {
    Set-ItemProperty -LiteralPath $runKey -Name 'Verto' -Value "`"$exe`" --background"
    Write-Host 'Startup: Run\Verto (jalan di tray saat sign-in)'
}
Remove-LegacyJuanvertEntries
Write-Host 'Selesai. Registrasi Filee asli tidak disentuh; entri Juanvert lama yang menunjuk Juanvert.exe sudah dibersihkan.'
