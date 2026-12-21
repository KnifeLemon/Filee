<!-- Judul PR: Verto 1.0: fork pribadi Filee dengan scope dipangkas, Akurasi Word, dan Hapus Background AI -->
<!-- Target: branch fase1-scope ke main di fork juanKuganda/Filee2, bukan ke upstream KnifeLemon/Filee. -->

## Ringkasan

PR ini membawa branch `fase1-scope` ke `main` di fork pribadi `juanKuganda/Filee2`. Isinya adalah **Verto 1.0**, converter file pribadi untuk Windows hasil fork [Filee](https://github.com/KnifeLemon/Filee), dipangkas besar-besaran untuk kebutuhan satu orang. Semua konversi berjalan lokal dan offline. Ini bukan produk publik, tidak menerima dukungan atau permintaan fitur, dan tidak ditujukan sebagai PR ke upstream. Untuk converter lengkap 270+ format, pakai Filee aslinya.

## Scope yang dipangkas

Hanya format yang memang dipakai pemiliknya yang dipertahankan:

- **Dokumen**: DOCX, DOCM, DOTX ke PDF, TXT, PNG, dan sebaliknya dari PDF.
- **PDF**: ke DOCX, PNG, JPG, TXT, gabung PDF, kompres, PDF/A bila Ghostscript tersedia.
- **Gambar**: PNG, JPG, WEBP, GIF, TIFF, SVG, PSD, HEIC sebagai input, dan format gambar umum lain lewat ImageMagick.
- **Spreadsheet**: XLSX, XLS, ODS, CSV, TSV. XLS hanya bisa dibaca, target spreadsheet adalah XLSX.
- **Markdown dan teks**: MD ke HTML, TXT, PDF, DOCX.

Yang sengaja dibuang beserta kode engine matinya, total sekitar 207.500 baris: video, audio, arsip, ebook, CAD, 3D, font, subtitle, OCR, terjemahan, upscale AI, email, LibreOffice, Pandoc, Filee Connect, tombol Gallery, workflow GitHub upstream, dan format lain di luar scope. Cek update upstream dimatikan berlapis supaya tidak ada popup update Filee. Registry converter disaring, kategori menu donut dipangkas, dan preset di luar scope dikeluarkan. `ArchiveSafety` dan SevenZip dipertahankan utuh untuk keamanan arsip yang masih relevan.

## Rename dan logo

- Nama aplikasi diganti dari Juanvert menjadi **Verto** (dari bahasa Latin, logo huruf V berbentuk panah), termasuk judul jendela, nama exe, folder data, installer, menu klik kanan, dan README.
- Logo V panah baru dipasang sebagai ikon aplikasi dan installer, dengan antarmuka oranye `#FF4D00`, versi 1.0.
- Folder data mandiri di `%APPDATA%\Verto` dan `%LOCALAPPDATA%\Verto`, tidak lagi berbagi pengaturan dengan Filee asli. Saat pertama jalan, Verto menyalin pengaturan, preset, dan model RMBG dari folder Juanvert lama bila ada, tanpa menghapus folder lama, jadi tidak perlu unduh ulang.
- Sidebar tanpa tombol GitHub dan Sponsor, halaman About bersih dari promosi upstream.

## Fitur khusus fork ini

### Mode Akurasi Word (Fase 2)

Opsional dan mati secara default. Bila diaktifkan di Pengaturan Umum, DOCX ke PDF memakai Microsoft Word yang terpasang lewat COM sehingga layout persis Word. Default tetap mesin bawaan rhwp. Pagar keamanannya: antrean serial, timeout 120 detik, makro selalu dimatikan, yang dibuka salinan sementara read-only sehingga file asli tidak disentuh. Bila Word tidak ada atau gagal, otomatis fallback ke rhwp dengan pemberitahuan ke pengguna.

### Hapus Background AI dengan RMBG-1.4 (Fase 3)

Preset Hapus Background AI memakai model RMBG-1.4 (BRIA) yang berjalan lokal di CPU lewat ONNX Runtime, berdampingan dengan mode hapus latar polos untuk tanda tangan, stempel, dan logo. Model sekitar 168 MB tidak dibundel di repo dan tidak didistribusikan ulang. Unduhan pertama hanya sesudah persetujuan eksplisit di aplikasi dari Hugging Face `briaai/RMBG-1.4`, diverifikasi SHA-256, sesudah itu offline penuh dan foto tidak pernah diunggah. Lisensi model non-komersial, pemakaian komersial wajib perjanjian dengan BRIA.

## Installer dan integrasi Windows

- Paket portable self-contained hasil `build/verto-publish.ps1`, aplikasi hasil publish tidak butuh .NET SDK untuk dijalankan.
- Installer per-user tanpa hak admin, lengkap dengan shortcut Start Menu, entri uninstall, Send To, dan menu klik kanan Explorer klasik.
- Menu tingkat atas Windows 11 lewat paket sparse MSIX identitas `Verto.ExplorerMenu`. Catatan jujur: paket ini unsigned, registrasinya butuh satu prompt UAC terpisah dan bisa kena peringatan SmartScreen.
- Backup rollback folder versi sebelumnya disimpan saat pemasangan ulang.

## Test yang akan dijalankan sebelum merge

Checklist verifikasi sesudah rename Verto tuntas dan branch ter-push. Hasil akhir dicatat di komentar PR ini sebelum merge:

- [ ] `dotnet build Filee.slnx -c Release` bersih tanpa error.
- [ ] Test Core: `dotnet test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build`.
- [ ] Test Engines yang relevan dengan scope tersisa (DOCX, PDF, gambar, hapus background).
- [ ] Uji asap 18 rute konversi utama, termasuk DOCX ke PDF lewat rhwp.
- [ ] Mode Akurasi Word: aktif menghasilkan PDF lewat Word, mati memakai rhwp, dan fallback bekerja bila Word tidak tersedia.
- [ ] Hapus Background AI: unduhan model hanya sesudah persetujuan, verifikasi SHA-256 lolos, hasil potongan bersih, dan sesudah itu berjalan offline.
- [ ] Migrasi data Juanvert ke Verto: pengaturan, preset, dan model tersalin, folder lama tidak terhapus.
- [ ] Installer per-user: pasang bersih, Start Menu, Send To, menu klik kanan klasik, entri uninstall, lalu uninstall bersih.
- [ ] Menu tingkat atas Windows 11 teregistrasi, atau dicatat terang-terangan bila masih tertahan UAC dan SmartScreen.
- [ ] Logo final terpasang konsisten di semua ukuran ikon aplikasi dan installer.
- [ ] Pemindaian keamanan: gitleaks, semgrep, dan `dotnet list package --vulnerable`, tanpa secret asli dan tanpa paket rentan.
- [ ] Tidak ada file `*.new`, `.env`, atau artefak build yang ikut ter-commit.
- [ ] Aplikasi dibuka offline tanpa popup update upstream.

Sebagai konteks, sebelum rename verifikasi Fase 1 sampai 3 dan bersih-bersih akhir sudah hijau (test Core dan Engines lulus, 18 rute konversi lulus, tiga scanner bersih secara substansi). Checklist di atas adalah pengulangan sesudah rename, bukan pengganti catatan itu.

## Lisensi dan atribusi

Verto adalah fork dari Filee, perangkat lunak bebas berlisensi MIT. Copyright (c) 2026 Myeonggu Kim (KnifeLemon) and Filee contributors. Pemberitahuan copyright dan teks lisensi MIT upstream dipertahankan apa adanya di [LICENSE](LICENSE), sesuai syarat lisensinya, dan pemberitahuan pihak ketiga di [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) dipangkas mengikuti komponen yang masih tersisa. Model RMBG-1.4 bukan bagian dari repo ini dan tunduk pada lisensi non-komersial BRIA.

## Catatan merge

PR ini disiapkan untuk direview dan di-merge sendiri oleh Juan ke `main` di fork `juanKuganda/Filee2`. Agen tidak membuat PR ini atas nama Juan dan tidak akan me-merge-nya. Merge hanya sesudah checklist test di atas hijau dan Juan puas dengan hasil rename serta logo final.
