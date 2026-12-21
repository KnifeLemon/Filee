<#
.SYNOPSIS
  Juanvert: publish paket mandiri Windows x64 (self-contained, folder, bukan single-file).

.DESCRIPTION
  Meniru resep publish Windows upstream (build/build-installer.ps1) tanpa installer-nya:
    dotnet publish Filee.App + Filee.Cli, Release, win-x64, self-contained, ReadyToRun.
  Lalu:
    - Filee.exe diganti nama jadi Juanvert.exe (apphost saja; Filee.dll/deps.json TIDAK
      diganti nama, AssemblyName tetap Filee, jadi tidak ada referensi internal yang putus).
    - filee-cli.exe diganti nama jadi juanvert-cli.exe + shim cli\juanvert.cmd.
    - engines\rhwp disalin dari clone (sudah di-fetch, lengkap dengan DLL VC++ runtime).
    - DLL VC++ runtime juga disalin ke samping Juanvert.exe (untuk unhwp.dll), seperti
      -RuntimeTo upstream. Tanpa ini rhwp/unhwp gagal di PC tanpa VC++ Redistributable.
    - *.pdb dibuang, ukuran folder diukur, file wajib diverifikasi.

  Yang SENGAJA tidak dilakukan skrip ini:
    - Tidak membuat marker filee.portable (mode portable mematikan menu klik kanan
      dan startup, dan mengaktifkan self-update ke Filee upstream).
    - Tidak membuat uninstall.exe (itu penanda "installed" untuk updater upstream).
    - Tidak menulis registry, shortcut, atau PATH. Itu build\juanvert-integrate.ps1,
      dijalankan terpisah sesudah persetujuan eksplisit.
    - Tidak menjalankan build\build-installer.ps1 upstream: installer itu memakai
      GUID uninstall, folder, dan nama Filee asli, bisa menimpa Filee asli Juan.

.PARAMETER RegisterIntegration
  Tambahkan -p:FileeRelease=true: aplikasi mendaftarkan sendiri startup + menu
  klik kanan saat jalan. HANYA pakai ini sesudah identitas Juanvert di kode
  (folder data %APPDATA%\Juanvert, nama registry Juanvert, single-instance
  Juanvert) sudah diterapkan dan teruji. Tanpa itu, registrasi akan menimpa
  entri Filee asli (Run "Filee", verb "Filee", SendTo Filee.lnk).
  Default MATI: integrasi dilakukan juanvert-integrate.ps1 dengan nama Juanvert.

.EXAMPLE
  pwsh build\juanvert-publish.ps1
  pwsh build\juanvert-publish.ps1 -Zip
  pwsh build\juanvert-publish.ps1 -RegisterIntegration   # hanya sesudah gate identitas lolos
#>
[CmdletBinding()]
param(
    [string]$Version = '1.0.0',
    [string]$OutputRoot,
    [switch]$RegisterIntegration,
    [switch]$SkipCli,
    [switch]$Zip
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $OutputRoot) { $OutputRoot = Join-Path $root 'Releases' }
$out = Join-Path $OutputRoot 'Juanvert-1.0-win-x64'
if (Test-Path -LiteralPath $out) {
    throw "Folder tujuan sudah ada: $out`nSkrip ini tidak menghapus apa pun. Pindahkan/ganti nama folder itu dulu, atau pakai -OutputRoot lain."
}
$rhwpSource = Join-Path $root 'engines\rhwp'
if (-not (Test-Path -LiteralPath (Join-Path $rhwpSource 'rhwp.exe'))) {
    throw "engines\rhwp\rhwp.exe tidak ada di clone. Jalankan dulu: pwsh build\fetch-engines.ps1 -Only rhwp"
}

function Invoke-Checked([string]$what, [scriptblock]$command) {
    & $command
    if ($LASTEXITCODE -ne 0) { throw "$what gagal, exit code $LASTEXITCODE" }
}

$releaseFlag = @()
if ($RegisterIntegration) {
    Write-Warning 'FileeRelease=true: aplikasi akan mendaftarkan startup + menu klik kanan sendiri. Pastikan identitas Juanvert (data/registry/single-instance) sudah diterapkan, kalau tidak entri Filee asli tertimpa.'
    $releaseFlag = @('-p:FileeRelease=true')
}

New-Item -ItemType Directory -Force -Path $out | Out-Null

Invoke-Checked 'dotnet publish (app)' {
    dotnet publish (Join-Path $root 'src\Filee.App\Filee.App.csproj') -c Release -r win-x64 --self-contained true `
        "-p:Version=$Version" -p:PublishReadyToRun=true @releaseFlag -o $out
}
if (-not $SkipCli) {
    Invoke-Checked 'dotnet publish (cli)' {
        dotnet publish (Join-Path $root 'src\Filee.Cli\Filee.Cli.csproj') -c Release -r win-x64 --self-contained true `
            "-p:Version=$Version" -p:PublishReadyToRun=true @releaseFlag -o $out
    }
}

