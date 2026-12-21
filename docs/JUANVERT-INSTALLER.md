# Installer per-user dan menu Windows 11 Juanvert

Dokumen ini menjelaskan rancangan installer Juanvert tanpa signing berbayar
dan menu klik kanan tingkat atas Windows 11 dengan identitas paket baru.
Semua file implementasinya masih berakhiran `.new`: belum aktif, belum
ter-commit, belum dibangun, belum terpasang. Juan yang memutuskan kapan
mengganti namanya (menghapus `.new`) dan menjalankan ujinya.

## Ringkasan keputusan

| Hal | Pilihan | Alasan |
|---|---|---|
| Installer | Skrip PowerShell per-user di dalam bundle zip | Tanpa admin, tanpa sertifikat, bisa diaudit baris per baris sebelum jalan |
| Folder pasang | `%LocalAppData%\Programs\Juanvert` | Sama dengan instalasi portable sekarang, tidak butuh hak admin |
| Update | Staging, lalu tukar folder, folder lama jadi `.backup-<timestamp>` | Instalasi yang jalan tidak ditimpa di tempat, rollback tinggal ganti nama |
| Menu klasik | Verb HKCU `*\shell\Juanvert` | Sudah jalan lewat `juanvert-integrate.ps1`, muncul di Show more options |
| Menu tingkat atas Win11 | Paket sparse MSIX unsigned `Juanvert.ExplorerMenu` | Jalur resmi Microsoft untuk IExplorerCommand di menu baru |
| Signing | Tidak ada (gratis) | Konsekuensinya di bagian SmartScreen, dibaca sebelum membagikan bundle |

Installer Filee asli (`src/Filee.Setup`, `build/build-installer.ps1`) sengaja
tidak dipakai ulang: GUID uninstall, nama folder, dan identitas paketnya
milik Filee, memakainya bisa menimpa registrasi Filee asli.

## Identitas baru (terpisah total dari Filee)

| Identitas | Filee asli | Juanvert |
|---|---|---|
| Nama paket sparse | `Filee.ExplorerMenu` | `Juanvert.ExplorerMenu` |
| Publisher paket | `CN=Filee, OID.2.25.311729368913984317654407730594956997722=1` | `CN=Juanvert, OID.2.25.311729368913984317654407730594956997722=1` |
| CLSID menu | `6DB0E670-807F-4D22-BE3F-20492D0F4AB1` | `32E9C8F6-8FD7-4BFB-A06B-3D0F7E9293B5` |
| Exe yang dijalankan DLL | `Filee.exe` | `Juanvert.exe` |
| File judul menu | `%APPDATA%\Filee\explorer-menu.txt` | `%APPDATA%\Juanvert\explorer-menu.txt` |
| Prefix file daftar seleksi besar | `Filee-convert-` | `Juanvert-convert-` |
| Entri uninstall | GUID Filee | `HKCU\...\Uninstall\Juanvert` (nama polos) |

OID `2.25.311729368913984317654407730594956997722` bukan nomor identitas
Juanvert. Itu penanda khusus Microsoft: paket unsigned wajib memuat OID itu
di Publisher supaya tidak pernah bisa menyamar sebagai paket bertanda
tangan. Yang membedakan Juanvert dari Filee adalah `CN=Juanvert` dan nama
paketnya, sehingga package family name-nya berbeda.

Sekali identitas ini pernah terdaftar di PC mana pun, jangan diubah.
Mengubah nama paket atau CLSID berarti paket lain: registrasi lama jadi
yatim dan menu bisa dobel. Versi manifest sengaja tetap `1.0.0.0` terpisah
dari versi aplikasi, karena DLL dimuat dari folder install (external
location) dan ikut ter-update bersama aplikasi. Update aplikasi biasa
tidak butuh registrasi ulang dan tidak butuh UAC lagi. Naikkan versi
manifest hanya bila manifestnya sendiri berubah.

## Kenapa menu tingkat atas butuh UAC satu kali

Menu tingkat atas Windows 11 hanya menerima ekstensi `IExplorerCommand`
yang dideklarasikan paket dengan identitas (sparse package). Tidak ada
jalur registry per-user untuk menu baru itu, verb registry klasik hanya
muncul di Show more options.

Paket sparse Juanvert tidak bertanda tangan. Menurut Microsoft, paket
unsigned yang berisi konten executable harus dipasang untuk semua user,
jadi `Add-AppxPackage -AllowUnsigned -ExternalLocation <folder install>`
harus jalan dari PowerShell elevated. Praktiknya: satu prompt UAC saat
pertama kali memasang menu, sesudah itu tidak lagi untuk update aplikasi.

Konsekuensi yang harus diketahui:

- Paket menu terdaftar untuk semua user di PC itu, sedangkan aplikasinya
  per-user di profil Juan. User lain di PC yang sama akan melihat entri
  menu yang menunjuk folder di profil Juan, yang mungkin tidak bisa mereka
  akses. Untuk PC pribadi satu user ini tidak masalah.
