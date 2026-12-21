# Verto

Converter file untuk Windows yang berjalan lokal dan offline. Seret file ke jendela Verto, jatuhkan ke format tujuan di menu donut, selesai. File tidak diunggah ke server mana pun.

Verto adalah modifikasi pribadi oleh Juan Pablo Putra Kuganda dari [Filee](https://github.com/KnifeLemon/Filee), aplikasi yang sudah jadi karya Myeonggu Kim (KnifeLemon) dan para kontributor Filee. Juan hanya menyesuaikan dan menambahkan beberapa hal untuk kebutuhannya sendiri. Fondasi dan karya upstream tetap milik para pembuatnya, bukan karya Juan, dan Verto tidak berafiliasi dengan atau didukung oleh Filee maupun KnifeLemon.

## Nama dan logo

**Verto** diambil dari kata Latin *verto* (bentuk infinitif *vertere*), yang berarti mengubah, membalik, atau mengalihbentukkan sesuatu menjadi bentuk lain. Nama itu dipilih karena persis menggambarkan pekerjaan aplikasi ini: mengambil file dalam satu format dan mengeluarkannya dalam format lain.

Logonya huruf **V** yang dibentuk sebagai panah berwarna oranye (`#FF4D00`, warna antarmuka Verto). V adalah inisial Verto, dan ujung panahnya menunjuk arah perubahan format, dari file asal menuju file hasil.

## Status proyek

Verto adalah **fork pribadi** dari [Filee](https://github.com/KnifeLemon/Filee) karya Myeonggu Kim (KnifeLemon), dipangkas besar-besaran untuk kebutuhan satu orang. Verto **tidak berafiliasi dengan, tidak didukung oleh, dan bukan produk resmi** KnifeLemon maupun proyek Filee. Ini bukan produk publik: tidak ada dukungan, tidak ada janji pembaruan, dan permintaan fitur tidak diterima. Kalau butuh converter lengkap dengan jauh lebih banyak format, pakai [Filee aslinya](https://github.com/KnifeLemon/Filee).

Yang dipertahankan hanya format yang memang dipakai pemiliknya. Sisanya, termasuk video, audio, arsip, ebook, CAD, 3D, font, subtitle, OCR, terjemahan, upscale AI, dan email, sengaja dibuang. Cek pembaruan ke upstream juga dimatikan, jadi Verto tidak akan menawari update Filee.

### Improvement fork ini, apa adanya

- **Dipangkas sekitar 207.500 baris** kode dan fitur yang tidak dipakai, jadi codebase dan aplikasi hasil akhirnya jauh lebih ringan dan lebih mudah dirawat untuk kebutuhan pribadi ini. Angka itu jumlah baris yang dibuang dari fork, bukan klaim bahwa sisa kodenya ditulis ulang dari nol, karena fondasinya tetap Filee upstream.
- **RAM idle sekitar 26 MB**, berbanding **sekitar 276 MB** pada Filee asli dalam pengukuran lokal di PC pemilik. Ini hasil ukur satu mesin dan satu kondisi idle, bukan janji angka yang sama di semua PC.
- **Mode Akurasi Word** opsional yang memakai Microsoft Word yang sudah terpasang, untuk hasil DOCX ke PDF yang layoutnya persis seperti di Word.
- **Hapus background AI RMBG-1.4** yang berjalan offline di PC sendiri sesudah modelnya diunduh sekali atas persetujuan eksplisit, tanpa mengunggah foto.
- **Installer per-user**, tanpa admin untuk pemasangan biasa, lengkap dengan shortcut Start Menu, menu Send To, menu klik kanan Explorer, dan entri uninstall sendiri.

## Fitur dan scope format

| Kelompok | Yang bisa dikerjakan |
|---|---|
| Dokumen | DOCX, DOCM, DOTX ke PDF, TXT, PNG, dan sebaliknya dari PDF |
| PDF | Ke DOCX, PNG, JPG, TXT, gabung beberapa PDF, kompres PDF, PDF/A bila Ghostscript tersedia |
| Gambar | PNG, JPG, WEBP, GIF, TIFF, SVG, PSD, HEIC sebagai input, dan format gambar umum lain lewat ImageMagick |
| Spreadsheet | XLSX, XLS, ODS, CSV, TSV |
| Markdown dan teks | MD ke HTML, TXT, PDF, DOCX |

Di luar tabel itu, anggap tidak didukung. Verto tidak mengklaim ratusan format seperti upstream-nya, karena memang sebagian besar sudah dibuang.

### Fitur khusus fork ini

- **Mode Akurasi Word** (opsional, mati secara default): konversi DOCX ke PDF memakai Microsoft Word yang sudah terpasang di PC lewat COM, sehingga layout hasil persis seperti di Word. Default tetap mesin bawaan rhwp. Bila Word tidak terpasang atau prosesnya gagal, Verto otomatis kembali ke rhwp dan memberi tahu pengguna. Makro selalu dimatikan, dan file asli tidak pernah disentuh: yang dibuka Word adalah salinan sementara read-only.
- **Hapus Background AI**: segmentasi foto memakai model RMBG-1.4 (BRIA) yang berjalan lokal di CPU lewat ONNX Runtime. Model ini **tidak dibundel** di installer, zip rilis, maupun repo ini. Unduhan pertama hanya terjadi sesudah persetujuan eksplisit di dalam aplikasi, sekitar 168 MB dari Hugging Face `briaai/RMBG-1.4`, diverifikasi dengan SHA-256, dan sesudah itu fitur berjalan offline penuh. Foto tidak pernah diunggah. Lisensi model RMBG-1.4 adalah **non-komersial**: pemakaian pribadi boleh, pemakaian komersial wajib perjanjian lisensi tersendiri dengan BRIA. Mode hapus latar polos untuk tanda tangan, stempel, dan logo tetap tersedia berdampingan dan tidak memakai model ini.
- **Folder data sendiri** di `%APPDATA%\Verto` dan `%LOCALAPPDATA%\Verto`, tidak berbagi pengaturan dengan Filee asli. Saat pertama jalan, Verto menyalin pengaturan, preset, dan model RMBG dari folder Juanvert lama (nama Verto sebelumnya) bila ada, tanpa menghapus folder lama, jadi tidak perlu mengunduh ulang model.
- **Integrasi Explorer**: menu klik kanan "Konversi dengan Verto", menu Send To, dan shortcut Start Menu, semuanya per-user dan bernama Verto, tidak menyentuh registrasi Filee asli.
- Antarmuka oranye `#FF4D00`, versi 1.0.

## Install (untuk pengguna)

Syarat: Windows x64. Paket rilis bersifat self-contained, jadi **tidak perlu memasang .NET** untuk menjalankannya. Ada dua jalur:

### 1. Bundle installer (disarankan)

Bundle installer berisi skrip `Install-Verto.ps1` dan folder aplikasi `app\` di sampingnya. Buka PowerShell di folder bundle, lalu jalankan:

```powershell
pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1
```

Installer ini per-user: memasang Verto ke `%LocalAppData%\Programs\Verto`, membuat shortcut Start Menu dan Send To, mendaftarkan menu klik kanan klasik (di Windows 11 muncul di "Show more options"), dan menulis entri uninstall sendiri. Tanpa opsi tambahan, installer tidak butuh admin dan tidak menulis apa pun di luar profil pengguna.

Opsi yang tersedia:

```powershell
# Menu tingkat atas Windows 11 (satu prompt UAC) plus ikon Desktop
pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1 -Win11Menu -DesktopIcon

# Lihat dulu apa yang akan dilakukan, tanpa mengubah apa pun
pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1 -DryRun

# Copot pemasangan (data di %APPDATA%\Verto tidak dihapus)
pwsh -ExecutionPolicy Bypass -File .\Install-Verto.ps1 -Remove
```

Catatan jujur soal keamanan: Verto tidak ditandatangani sertifikat Authenticode berbayar. Bila bundle diunduh dari internet, Windows SmartScreen dapat menampilkan peringatan "Windows protected your PC / Unknown publisher", dan Smart App Control dapat memblokirnya. Itu batas jalur distribusi gratis ini. Hanya jalankan bundle yang kamu peroleh dari sumber yang kamu percaya, dan periksa isinya sebelum menjalankan skrip PowerShell apa pun.

### 2. Zip rilis

Unduh `Verto-1.0-win-x64.zip`, ekstrak ke folder mana pun. Isinya folder `Verto-1.0-win-x64` berisi `Install-Verto.ps1`, `PANDUAN-INSTALL.md`, `SHA256SUMS.txt`, dan payload aplikasi di `app\`. Ikuti `PANDUAN-INSTALL.md` di dalamnya, atau langsung pasang per-user seperti jalur bundle installer di atas. File `Verto-1.0-win-x64.zip.sha256` yang diterbitkan di samping zip bisa dipakai memeriksa hash unduhan dengan `Get-FileHash`.

Tanpa memasang pun Verto bisa dicoba langsung dari `app\Verto.exe` hasil ekstrak, tapi tanpa shortcut dan menu klik kanan. Integrasi Explorer untuk pemasangan tetap bisa didaftarkan dari clone source dengan:

```powershell
pwsh -ExecutionPolicy Bypass -File build\verto-integrate.ps1
```

## Cara pakai singkat

1. Buka Verto, atau klik kanan file di Explorer lalu pilih "Konversi dengan Verto".
2. Seret file ke jendela Verto. Menu donut menampilkan format tujuan yang tersedia untuk file itu.
3. Jatuhkan file ke format tujuan. Hasil konversi ditulis di samping file asal, atau di folder keluaran yang diatur di pengaturan.

Semua konversi berjalan di PC sendiri. Satu-satunya unduhan yang mungkin terjadi adalah model RMBG-1.4, dan itu pun hanya sesudah kamu menyetujuinya secara eksplisit di aplikasi.

## Build dari source

Syarat: .NET SDK 10 (lihat `global.json`) dan PowerShell 7 untuk mengambil engine rhwp.

```powershell
git clone https://github.com/juanKuganda/Verto.git
cd Verto
pwsh build/fetch-engines.ps1 -Only rhwp
dotnet build Filee.slnx -c Release
dotnet test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
```

Nama solution dan proyek internal masih memakai nama `Filee.*` dari upstream. Itu disengaja agar riwayat fork tetap mudah ditelusuri, bukan berarti Verto adalah Filee.

### Zip rilis publik (satu perintah)

```powershell
pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1 -DryRun
pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1
```

Hasilnya `Releases/Verto-1.0-win-x64.zip` (installer per-user, panduan install, `SHA256SUMS.txt`, dan payload `app\`) beserta file hash `Verto-1.0-win-x64.zip.sha256`. Skrip ini menjalankan publish, build menu Windows 11, dan pembungkusan bundle berurutan; ia tidak memasang apa pun, tidak meminta UAC, dan menolak menimpa hasil yang sudah ada. Menu tingkat atas Windows 11 di PC pengguna tetap langkah terpisah (`Install-Verto.ps1 -Win11Menu`, satu UAC), dan bundle unsigned tetap dapat memicu SmartScreen atau diblokir Smart App Control sesudah diunduh. Detailnya di `docs/VERTO-INSTALLER.md`.

Publish payload saja, tanpa installer, tetap bisa:

```powershell
pwsh -ExecutionPolicy Bypass -File build/verto-publish.ps1 -Zip
```

Hasilnya folder portable self-contained di `Releases/Verto-1.0-win-x64` beserta zip payload-only `Verto-1.0-win-x64-portable.zip`. Aplikasi hasil publish tidak butuh .NET SDK untuk dijalankan.

## Dokumentasi

- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md): alur konversi dan folder data.
- [docs/ENGINES.md](docs/ENGINES.md): engine yang benar-benar ikut Verto.
- [docs/VERTO-INSTALLER.md](docs/VERTO-INSTALLER.md): installer per-user dan menu Windows 11.
- [CHANGELOG.md](CHANGELOG.md): riwayat versi Verto. Riwayat Filee upstream ada di repo Filee.
- [CONTRIBUTING.md](CONTRIBUTING.md) dan [SECURITY.md](SECURITY.md): aturan main fork pribadi ini dan cara melaporkan masalah keamanan.

## Lisensi

Verto berlisensi **MIT**, sama seperti Filee upstream. Teks lengkapnya ada di [LICENSE](LICENSE), dan pemberitahuan komponen pihak ketiga ada di [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Ringkasnya: kamu boleh memakai, menyalin, mengubah, dan mendistribusikan perangkat lunak ini, asalkan pemberitahuan copyright dan teks lisensi MIT tetap disertakan. Perangkat lunak ini disediakan "apa adanya", tanpa garansi apa pun.

Pengecualian penting: model **RMBG-1.4 bukan bagian dari repo ini**, tidak dibundel, dan tidak ikut lisensi MIT di atas. Model itu milik BRIA, diunduh sendiri oleh pengguna dari Hugging Face sesudah persetujuan eksplisit, dan tunduk pada lisensi non-komersial BRIA. Pemakaian komersial atas model atau hasilnya memerlukan perjanjian lisensi dengan BRIA.

## Kredit

- **Modifikasi fork ini** oleh Juan Pablo Putra Kuganda sebatas pemangkasan scope dan kode, mode Akurasi Word, hapus background AI RMBG-1.4 offline, installer per-user, serta penyesuaian lain yang dijelaskan di README ini. Aplikasi aslinya sudah jadi sebelum dimodifikasi.
- [Filee](https://github.com/KnifeLemon/Filee) oleh **Myeonggu Kim (KnifeLemon)** dan para kontributor Filee: fondasi seluruh aplikasi ini, dan karya upstream itu tetap milik para pembuatnya. Copyright (c) 2026 Myeonggu Kim (KnifeLemon) and Filee contributors. Verto berlisensi MIT seperti upstream-nya, dan tidak berafiliasi dengan atau didukung oleh Filee maupun KnifeLemon.
- Komponen pihak ketiga lain (Avalonia, Magick.NET/ImageMagick, PDFsharp, rhwp, ONNX Runtime, dan seterusnya) tercantum beserta lisensinya di [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Model hapus background: [BRIA RMBG-1.4](https://huggingface.co/briaai/RMBG-1.4), diunduh terpisah atas persetujuan pengguna.

Verto adalah fork pribadi dan tidak berafiliasi dengan pihak-pihak di atas. Semua merek dan nama proyek adalah milik pemiliknya masing-masing.
