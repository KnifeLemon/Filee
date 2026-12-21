# Juanvert

Converter file pribadi untuk Windows. Seret file, jatuhkan ke format tujuan di menu donut, selesai. Semua konversi berjalan lokal dan offline.

Juanvert adalah fork pribadi dari [Filee](https://github.com/KnifeLemon/Filee) karya Myeonggu Kim (KnifeLemon), dipangkas besar-besaran untuk kebutuhan satu orang. Ini bukan produk publik dan tidak menerima dukungan atau permintaan fitur. Untuk converter lengkap 270+ format, pakai Filee aslinya.

## Scope

Hanya format yang memang dipakai pemiliknya:

- **Dokumen**: DOCX, DOCM, DOTX ke PDF, TXT, PNG, dan sebaliknya dari PDF
- **PDF**: ke DOCX, PNG, JPG, TXT, gabung PDF, kompres, PDF/A bila Ghostscript tersedia
- **Gambar**: PNG, JPG, WEBP, GIF, TIFF, SVG, PSD, HEIC sebagai input, dan format gambar umum lain lewat ImageMagick
- **Spreadsheet**: XLSX, XLS, ODS, CSV, TSV
- **Markdown dan teks**: MD ke HTML, TXT, PDF, DOCX

Di luar scope dan sengaja dibuang: video, audio, arsip, ebook, CAD, 3D, font, subtitle, OCR, terjemahan, upscale AI, email, dan format lain dari upstream. Cek update upstream juga dimatikan.

## Fitur khusus fork ini

- **Mode Akurasi Word** (opsional, mati secara default): DOCX ke PDF memakai Microsoft Word yang terpasang lewat COM, layout persis Word. Default tetap mesin bawaan rhwp. Bila Word tidak ada atau gagal, otomatis fallback ke rhwp dengan pemberitahuan. Makro selalu dimatikan dan file asli tidak disentuh, yang dibuka salinan sementara read-only.
- **Hapus Background AI**: segmentasi foto memakai model RMBG-1.4 (BRIA) yang berjalan lokal di CPU lewat ONNX Runtime. Model tidak dibundel. Unduhan pertama hanya sesudah persetujuan eksplisit di aplikasi, sekitar 168 MB dari Hugging Face `briaai/RMBG-1.4`, diverifikasi SHA-256, sesudah itu offline penuh dan foto tidak pernah diunggah. Lisensi model non-komersial, pemakaian komersial wajib perjanjian dengan BRIA. Mode hapus latar polos untuk tanda tangan, stempel, dan logo tetap tersedia berdampingan.
- Folder data sendiri (`%APPDATA%\Juanvert`), tidak berbagi pengaturan dengan Filee asli.
- Antarmuka oranye `#FF4D00`, versi 1.0.

## Build

Butuh .NET SDK 10 dan PowerShell 7 untuk mengambil engine rhwp.

```powershell
pwsh build/fetch-engines.ps1
dotnet build Filee.slnx -c Release
dotnet test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
```

## Publish paket mandiri

```powershell
pwsh -ExecutionPolicy Bypass -File build/juanvert-publish.ps1 -Zip
```

Hasilnya folder portable self-contained di `Releases/Juanvert-1.0-win-x64` beserta zip-nya. Salin folder itu ke `%LocalAppData%\Programs\Juanvert`, lalu daftarkan menu klik kanan Explorer dan shortcut Start Menu:

```powershell
pwsh -ExecutionPolicy Bypass -File build/juanvert-integrate.ps1
```

Aplikasi hasil publish tidak butuh .NET SDK untuk dijalankan.

## Lisensi dan atribusi

Juanvert adalah fork dari Filee, perangkat lunak bebas berlisensi MIT. Copyright (c) 2026 Myeonggu Kim (KnifeLemon) dan kontributor Filee. Teks lisensi lengkap ada di [LICENSE](LICENSE), pemberitahuan pihak ketiga di [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Model RMBG-1.4 bukan bagian dari repo ini dan tunduk pada lisensi non-komersial BRIA.