- Melepas paketnya bisa butuh admin juga. Installer mencoba melepas tanpa
  admin dulu, dan mencetak perintah adminnya bila gagal.
- Microsoft memosisikan paket unsigned untuk pengujian cepat, bukan
  distribusi luas. Untuk pemakaian pribadi Juan jalur ini sah dan resmi,
  tapi jangan jadikan ini cara membagikan Juanvert ke publik.

Sumber: Microsoft Learn, Create an unsigned MSIX package
(https://learn.microsoft.com/en-us/windows/msix/package/unsigned-package).

## Batas SmartScreen dan Smart App Control (jujur)

Tanpa sertifikat code-signing berbayar, ini yang terjadi:

- `Install-Juanvert.ps1`, `Juanvert.exe`, dan DLL menu tidak bertanda
  tangan Authenticode. Bila bundle diunduh dari internet (zip dari
  GitHub, Drive, dan sejenisnya), Windows SmartScreen dapat menampilkan
  Windows protected your PC, Unknown publisher, dan pengguna harus klik
  More info lalu Run anyway. Skrip PowerShell dari internet juga bisa
  terblokir execution policy, karena itu perintah uji memakai
  `-ExecutionPolicy Bypass` secara eksplisit.
- Smart App Control di Windows 11 bisa lebih keras: memblokir executable
  unsigned yang belum punya reputasi, tanpa tombol Run anyway. Tidak ada
  pengecualian per aplikasi yang bisa diatur installer.
- Sertifikat self-signed tidak membantu. Microsoft menyatakan perilaku
  SmartScreen untuk self-signed sama dengan tanpa tanda tangan.
- Reputasi SmartScreen untuk file unsigned melekat pada hash file itu
  saja. Setiap versi baru mulai dari nol lagi, reputasi tidak pindah antar
  versi tanpa identitas penerbit bertanda tangan yang sama.
- `SHA256SUMS.txt` di bundle hanya membuktikan file sama persis dengan
  yang dibungkus di PC Juan. Itu berguna melawan unduhan rusak atau
  sisipan di tengah jalan bila hash pembandingnya diambil dari saluran
  lain, tapi bukan bukti identitas penerbit dan tidak mengubah
  SmartScreen.
- Di PC Juan sendiri, bundle yang dibangun lokal dan tidak pernah
  diunduh biasanya tidak memicu SmartScreen, karena tidak ada Mark of
  the Web. Itu bukan jaminan untuk PC lain.

Jalur yang benar-benar menghilangkan peringatan hanya Microsoft Store
(ditandatangani Microsoft) atau sertifikat tepercaya plus reputasi yang
terbangun dari unduhan bersih. Keduanya di luar scope gratis ini.

Sumber: Microsoft Learn, SmartScreen reputation for Windows app developers
(https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

## File implementasi (semua masih .new)

| File | Fungsi |
|---|---|
| `build/juanvert-explorer-menu-AppxManifest.xml.new` | Manifest paket sparse `Juanvert.ExplorerMenu` |
| `build/tools/make-juanvert-explorer-package.cs.new` | Mengepak `.msix` unsigned lewat API packaging Windows, menolak manifest beridentitas Filee |
| `build/juanvert-build-explorer-menu.ps1.new` | Membangkitkan DLL Juanvert dari sumber C Filee dengan penggantian identitas terverifikasi, mengompilasi dengan Zig, mengepak MSIX |
| `build/juanvert-installer.ps1.new` | Installer/uninstaller per-user, staging dan backup, integrasi, registrasi menu Win11 opsional |
| `build/juanvert-build-installer.ps1.new` | Membungkus publish dan menu jadi bundle zip plus `SHA256SUMS.txt` |
| `docs/JUANVERT-INSTALLER.md.new` | Dokumen ini |

DLL menu tidak di-fork sebagai file C baru. Skrip build menyalin
`src/Filee.ExplorerMenu/FileeExplorerMenu.c`, menerapkan delapan
penggantian identitas yang terdaftar eksplisit (CLSID, judul, path file
judul, prefix daftar, nama exe, nama fungsi), dan berhenti keras bila satu
penggantian tidak ketemu atau sisa identitas Filee masih ada. Jadi
perbaikan upstream di DLL ikut terbawa, dan perubahan upstream yang
menyentuh identitas membuat build gagal dengan pesan jelas, bukan diam-diam
menghasilkan DLL Filee.

Satu sisa utang di sisi aplikasi: `CommandLine.ListFilePrefix` masih
`Filee-convert-`, jadi aplikasi hanya menghapus file daftar seleksi besar
berprefix lama. DLL Juanvert menulis `Juanvert-convert-*.txt` di `%TEMP%`.
Membaca daftarnya tetap jalan, hanya file sementaranya tertinggal untuk
seleksi yang sangat besar (di atas sekitar 32 ribu karakter command line).
Perbaikannya satu baris: terima kedua prefix di `IsOwnListFile`. Belum
dilakukan di sini karena file aplikasi di luar scope file `.new` ini.

## Cara Juan menguji (berurutan, berhenti di langkah yang gagal)

Prasyarat: folder publish Juanvert ada (`build/juanvert-publish.ps1`),
Zig sudah terunduh di `build/.cache` (pernah menjalankan
`build/build-explorer-menu.ps1`), dan Juanvert ditutup dari tray sebelum
langkah pasang. Tidak ada langkah di bawah yang menyentuh registrasi Filee.

1. Bangun menu Windows 11 (hanya menulis ke `build/.cache`):

   ```powershell
   pwsh -ExecutionPolicy Bypass -File build/juanvert-build-explorer-menu.ps1.new
   ```

   Periksa log penggantian identitas dan hasil
   `build/.cache/juanvert-explorer-menu/JuanvertExplorerMenu.dll` serta
   `.msix`.

2. Bungkus bundle installer (hanya menulis ke `Releases`):

   ```powershell
   pwsh -ExecutionPolicy Bypass -File build/juanvert-build-installer.ps1.new
   ```

3. Dry run installer, tidak menulis apa pun:

   ```powershell
   pwsh -ExecutionPolicy Bypass -File Releases/Juanvert-1.0.0-win-x64-Setup/Install-Juanvert.ps1 -DryRun
   ```

4. Pasang per-user tanpa menu tingkat atas dulu. Tutup Juanvert dari tray.
   Folder portable sekarang menjadi `Juanvert.backup-<timestamp>`, bukan
   dihapus:

   ```powershell
   pwsh -ExecutionPolicy Bypass -File Releases/Juanvert-1.0.0-win-x64-Setup/Install-Juanvert.ps1
   ```

   Uji: buka Juanvert dari Start Menu, klik kanan file, Show more options,
   Konversi dengan Juanvert. Data dan pengaturan lama harus tetap ada
   karena `%APPDATA%\Juanvert` tidak disentuh.

5. Baru pasang menu tingkat atas (satu UAC):

   ```powershell
   pwsh -ExecutionPolicy Bypass -File Releases/Juanvert-1.0.0-win-x64-Setup/Install-Juanvert.ps1 -Win11Menu
   ```

   Langkah ini memasang ulang folder yang sama (backup baru dibuat) lalu
   mendaftarkan paket. Klik kanan satu file: Konversi dengan Juanvert
   harus muncul di menu tingkat atas. Bila belum muncul, restart File
   Explorer atau sign out/in sekali. Uji juga seleksi banyak file.

6. Uji lepas, bila mau memastikan uninstall bersih:

   ```powershell
   pwsh -ExecutionPolicy Bypass -File "$env:LocalAppData\Programs\Juanvert\juanvert-uninstall.ps1" -Remove
   ```

   Folder aplikasi diganti nama jadi `.removed-<timestamp>`, bukan dihapus
   permanen. Paket menu dilepas, data tetap ada. Pasang lagi dengan
   langkah 4 dan 5 untuk kembali.

Rollback manual kapan pun: tutup Juanvert, ganti nama folder
`%LocalAppData%\Programs\Juanvert` jadi nama lain, lalu ganti nama folder
`Juanvert.backup-<timestamp>` kembali jadi `Juanvert`. Paket menu tetap
menunjuk path yang sama, jadi tidak perlu registrasi ulang.

## Risiko yang tersisa

- Belum ada yang dibangun atau dipasang dari file `.new` ini. Sintaks
  PowerShell dan transformasi DLL baru terverifikasi dari pembacaan kode
  dan sumber upstream, bukan dari eksekusi. Langkah uji di atas adalah
  verifikasi pertamanya.
- DLL menu berjalan di dalam `explorer.exe`. Bug di DLL bisa membuat
  Explorer lambat atau crash saat klik kanan. Kode DLL-nya sendiri sama
  dengan upstream yang sudah teruji, yang berubah hanya identitas, tapi
  tetap uji klik kanan di folder berisi banyak file.
- Saat update, bila DLL lama masih termuat di Explorer, ganti nama folder
  bisa gagal. Installer mengembalikan folder lama (rollback) dan meminta
  restart Explorer atau sign out, bukan memaksa.
- Logo di dalam paket MSIX masih memakai `filee.png` dari aset aplikasi.
  Logo itu hanya tampil di daftar paket Windows, menu memakai ikon
  `Juanvert.exe`. Ganti bila Juan mau aset Juanvert khusus.
- Bundle zip unsigned yang dibagikan ke orang lain akan memicu
  SmartScreen dan mungkin diblokir Smart App Control. Untuk Juan sendiri
  di PC sendiri, jalur ini cukup.

## Cuplikan README (bila Juan mengaktifkan file ini)

```markdown
## Installer dan menu Windows 11

Bundle installer per-user (tanpa admin, tanpa signing) dan menu klik kanan
tingkat atas Windows 11 dijelaskan di `docs/JUANVERT-INSTALLER.md`,
termasuk batas SmartScreen untuk file unsigned dan cara mengujinya.
```
