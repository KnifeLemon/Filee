# Uji rute inti Verto lewat verto-cli.exe (default: instalasi per-user).
# Membuat file contoh kecil di folder temp, convert tiap rute, cetak LULUS/GAGAL.
# Exit code 0 hanya bila semua rute lulus, jadi bisa dipakai sebagai gerbang.
# Contoh: pwsh build\verto-test-routes.ps1 -CliPath Releases\Verto-1.0-win-x64\verto-cli.exe
[CmdletBinding()]
param([string]$CliPath = (Join-Path $env:LOCALAPPDATA 'Programs\Verto\verto-cli.exe'))
$ErrorActionPreference = 'Continue'
$cli = $CliPath
if (-not (Test-Path $cli)) { Write-Host "GAGAL: $cli tidak ditemukan"; exit 1 }
$work = Join-Path $env:TEMP 'VertoTestRoutes'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory -Path $work | Out-Null
Set-Content (Join-Path $work 'contoh.md') "# Judul Uji`n`nHalo Verto, ini dokumen contoh.`n`n- satu`n- dua"
Set-Content (Join-Path $work 'data.csv') "nama,nilai`nJuan,90`nPablo,95"
# PNG 64x64 latar putih dengan kotak oranye, dibuat tanpa aplikasi luar
Add-Type -AssemblyName System.Drawing
$bmp = New-Object System.Drawing.Bitmap 64,64
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.Clear([System.Drawing.Color]::White)
$g.FillRectangle([System.Drawing.Brushes]::OrangeRed, 16,16,32,32)
$g.Dispose(); $bmp.Save((Join-Path $work 'gambar.png')); $bmp.Dispose()

$script:results = @()
function Test-Route($name, $inputFile, $to, $preset) {
    $out = Join-Path $work ("out-" + ($name -replace '[^a-zA-Z0-9]','-'))
    New-Item -ItemType Directory -Path $out | Out-Null
    if ($preset) { & $cli convert $inputFile --preset $preset -o $out | Out-Null }
    else { & $cli convert $inputFile --to $to -o $out | Out-Null }
    $code = $LASTEXITCODE
    $made = Get-ChildItem $out -File -ErrorAction SilentlyContinue | Where-Object Length -gt 0
    $ok = ($code -eq 0) -and ($made.Count -ge 1)
    $script:results += [pscustomobject]@{ Rute = $name; Hasil = $(if ($ok) {'LULUS'} else {'GAGAL'}); Kode = $code }
    return $(if ($made) { $made[0].FullName } else { $null })
}
$md = Join-Path $work 'contoh.md'; $csv = Join-Path $work 'data.csv'; $png = Join-Path $work 'gambar.png'
Test-Route 'MD ke HTML' $md 'html' $null | Out-Null
Test-Route 'MD ke TXT' $md 'txt' $null | Out-Null
$pdf = Test-Route 'MD ke PDF' $md 'pdf' $null
$docx = Test-Route 'MD ke DOCX (bahan uji)' $md 'docx' $null
$xlsx = Test-Route 'CSV ke XLSX (bahan uji)' $csv 'xlsx' $null
if ($docx) {
    Test-Route 'DOCX ke PDF' $docx 'pdf' $null | Out-Null
    Test-Route 'DOCX ke PNG' $docx 'png' $null | Out-Null
    Test-Route 'DOCX ke TXT' $docx 'txt' $null | Out-Null
}
if ($pdf) {
    Test-Route 'PDF ke DOCX' $pdf 'docx' $null | Out-Null
    Test-Route 'PDF ke PNG' $pdf 'png' $null | Out-Null
    Test-Route 'PDF ke JPG' $pdf 'jpg' $null | Out-Null
    Test-Route 'PDF ke TXT' $pdf 'txt' $null | Out-Null
}
$jpg = Test-Route 'PNG ke JPG' $png 'jpg' $null
Test-Route 'PNG ke WEBP' $png 'webp' $null | Out-Null
if ($jpg) { Test-Route 'JPG ke PNG' $jpg 'png' $null | Out-Null }
Test-Route 'Remove background' $png $null 'remove-background' | Out-Null
if ($xlsx) {
    Test-Route 'XLSX ke CSV' $xlsx 'csv' $null | Out-Null
    Test-Route 'XLSX ke PDF' $xlsx 'pdf' $null | Out-Null
}
$results | Format-Table -AutoSize
$failed = ($results | Where-Object Hasil -eq 'GAGAL').Count
Write-Host "Total: $($results.Count) rute, gagal: $failed. File contoh dan hasil di $work"
if ($failed -gt 0) { exit 1 }
exit 0
