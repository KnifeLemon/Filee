# Installer per-user, menu Windows 11, dan migrasi Juanvert ke Verto

Dokumen ini menjelaskan installer Verto tanpa signing berbayar, menu klik
kanan tingkat atas Windows 11 dengan identitas paket Verto, dan cara
instalasi Juanvert lama (nama Verto sebelum rename) dimigrasikan saat
Verto dipasang. File implementasi rename ini dikirim sebagai `.new`:
belum aktif, belum ter-commit, belum dibangun, belum terpasang. Juan yang
memutuskan kapan mengaktifkannya (mengganti nama `.new` jadi nama polos,
menghapus file Juanvert lama dari repo) dan menjalankan ujinya.

## Ringkasan keputusan

| Hal | Pilihan | Alasan |
|---|---|---|
| Installer | Skrip PowerShell per-user di dalam bundle zip | Tanpa admin, tanpa sertifikat, bisa diaudit baris per baris sebelum jalan |
| Folder pasang | `%LocalAppData%\Programs\Verto` | Folder sendiri, tidak menimpa folder Juanvert lama, tidak butuh hak admin |
| Update Verto | Staging, lalu tukar folder, folder Verto lama jadi `Verto.backup-<timestamp>` | Instalasi yang jalan tidak ditimpa di tempat, rollback tinggal ganti nama |
| Migrasi Juanvert | Entri lama dibersihkan installer, folder lama jadi `Juanvert.backup-<timestamp>` | Tidak ada menu dobel, jalan pulang tetap ada, tidak ada yang dihapus permanen |
| Data | `%APPDATA%\Juanvert` dan `%APPDATA%\Verto` tidak disentuh installer, selain file judul menu yang ditulis installer sendiri | Pengaturan pengguna bukan urusan installer; migrasi data milik aplikasi atau salin manual |
| Menu klasik | Verb HKCU `*\shell\Verto`, label Konversi dengan Verto | Muncul di Show more options Windows 11 |
| Menu tingkat atas Win11 | Paket sparse MSIX unsigned `Verto.ExplorerMenu`, CLSID baru | Jalur resmi Microsoft untuk IExplorerCommand di menu baru; CLSID baru supaya paket lama dan baru tidak berebut |
| Signing | Tidak ada (gratis) | Konsekuensinya di bagian SmartScreen, dibaca sebelum membagikan bundle |

Installer Verto memakai skrip sendiri (`build/verto-build-installer.ps1`),
bukan memakai ulang installer Filee asli: GUID uninstall, nama folder, dan identitas
paketnya milik Filee, memakainya bisa menimpa registrasi Filee asli.

## Identitas (terpisah total dari Filee dan dari Juanvert lama)

| Identitas | Filee asli | Juanvert lama | Verto |
|---|---|---|---|
| Nama paket sparse | `Filee.ExplorerMenu` | `Juanvert.ExplorerMenu` | `Verto.ExplorerMenu` |
| Publisher paket | `CN=Filee, OID.2.25...=1` | `CN=Juanvert, OID.2.25...=1` | `CN=Verto, OID.2.25...=1` |
| CLSID menu | `6DB0E670-807F-4D22-BE3F-20492D0F4AB1` | `32E9C8F6-8FD7-4BFB-A06B-3D0F7E9293B5` | `14F8E9BC-682E-4487-8398-258DA3B7BFAF` |
| Exe yang dijalankan DLL | `Filee.exe` | `Juanvert.exe` | `Verto.exe` |
| DLL menu | `FileeExplorerMenu.dll` | `JuanvertExplorerMenu.dll` | `VertoExplorerMenu.dll` |
| File judul menu | `%APPDATA%\Filee\explorer-menu.txt` | `%APPDATA%\Juanvert\explorer-menu.txt` | `%APPDATA%\Verto\explorer-menu.txt` |
| Prefix file daftar seleksi besar | `Filee-convert-` | `Juanvert-convert-` | `Verto-convert-` |
| Folder pasang | milik Filee | `%LocalAppData%\Programs\Juanvert` | `%LocalAppData%\Programs\Verto` |
| Entri uninstall | GUID Filee | `HKCU\...\Uninstall\Juanvert` | `HKCU\...\Uninstall\Verto` |

