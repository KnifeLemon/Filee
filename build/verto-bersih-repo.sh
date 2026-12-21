#!/usr/bin/env bash
# Verto: gabung bersih repo. Terapkan 74 file .new hasil empat audit,
# hapus sisa Filee dan skrip kerja lama, perbaiki rujukan menggantung,
# build + test, commit + push hanya bila hijau.
# Berhenti pada kegagalan pertama (set -e).
set -e
cd "$HOME/Filee2"

echo "== Cek branch =="
branch=$(git branch --show-current)
echo "branch: $branch"
if [ "$branch" != "fase1-scope" ]; then
  echo "BERHENTI: branch bukan fase1-scope"
  exit 1
fi

echo "== 1. Salin badan PR keluar repo sebelum dihapus =="
cp -f build/pr-verto.md ../pr-verto-body.md
ls -l ../pr-verto-body.md

echo "== 2. Terapkan semua .new (target 74) =="
# src 6, tests 50, build 7, docs/root/.github 11. Folder .github disebut
# eksplisit karena find dari root bisa melewatkannya di beberapa shell.
mapfile -d '' newfiles < <(find src tests build docs .github -name '*.new' -print0; find . -maxdepth 1 -name '*.new' -print0)
echo "ditemukan ${#newfiles[@]} file .new"
if [ "${#newfiles[@]}" -ne 74 ]; then
  echo "BERHENTI: jumlah .new bukan 74, tidak ada yang diterapkan"
  printf '%s\n' "${newfiles[@]}"
  exit 1
fi
count=0
for f in "${newfiles[@]}"; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done
echo "$count file .new diterapkan"
# Pastikan tidak ada .new tersisa di area audit.
left=$(find src tests build docs .github -name '*.new' | wc -l)
left_root=$(find . -maxdepth 1 -name '*.new' | wc -l)
if [ "$left" -ne 0 ] || [ "$left_root" -ne 0 ]; then
  echo "BERHENTI: masih ada .new tersisa ($left + $left_root)"
  exit 1
fi

echo "== 3. git rm sisa Filee dan skrip kerja lama =="
# Daftar persis dari empat audit. File ter-track di-git rm -r -f (modifikasi
# lokal ikut terbuang, memang mau dihapus). File yang ternyata belum
# ter-track (mis. build/pr-verto.md) dihapus biasa supaya tidak gagal
# pathspec. Kegagalan apa pun menghentikan skrip.
remove_list=(
  # src (6)
  src/Filee.App/Controls/MarkTicks.cs
  src/Filee.App/Controls/OrderedVirtualizingStackPanel.cs
  src/Filee.App/Services/MacFileFlags.cs
  src/Filee.Engines/Pdf/PdfContentTokens.cs
  src/Filee.Engines/Pdf/PdfOutlineReader.cs
  src/Filee.App/Assets/Icons/filee.svg
  # tests (3)
  tests/Filee.App.Tests/EngineCopiesCollection.cs
  tests/Filee.Engines.Tests/AiPolicyCollection.cs
  tests/Filee.Engines.Tests/ScelTestFile.cs
  # build (40)
  build/group1.sh
  build/group2.sh
  build/group3.sh
  build/group4.sh
  build/group5.sh
  build/group6a.sh
  build/group6b.sh
  build/group6c.sh
  build/group7.sh
  build/group7b.sh
  build/group7c.sh
  build/fase2.sh
  build/fase3.sh
  build/fase3-fix.sh
  build/fix-core-tests.sh
  build/bersih-akhir.sh
  build/bersih-akhir-fix.sh
  build/sisa-akhir.sh
  build/verto.sh
  build/verto-fix.sh
  build/verto-links.sh
  build/verto-wording.sh
  build/build-installer.ps1
  build/build-explorer-menu.ps1
  build/build-portable.ps1
  build/fetch-portable-engines.ps1
  build/fetch-magick-native.ps1
  build/build-native.py
  build/check-elf-glibc.py
  build/check-macho-minos.py
  build/smoke-portable.ps1
  build/smoke-launch-app.py
  build/sign-windows.ps1
  build/sign-release.ps1
  build/sign-checksums.ps1
  build/new-update-key.ps1
  build/mirror-engines.ps1
  build/tools/make-explorer-package.cs
  build/tools/make-setup.cs
  build/pr-verto.md
  # docs/root (9, media dan readme rekursif)
  CODE_OF_CONDUCT.md
  docs/ADDING-A-LANGUAGE.md
  docs/FOR-IT-ADMINS.md
  docs/FORMAT-RULES.md
  docs/GNOME-WAYLAND.md
  docs/PORTABLE.md
  docs/design/mockup.html
  docs/media
  docs/readme
)
echo "target hapus: ${#remove_list[@]} entri"
for p in "${remove_list[@]}"; do
  if git ls-files --error-unmatch -- "$p" >/dev/null 2>&1 || [ -n "$(git ls-files -- "$p")" ]; then
    git rm -r -f -q -- "$p"
    echo "git rm: $p"
  elif [ -e "$p" ]; then
    rm -rf -- "$p"
    echo "rm (belum ter-track): $p"
  else
    echo "BERHENTI: target hapus tidak ditemukan: $p"
    exit 1
  fi
done

echo "== 4. Perbaiki rujukan menggantung di docs/VERTO-INSTALLER.md =="
"$HOME/AppData/Local/Programs/Python/Python312/python.exe" - <<'PYEOF'
import pathlib, sys
p = pathlib.Path("docs/VERTO-INSTALLER.md")
t = p.read_text(encoding="utf-8")
old1 = "Installer Filee asli (`src/Filee.Setup`, `build/build-installer.ps1`)\nsengaja tidak dipakai ulang:"
new1 = "Installer Verto memakai skrip sendiri (`build/verto-build-installer.ps1`),\nbukan memakai ulang installer Filee asli:"
if old1 not in t:
    sys.exit("BERHENTI: kalimat build-installer.ps1 tidak ketemu persis")
t = t.replace(old1, new1)
if "build/build-explorer-menu.ps1" not in t:
    sys.exit("BERHENTI: rujukan build-explorer-menu.ps1 tidak ketemu")
t = t.replace("build/build-explorer-menu.ps1", "build/verto-build-explorer-menu.ps1")
for dangling in ("build/build-installer.ps1", "build/build-explorer-menu.ps1"):
    if dangling in t:
        sys.exit(f"BERHENTI: rujukan menggantung masih ada: {dangling}")
p.write_text(t, encoding="utf-8", newline="\n")
print("rujukan diarahkan ke build/verto-build-installer.ps1 dan build/verto-build-explorer-menu.ps1")
PYEOF

echo "== 5. Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
echo "== Test Core penuh =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
echo "== Test Engines (Docx|Pdf|BackgroundRemoval|RmbgAi) =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Docx|FullyQualifiedName~Pdf|FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~RmbgAi"

echo "== 6. Commit dan push (hanya sampai sini bila hijau) =="
git add -A
git commit -m "Verto: bersihkan sisa Filee di repo"
git push origin fase1-scope
git status --short
git log -1 --oneline
echo "VERTO BERSIH REPO SELESAI"
