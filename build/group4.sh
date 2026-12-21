#!/usr/bin/env bash
# Juanvert Fase 1 Kelompok 4: hapus converter/reader Archives.
# Dipertahankan persis: ArchiveSafety.cs, CompoundFile.cs, Crc32.cs,
# SevenZip.cs, ArchiveFiles.cs (SevenZip dipakai EngineInstaller untuk
# ekstrak paket nsis; ArchiveFiles dipakai SevenZip.DecodeAsync).
# Aman dijalankan ulang sebagian: .new yang sudah diterapkan tidak ada lagi,
# file yang sudah ter-git-rm dilewati, commit dilewati bila tidak ada perubahan.
set -u
cd ~/Filee2 || exit 1
branch=$(git branch --show-current)
echo "Branch: $branch"
if [ "$branch" != "fase1-scope" ]; then echo "STOP: branch bukan fase1-scope"; exit 1; fi

# Terapkan semua .new dari agen lain di src dan tests (di luar bin/obj).
find src tests \( -name bin -o -name obj \) -prune -o -name '*.new' -type f -print0 |
while IFS= read -r -d '' f; do
  echo "Terapkan $f -> ${f%.new}"
  mv -f "$f" "${f%.new}"
done

# Penjaga daftar simpan: berhenti sebelum menghapus apa pun bila ada yang hilang.
keep=(
  src/Filee.Engines/Archives/ArchiveSafety.cs
  src/Filee.Engines/Archives/CompoundFile.cs
  src/Filee.Engines/Archives/Crc32.cs
  src/Filee.Engines/Archives/SevenZip.cs
  src/Filee.Engines/Archives/ArchiveFiles.cs
)
for f in "${keep[@]}"; do
  if [ ! -f "$f" ]; then echo "STOP: file simpan hilang: $f"; exit 1; fi
done
echo "File simpan lengkap: ${keep[*]}"

# Daftar git-rm Kelompok 4 sesuai rencana. Yang sudah tidak ada dilewati
# supaya skrip aman dijalankan ulang setelah git rm / commit sebagian.
remove=(
  src/Filee.Engines/Archives/AlzReader.cs
  src/Filee.Engines/Archives/ArchiveConverter.cs
  src/Filee.Engines/Archives/ArchiveExtractor.cs
  src/Filee.Engines/Archives/ArchivePacker.cs
  src/Filee.Engines/Archives/BoundedStream.cs
  src/Filee.Engines/Archives/Bsp.cs
  src/Filee.Engines/Archives/Bzip2Decoder.cs
  src/Filee.Engines/Archives/CueSheet.cs
  src/Filee.Engines/Archives/EggReader.cs
  src/Filee.Engines/Archives/FolderIsoConverter.cs
  src/Filee.Engines/Archives/GamePacks.cs
  src/Filee.Engines/Archives/Gma.cs
  src/Filee.Engines/Archives/LzipReader.cs
  src/Filee.Engines/Archives/MsiDatabase.cs
  src/Filee.Engines/Archives/MsiPackage.cs
  src/Filee.Engines/Archives/Vpk.cs
  tests/Filee.Engines.Tests/ArchiveBuilders.cs
  tests/Filee.Engines.Tests/ArchiveIsoTests.cs
  tests/Filee.Engines.Tests/ArchivePasswordTests.cs
  tests/Filee.Engines.Tests/BinCueTests.cs
  tests/Filee.Engines.Tests/BspTests.cs
  tests/Filee.Engines.Tests/FolderArchives1345Tests.cs
  tests/Filee.Engines.Tests/FolderIso632Tests.cs
  tests/Filee.Engines.Tests/GamePackTests.cs
  tests/Filee.Engines.Tests/GmaPackTests.cs
  tests/Filee.Engines.Tests/GmaTests.cs
  tests/Filee.Engines.Tests/IsoVolumeLabelTests.cs
  tests/Filee.Engines.Tests/MsiBuilder.cs
  tests/Filee.Engines.Tests/MsiTests.cs
  tests/Filee.Engines.Tests/QuirkyZip.cs
  tests/Filee.Engines.Tests/Udf1443Tests.cs
  tests/Filee.Engines.Tests/VpkTests.cs
  tests/Filee.App.Tests/FolderArchives1345Tests.cs
  tests/Filee.App.Tests/FolderIso632Tests.cs
  tests/Filee.App.Tests/AskIsoLabelTests.cs
  tests/Filee.Cli.Tests/UdfOptionsTests.cs
  src/Filee.App/Views/AskArchivePasswordWindow.axaml
  src/Filee.App/Views/AskArchivePasswordWindow.axaml.cs
  src/Filee.App/Views/AskIsoLabelWindow.axaml
  src/Filee.App/Views/AskIsoLabelWindow.axaml.cs
  src/Filee.App/ViewModels/AskIsoLabelViewModel.cs
  src/Filee.App/ViewModels/IsoLabelText.cs
)
for f in "${remove[@]}"; do
  if git ls-files --error-unmatch -- "$f" >/dev/null 2>&1; then
    git rm -r -- "$f" || { echo "STOP: git rm gagal: $f"; git status --short; exit 1; }
  elif [ -e "$f" ]; then
    # Sudah tidak terlacak (mis. hasil .new) tapi masih ada di disk.
    echo "Hapus file tak terlacak: $f"
    rm -f -- "$f"
  else
    echo "Lewati (sudah tidak ada): $f"
  fi
done

# Pastikan daftar simpan tidak ikut terhapus.
for f in "${keep[@]}"; do
  if [ ! -f "$f" ]; then echo "STOP: file simpan ikut terhapus: $f"; git status --short; exit 1; fi
done

# Gerbang grep sesudah git rm, sebelum build: referensi simbol arsip yang
# dihapus di luar file yang dipertahankan. Hanya ditampilkan, tidak
# menggagalkan skrip; build di bawah yang jadi hakim.
echo "Gerbang grep referensi simbol arsip yang dihapus (di luar file simpan):"
grep -rnwE "AlzReader|ArchiveConverter|ArchiveExtractor|ArchivePacker|BoundedStream|Bsp|Bzip2Decoder|CueSheet|EggReader|FolderIsoConverter|GamePacks|Gma|LzipReader|MsiDatabase|MsiPackage|Vpk|PackItem|AskIsoLabel|AskArchivePassword" \
  src tests --include='*.cs' --include='*.axaml' --exclude-dir=bin --exclude-dir=obj \
  | grep -v "src/Filee.Engines/Archives/ArchiveSafety.cs\|src/Filee.Engines/Archives/CompoundFile.cs\|src/Filee.Engines/Archives/Crc32.cs\|src/Filee.Engines/Archives/SevenZip.cs\|src/Filee.Engines/Archives/ArchiveFiles.cs" \
  || true
echo "(akhir gerbang grep, lanjut build)"

"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx
if [ $? -eq 0 ]; then
  git add -A
  if git diff --cached --quiet; then
    echo "Build lolos, tidak ada perubahan untuk di-commit (mungkin sudah ter-commit)."
  else
    git commit -m "Juanvert: hapus Archives, ArchiveSafety dan SevenZip tetap" || { echo "STOP: commit gagal"; git status --short; exit 1; }
  fi
  git status --short
  git log -1 --oneline
else
  echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."
  git status --short
  exit 1
fi