OID `2.25.311729368913984317654407730594956997722` bukan nomor identitas
Verto. Itu penanda khusus Microsoft: paket unsigned wajib memuat OID itu
di Publisher supaya tidak pernah bisa menyamar sebagai paket bertanda
tangan. Yang membedakan Verto dari Filee dan Juanvert adalah `CN=Verto`
dan nama paketnya, sehingga package family name-nya berbeda.

CLSID Verto sengaja dibuat baru, bukan mewarisi CLSID Juanvert. Selama
migrasi, paket lama dan baru bisa sama-sama terdaftar sebentar; CLSID
yang sama di dua paket membuat Windows memilih salah satu secara tidak
terprediksi dan registrasi yang kalah jadi yatim. Dengan CLSID baru,
keduanya bersih terpisah dan installer melepas paket lama sesudah paket
Verto terdaftar.

Sekali identitas Verto pernah terdaftar di PC mana pun, jangan diubah.
Mengubah nama paket atau CLSID berarti paket lain: registrasi lama jadi
yatim dan menu bisa dobel. Versi manifest sengaja tetap `1.0.0.0`
terpisah dari versi aplikasi, karena DLL dimuat dari folder install
(external location) dan ikut ter-update bersama aplikasi. Update aplikasi
biasa tidak butuh registrasi ulang dan tidak butuh UAC lagi. Naikkan
versi manifest hanya bila manifestnya sendiri berubah.

## Migrasi instalasi Juanvert lama

Migrasi berjalan otomatis di akhir `Install-Verto.ps1`, sesudah Verto
terpasang, integrasi Verto tertulis, dan (bila diminta) paket menu Verto
terdaftar. Urutan ini disengaja: bila langkah Verto gagal di tengah,
entri dan folder Juanvert lama masih utuh sebagai jalan pulang.
Pembersihan Juanvert yang gagal tidak menggagalkan instalasi Verto,
hanya diperingatkan supaya bisa dibersihkan manual.

Yang dibersihkan, masing-masing hanya bila terbukti milik Juanvert lama:

- Verb klik kanan klasik `HKCU\Software\Classes\*\shell\Juanvert`,
  hanya bila perintahnya menunjuk `Juanvert.exe`.
- Nilai `Run\Juanvert`, hanya bila menunjuk `Juanvert.exe`.
- Shortcut `Juanvert.lnk` di Send To, Start Menu, dan Desktop, hanya
  bila targetnya berakhiran `Juanvert.exe`. Shortcut bernama sama
  dengan target lain dibiarkan dan diperingatkan.
- Entri uninstall `HKCU\...\Uninstall\Juanvert`, hanya bila
  `DisplayName` atau `InstallLocation`-nya Juanvert.
- File judul menu `%APPDATA%\Juanvert\explorer-menu.txt`, hanya bila
  isinya persis judul lama. Itu file integrasi yang ditulis installer
  lama, bukan data pengguna; tanpa dihapus, DLL lama yang gagal dilepas
  masih menampilkan menu Juanvert.
- Paket `Juanvert.ExplorerMenu`: dilepas untuk semua user dalam prompt
  UAC yang sama bila `-Win11Menu` dipakai; tanpa `-Win11Menu` dicoba
  per-user, dan perintah adminnya dicetak bila gagal.
- Folder `%LocalAppData%\Programs\Juanvert` diganti nama jadi
  `Juanvert.backup-<timestamp>`, hanya bila berisi `Juanvert.exe` dan
  tidak berisi `Filee.exe`. Tidak dihapus, dan
  `-DeleteBackupAfterSuccess` tidak ikut menghapus backup migrasi ini.
  Bila ganti nama gagal (DLL menu lama masih termuat di `explorer.exe`),
  installer memperingatkan dan folder dibiarkan; restart Explorer atau
  sign out, lalu ganti nama atau hapus manual.

Yang tidak disentuh migrasi:

- Data `%APPDATA%\Juanvert` dan `%APPDATA%\Verto`. Installer tidak
  memindah, menyalin, atau menghapusnya. Konsekuensi yang harus
  diketahui: bila aplikasi Verto membaca `%APPDATA%\Verto`, pengaturan
  lama tetap tinggal di folder Juanvert dan Verto terlihat seperti
  instalasi baru sampai aplikasi memigrasikan datanya sendiri atau Juan
  menyalin isinya manual (tutup Verto dulu, salin isi
  `%APPDATA%\Juanvert` ke `%APPDATA%\Verto`, buka Verto, periksa).
  Keputusan migrasi data ada di sisi aplikasi, bukan installer.
