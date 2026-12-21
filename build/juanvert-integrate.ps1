<#
.SYNOPSIS
  Juanvert: integrasi Windows per-user (shortcut + menu klik kanan klasik + Send To),
  semuanya bernama Juanvert, tanpa menyentuh registrasi Filee asli.

.DESCRIPTION
  Hanya menulis entri Juanvert:
    - HKCU\Software\Classes\*\shell\Juanvert  (verb klasik, muncul di
      "Show more options" Windows 11; perintah: Juanvert.exe --convert "%1")
    - Send To\Juanvert.lnk
    - Start Menu\Programs\Juanvert.lnk
    - Desktop\Juanvert.lnk        (hanya dengan -DesktopIcon)
    - Run\Juanvert = Juanvert.exe --background   (hanya dengan -Startup)
  Tidak menulis apa pun bernama Filee, tidak butuh admin, tidak mengubah PATH.
  Menu tingkat atas Windows 11 (paket MSIX sparse Filee.ExplorerMenu) SENGAJA
  tidak dipakai: identitas paket, CLSID, dan DLL-nya masih Filee asli
  (DLL mengunci nama Filee.exe dan %APPDATA%\Filee). Itu pekerjaan terpisah
  dengan identitas paket + CLSID baru bila Juan mau.

  -Remove menghapus hanya entri Juanvert di atas, dan hanya bila isinya
  memang menunjuk Juanvert.exe. Folder aplikasi dan data tidak dihapus.

.EXAMPLE
  pwsh build\juanvert-integrate.ps1
  pwsh build\juanvert-integrate.ps1 -DesktopIcon -Startup
  pwsh build\juanvert-integrate.ps1 -Remove
#>
[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $env:LocalAppData 'Programs\Juanvert'),
    [switch]$DesktopIcon,
    [switch]$Startup,
    [switch]$Remove
)

$ErrorActionPreference = 'Stop'
$exe = Join-Path $InstallDir 'Juanvert.exe'
$verbKey = 'HKCU:\Software\Classes\*\shell\Juanvert'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$sendTo = Join-Path ([Environment]::GetFolderPath('SendTo')) 'Juanvert.lnk'
$startMenu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Juanvert.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Juanvert.lnk'
$label = 'Konversi dengan Juanvert'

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
    if ($command -match 'Juanvert\.exe') {
        Remove-Item -LiteralPath $verbKey -Recurse -Force
        Write-Host "Dihapus: $verbKey"
    }
    $runValue = (Get-ItemProperty -LiteralPath $runKey -Name 'Juanvert' -ErrorAction SilentlyContinue).Juanvert
    if ($runValue -match 'Juanvert\.exe') {
        Remove-ItemProperty -LiteralPath $runKey -Name 'Juanvert'
        Write-Host 'Dihapus: Run\Juanvert'
    }
    foreach ($link in @($sendTo, $startMenu, $desktop)) {
        if (Test-Path -LiteralPath $link) { Remove-Item -LiteralPath $link; Write-Host "Dihapus: $link" }
    }
    Write-Host 'Integrasi Juanvert dilepas. Folder aplikasi dan data tidak disentuh.'
    return
}

if (-not (Test-Path -LiteralPath $exe)) {
    throw "Juanvert.exe tidak ada di $InstallDir. Salin dulu folder hasil juanvert-publish.ps1 ke sana, atau pakai -InstallDir <folder paket>."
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
    Set-ItemProperty -LiteralPath $runKey -Name 'Juanvert' -Value "`"$exe`" --background"
    Write-Host 'Startup: Run\Juanvert (jalan di tray saat sign-in)'
}
Write-Host 'Selesai. Registrasi Filee asli tidak disentuh.'