# Ganti nama apphost saja. Filee.dll, Filee.deps.json, Filee.runtimeconfig.json tetap:
# apphost .NET mencari dll terkelola dari nama yang tertanam di dalamnya, bukan dari
# nama exe-nya sendiri, jadi Juanvert.exe tetap menjalankan Filee.dll di sampingnya.
Move-Item -LiteralPath (Join-Path $out 'Filee.exe') -Destination (Join-Path $out 'Juanvert.exe')
if (-not $SkipCli) {
    Move-Item -LiteralPath (Join-Path $out 'filee-cli.exe') -Destination (Join-Path $out 'juanvert-cli.exe')
    New-Item -ItemType Directory -Force -Path (Join-Path $out 'cli') | Out-Null
    Set-Content -LiteralPath (Join-Path $out 'cli\juanvert.cmd') "@`"%~dp0..\juanvert-cli.exe`" %*" -Encoding ascii
}

# Engine eksternal satu-satunya di scope Juanvert: rhwp (DOCX/HWP ke PDF).
# 7-Zip upstream tidak dibawa (arsip di luar scope 10 converter).
New-Item -ItemType Directory -Force -Path (Join-Path $out 'engines') | Out-Null
Copy-Item -LiteralPath $rhwpSource -Destination (Join-Path $out 'engines\rhwp') -Recurse
# VC++ runtime ke samping Juanvert.exe juga (unhwp.dll mengimpor VCRUNTIME140.dll).
Copy-Item -Path (Join-Path $rhwpSource '*.dll') -Destination $out -Force

# Simbol debug tidak berguna untuk pemakai (upstream membuang lib*.pdb, ~105 MB).
Get-ChildItem -LiteralPath $out -Filter '*.pdb' | Remove-Item

# Verifikasi file wajib.
$required = @(
    'Juanvert.exe', 'Filee.dll', 'Filee.deps.json', 'Filee.runtimeconfig.json',
    'vcruntime140.dll', 'engines\rhwp\rhwp.exe', 'engines\rhwp\msvcp140.dll',
    'engines\rhwp\vcruntime140.dll', 'LICENSE', 'THIRD-PARTY-NOTICES.md'
)
foreach ($name in @('LICENSE', 'THIRD-PARTY-NOTICES.md')) {
    $source = Join-Path $root $name
    if (Test-Path -LiteralPath $source) { Copy-Item -LiteralPath $source -Destination $out -Force }
}
$missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $out $_)) })
if ($missing.Count -gt 0) { throw "File wajib hilang dari paket: $($missing -join ', ')" }
foreach ($pattern in @('Magick.Native*.dll', 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll', 'unhwp.dll')) {
    $found = @(Get-ChildItem -LiteralPath $out -Filter $pattern)
    if ($found.Count -eq 0) { Write-Warning "Native library tidak ditemukan: $pattern (cek konversi gambar/PDF)" }
    else { Write-Host ("native ok  {0}  ({1:N1} MB)" -f $found[0].Name, ($found[0].Length / 1MB)) }
}
if (Test-Path -LiteralPath (Join-Path $out 'filee.portable')) { throw 'filee.portable tidak boleh ada di paket Juanvert.' }
if (Test-Path -LiteralPath (Join-Path $out 'uninstall.exe')) { throw 'uninstall.exe tidak boleh ada di paket Juanvert.' }

# Ukuran.
$files = @(Get-ChildItem -LiteralPath $out -Recurse -File)
$total = ($files | Measure-Object Length -Sum).Sum
Write-Host ("`nPaket: {0}`nFile: {1}  Ukuran folder: {2:N1} MB" -f $out, $files.Count, ($total / 1MB))
Write-Host '15 file terbesar:'
$files | Sort-Object Length -Descending | Select-Object -First 15 |
    ForEach-Object { Write-Host ("  {0,8:N1} MB  {1}" -f ($_.Length / 1MB), $_.FullName.Substring($out.Length + 1)) }

if ($Zip) {
    $zipPath = "$out.zip"
    if (Test-Path -LiteralPath $zipPath) { throw "Zip sudah ada: $zipPath" }
    Compress-Archive -LiteralPath $out -DestinationPath $zipPath
    Write-Host ("Zip: {0}  ({1:N1} MB)" -f $zipPath, ((Get-Item $zipPath).Length / 1MB))
}

Write-Host @"

Berikutnya (uji terisolasi, tidak menyentuh data Filee asli):
  `$env:FILEE_DATA_DIR = "`$env:TEMP\JuanvertTestData"
  & "$out\juanvert-cli.exe" version
  & "$out\Juanvert.exe"
Sesudah uji lolos dan Juan setuju: salin folder ini ke %LocalAppData%\Programs\Juanvert
lalu jalankan build\juanvert-integrate.ps1 untuk shortcut + menu klik kanan Juanvert.
"@