- Registrasi Filee asli, termasuk paket `Filee.ExplorerMenu`. Menu
  Filee dan Verto bisa muncul berdampingan sampai paket Filee dilepas
  manual; installer hanya memperingatkan.
- Folder backup mana pun (`Verto.backup-*`, `Juanvert.backup-*`,
  `Verto.removed-*`). Menghapusnya selalu keputusan manual Juan.

Installer juga menolak memasang Verto ke folder Juanvert lama atau
folder yang berisi `Juanvert.exe`/`Filee.exe`, dan menolak jalan bila
Verto dari folder tujuan atau Juanvert dari folder lama sedang berjalan
(termasuk di tray). Ia tidak pernah membunuh proses.

Jalur manual tanpa bundle: `build/verto-integrate.ps1` menulis entri
Verto lalu membersihkan verb, Run, dan shortcut Juanvert lama dengan
penjagaan yang sama, tapi tidak melepas paket `Juanvert.ExplorerMenu`
dan tidak mengganti nama folder lama. Keduanya tetap perlu installer
atau langkah manual di atas.

Rollback migrasi: tutup Verto, lepas integrasi Verto
(`verto-uninstall.ps1 -Remove` di folder Verto, foldernya jadi
`Verto.removed-<timestamp>`), ganti nama `Juanvert.backup-<timestamp>`
kembali jadi `Juanvert`, lalu daftarkan lagi integrasi lamanya dari
folder itu. Paket menu Juanvert yang sudah dilepas perlu didaftarkan
ulang dengan UAC bila menu tingkat atasnya mau kembali. Data tidak ikut
berpindah dalam rollback, sama seperti saat migrasi.

## Kenapa menu tingkat atas butuh UAC satu kali

Menu tingkat atas Windows 11 hanya menerima ekstensi `IExplorerCommand`
yang dideklarasikan paket dengan identitas (sparse package). Tidak ada
jalur registry per-user untuk menu baru itu, verb registry klasik hanya
muncul di Show more options.

Paket sparse Verto tidak bertanda tangan. Menurut Microsoft, paket
unsigned yang berisi konten executable harus dipasang untuk semua user,
jadi `Add-AppxPackage -AllowUnsigned -ExternalLocation <folder install>`
harus jalan dari PowerShell elevated. Praktiknya: satu prompt UAC saat
pertama kali memasang menu, sesudah itu tidak lagi untuk update aplikasi.
Prompt yang sama sekalian melepas paket Juanvert lama untuk semua user,
jadi migrasi tidak menambah prompt kedua.

Konsekuensi yang harus diketahui:

- Paket menu terdaftar untuk semua user di PC itu, sedangkan aplikasinya
  per-user di profil Juan. User lain di PC yang sama akan melihat entri
  menu yang menunjuk folder di profil Juan, yang mungkin tidak bisa
  mereka akses. Untuk PC pribadi satu user ini tidak masalah.
- Melepas paketnya bisa butuh admin juga. Installer mencoba melepas
  tanpa admin dulu, dan mencetak perintah adminnya bila gagal.
- Microsoft memosisikan paket unsigned untuk pengujian cepat, bukan
  distribusi luas. Untuk pemakaian pribadi Juan jalur ini sah dan resmi,
  tapi jangan jadikan ini cara membagikan Verto ke publik.

Sumber: Microsoft Learn, Create an unsigned MSIX package
(https://learn.microsoft.com/en-us/windows/msix/package/unsigned-package).

## Batas SmartScreen dan Smart App Control (jujur)

Tanpa sertifikat code-signing berbayar, ini yang terjadi:

- `Install-Verto.ps1`, `Verto.exe`, dan DLL menu tidak bertanda tangan
  Authenticode. Bila bundle diunduh dari internet (zip dari GitHub,
  Drive, dan sejenisnya), Windows SmartScreen dapat menampilkan Windows
  protected your PC, Unknown publisher, dan pengguna harus klik More
  info lalu Run anyway. Skrip PowerShell dari internet juga bisa
  terblokir execution policy, karena itu perintah uji memakai
  `-ExecutionPolicy Bypass` secara eksplisit.
- Smart App Control di Windows 11 bisa lebih keras: memblokir executable
  unsigned yang belum punya reputasi, tanpa tombol Run anyway. Tidak ada
  pengecualian per aplikasi yang bisa diatur installer.
- Sertifikat self-signed tidak membantu. Microsoft menyatakan perilaku
  SmartScreen untuk self-signed sama dengan tanpa tanda tangan.
- Reputasi SmartScreen untuk file unsigned melekat pada hash file itu
  saja. Setiap versi baru mulai dari nol lagi, reputasi tidak pindah
  antar versi tanpa identitas penerbit bertanda tangan yang sama.
  Rename Juanvert ke Verto juga memulai reputasi dari nol.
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

Sumber: Microsoft Learn, SmartScreen reputation for Windows app
developers
(https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

## File implementasi

| File | Fungsi |
|---|---|
| `build/verto-release.ps1` | Satu perintah rilis publik: publish, bangun menu Win11, bungkus bundle, lalu zip `Releases/Verto-1.0-win-x64.zip` plus file hash `.sha256` di sampingnya. Tidak memasang, tidak mendaftarkan paket, tidak menandatangani, tidak menimpa/menghapus apa pun |
| `build/verto-publish.ps1` | Publish paket mandiri ke `Releases/Verto-1.0-win-x64` (`Verto.exe`, `verto-cli.exe`; `-Zip` membuat zip payload-only `Verto-1.0-win-x64-portable.zip`), menolak sisa artefak Juanvert |
| `build/verto-integrate.ps1` | Integrasi klasik per-user Verto plus pembersihan entri Juanvert lama, tanpa UAC |
| `build/verto-explorer-menu-AppxManifest.xml` | Manifest paket sparse `Verto.ExplorerMenu` |
| `build/tools/make-verto-explorer-package.cs` | Mengepak `.msix` unsigned lewat API packaging Windows, menolak manifest beridentitas Filee atau Juanvert |
| `build/verto-build-explorer-menu.ps1` | Membangkitkan DLL Verto dari sumber C Filee dengan penggantian identitas terverifikasi, mengompilasi dengan Zig, mengepak MSIX |
| `build/verto-installer.ps1` | Installer/uninstaller per-user, staging dan backup, integrasi, migrasi Juanvert, registrasi menu Win11 opsional |
| `build/verto-build-installer.ps1` | Membungkus publish dan menu jadi bundle `Verto-<versi>-win-x64-Setup` plus zip, `PANDUAN-INSTALL.md` untuk pengguna, dan `SHA256SUMS.txt` atas semua file bundle selain dirinya |
| `docs/VERTO-INSTALLER.md` | Dokumen ini |

DLL menu tidak di-fork sebagai file C baru. Skrip build menyalin
`src/Filee.ExplorerMenu/FileeExplorerMenu.c`, menerapkan delapan
penggantian identitas yang terdaftar eksplisit (CLSID, judul, path file
judul, prefix daftar, nama exe, nama fungsi), dan berhenti keras bila
satu penggantian tidak ketemu atau sisa identitas Filee masih ada. Jadi
perbaikan upstream di DLL ikut terbawa, dan perubahan upstream yang
menyentuh identitas membuat build gagal dengan pesan jelas, bukan
diam-diam menghasilkan DLL Filee.

Dua sisa utang di sisi aplikasi, di luar file installer ini:

- `CommandLine.ListFilePrefix` harus `Verto-convert-` supaya aplikasi
  menghapus file daftar seleksi besar yang ditulis DLL Verto, dan
  idealnya ikut membersihkan sisa `Juanvert-convert-`/`Filee-convert-`
  di `%TEMP%`. Membaca daftarnya tetap jalan; tanpa itu file
  sementaranya tertinggal untuk seleksi yang sangat besar (di atas
  sekitar 32 ribu karakter command line).
- Migrasi data `%APPDATA%\Juanvert` ke `%APPDATA%\Verto` (bila folder
  data aplikasi ikut berganti nama) harus dilakukan aplikasi sendiri
  saat pertama jalan, atau disalin manual. Installer sengaja tidak
  menyentuh data.

Publish dan installer menerima assembly `Filee.dll` maupun `Verto.dll`
(beserta deps.json/runtimeconfig.json pasangannya), jadi rename
AssemblyName di sisi aplikasi tidak mematahkan jalur ini. Nama exe
hasil akhir selalu `Verto.exe`.

## Rilis publik satu perintah

```powershell
pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1 -DryRun
pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1
```

`-DryRun` hanya memeriksa prasyarat (PowerShell 7, dotnet,
`engines/rhwp`, Zig, tabrakan nama) dan mencetak rencana. Perintah
kedua menjalankan publish, build menu Windows 11, dan pembungkusan
bundle secara berurutan, lalu menghasilkan:

```text
Releases/Verto-1.0-win-x64.zip
  Verto-1.0-win-x64/
    Install-Verto.ps1     installer per-user, tanpa admin
    PANDUAN-INSTALL.md    panduan singkat untuk pengguna
    VERTO-INSTALLER.md    dokumen ini
    SHA256SUMS.txt        hash semua file bundle selain dirinya
    app/                  payload (Verto.exe, verto-cli.exe, DLL,
                          engines/rhwp, VertoExplorerMenu.dll/.msix)
Releases/Verto-1.0-win-x64.zip.sha256
```

Terbitkan file `.sha256` di samping zip supaya pengunduh bisa
memverifikasi unduhannya. Zip ini berbeda dari
`Verto-1.0-win-x64-portable.zip` hasil `verto-publish.ps1 -Zip` yang
isinya payload saja tanpa installer; namanya sengaja dibedakan.

Skrip rilis tidak memasang apa pun dan tidak meminta UAC. Di PC
pengguna, pemasangan per-user berjalan tanpa admin, dan menu tingkat
atas Windows 11 tetap langkah terpisah sesudahnya
(`Install-Verto.ps1 -Win11Menu`, satu UAC, lihat bagian menu di atas).
Bundle tetap unsigned dengan batas SmartScreen dan Smart App Control
seperti dijelaskan di atas dan di `PANDUAN-INSTALL.md`; jangan
menjanjikan sebaliknya di halaman unduhan. Skrip menolak menimpa zip,
file hash, atau folder kerja `Releases/Verto-1.0-win-x64-work` yang
sudah ada, dan folder kerja itu dibiarkan sesudah selesai untuk
diperiksa (hapus manual bila tidak perlu).

## Cara Juan menguji (berurutan, berhenti di langkah yang gagal)

Langkah 1 sampai 3 di bawah adalah jalur manual per tahap. Jalur satu
perintah di atas menjalankan ketiganya sekaligus; uji manual tetap
berguna untuk memeriksa hasil tiap tahap sebelum rilis pertama.

Prasyarat: identitas Verto di kode aplikasi sudah diterapkan, Zig sudah
terunduh di `build/.cache` (pernah menjalankan
`build/verto-build-explorer-menu.ps1`), dan Verto serta Juanvert lama ditutup
dari tray sebelum langkah pasang. Tidak ada langkah di bawah yang
menyentuh registrasi Filee atau data `%APPDATA%`.

1. Publish paket Verto (hanya menulis ke `Releases`):

   ```powershell
   pwsh build/verto-publish.ps1 -Zip
   ```

   Periksa `Releases/Verto-1.0-win-x64/Verto.exe` dan zip-nya. Uji
   terisolasi dengan folder data sementara mengikuti petunjuk yang
   dicetak skrip.

2. Bangun menu Windows 11 (hanya menulis ke `build/.cache`):

   ```powershell
   pwsh -ExecutionPolicy Bypass -File build/verto-build-explorer-menu.ps1
   ```

   Periksa log penggantian identitas dan hasil
   `build/.cache/verto-explorer-menu/VertoExplorerMenu.dll` serta
   `.msix`.

3. Bungkus bundle installer (hanya menulis ke `Releases`):

   ```powershell
   pwsh -ExecutionPolicy Bypass -File build/verto-build-installer.ps1
   ```

4. Dry run installer, tidak menulis apa pun. Baris migrasi harus
   menyebut sisa Juanvert lama yang terdeteksi di PC ini:

   ```powershell
   pwsh -ExecutionPolicy Bypass -File Releases/Verto-1.0.0-win-x64-Setup/Install-Verto.ps1 -DryRun
   ```

5. Pasang per-user tanpa menu tingkat atas dulu. Tutup Verto dan
   Juanvert dari tray:

   ```powershell
   pwsh -ExecutionPolicy Bypass -File Releases/Verto-1.0.0-win-x64-Setup/Install-Verto.ps1
   ```

   Uji: buka Verto dari Start Menu; klik kanan file, Show more options,
   Konversi dengan Verto; pastikan tidak ada lagi entri Konversi dengan
   Juanvert, shortcut Juanvert, atau entri uninstall Juanvert; folder
   lama sekarang bernama `Juanvert.backup-<timestamp>`. Periksa juga
   pengaturan: bila Verto terlihat seperti instalasi baru, itu soal
   migrasi data di atas, bukan installer menghapus apa pun.

6. Baru pasang menu tingkat atas (satu UAC, sekalian melepas paket
   Juanvert lama bila masih terdaftar):

   ```powershell
   pwsh -ExecutionPolicy Bypass -File Releases/Verto-1.0.0-win-x64-Setup/Install-Verto.ps1 -Win11Menu
   ```

   Langkah ini memasang ulang folder yang sama (backup Verto baru
   dibuat) lalu mendaftarkan paket. Klik kanan satu file: Konversi
   dengan Verto harus muncul di menu tingkat atas, tanpa entri Juanvert
   di sampingnya. Bila belum muncul, restart File Explorer atau sign
   out/in sekali. Uji juga seleksi banyak file.

7. Uji lepas, bila mau memastikan uninstall bersih:

   ```powershell
   pwsh -ExecutionPolicy Bypass -File "$env:LocalAppData\Programs\Verto\verto-uninstall.ps1" -Remove
   ```

   Folder aplikasi diganti nama jadi `Verto.removed-<timestamp>`, bukan
   dihapus permanen. Paket menu Verto dilepas, data tetap ada, backup
   migrasi Juanvert tetap ada. Pasang lagi dengan langkah 5 dan 6 untuk
   kembali.

Rollback update Verto kapan pun: tutup Verto, ganti nama folder
`%LocalAppData%\Programs\Verto` jadi nama lain, lalu ganti nama folder
`Verto.backup-<timestamp>` kembali jadi `Verto`. Paket menu tetap
menunjuk path yang sama, jadi tidak perlu registrasi ulang.

## Risiko yang tersisa

- Belum ada yang dibangun atau dipasang dari file rename ini. Sintaks
  PowerShell dan transformasi DLL baru terverifikasi dari pembacaan kode
  dan sumber upstream, bukan dari eksekusi. Langkah uji di atas adalah
  verifikasi pertamanya, dan uji migrasi pertama sebaiknya di PC Juan
  sendiri dengan folder Juanvert lama yang memang mau dimigrasikan,
  sesudah `-DryRun` dibaca.
- Migrasi data belum diputuskan di sisi aplikasi. Tanpa migrasi data,
  pengguna lama kehilangan pengaturan secara tampilan (file lama utuh
  di `%APPDATA%\Juanvert`, tapi tidak dibaca Verto).
- DLL menu berjalan di dalam `explorer.exe`. Bug di DLL bisa membuat
  Explorer lambat atau crash saat klik kanan. Kode DLL-nya sendiri sama
  dengan upstream yang sudah teruji, yang berubah hanya identitas, tapi
  tetap uji klik kanan di folder berisi banyak file.
- Saat update atau migrasi, bila DLL lama masih termuat di Explorer,
  ganti nama folder bisa gagal. Installer mengembalikan folder Verto
  lama (rollback) atau memperingatkan folder Juanvert lama belum
  terganti nama, dan meminta restart Explorer atau sign out, bukan
  memaksa.
- Paket menu Verto dan Juanvert sama-sama terdaftar untuk semua user
  selama jendela migrasi. Di PC banyak user, user lain bisa melihat dua
  entri menu sebentar, atau entri yang menunjuk profil Juan.
- Logo di dalam paket MSIX masih memakai `filee.png` dari aset
  aplikasi. Logo itu hanya tampil di daftar paket Windows, menu memakai
  ikon `Verto.exe`. Ganti bila Juan mau aset Verto khusus.
- Bundle zip unsigned yang dibagikan ke orang lain akan memicu
  SmartScreen dan mungkin diblokir Smart App Control. Untuk Juan
  sendiri di PC sendiri, jalur ini cukup.

## Cuplikan README (bila Juan mengaktifkan file ini)

```markdown
## Installer dan menu Windows 11

Bundle installer per-user (tanpa admin, tanpa signing), menu klik kanan
tingkat atas Windows 11, dan migrasi instalasi Juanvert lama dijelaskan
di `docs/VERTO-INSTALLER.md`, termasuk batas SmartScreen untuk file
unsigned dan cara mengujinya.
```
