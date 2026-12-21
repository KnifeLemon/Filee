#!/usr/bin/env bash
set -e
cd ~/Filee2
echo "== Ganti tautan repo Filee2 menjadi Verto =="
# Hanya tautan repo Juan, kredit upstream KnifeLemon/Filee tidak disentuh.
files=$(grep -rlI 'juanKuganda/Verto' --exclude-dir=.git --exclude-dir=Releases --exclude-dir=engines --exclude-dir=.cache --exclude-dir=bin --exclude-dir=obj . || true)
if [ -n "$files" ]; then
  echo "$files"
  echo "$files" | while IFS= read -r f; do
    sed -i 's#juanKuganda/Verto#juanKuganda/Verto#g' "$f"
  done
else
  echo "Tidak ada tautan juanKuganda/Verto ditemukan."
fi
echo "== Sisa tautan lama =="
grep -rnI 'juanKuganda/Verto' --exclude-dir=.git --exclude-dir=Releases --exclude-dir=engines --exclude-dir=.cache --exclude-dir=bin --exclude-dir=obj . || echo "Bersih."
echo "== Kredit upstream tetap =="
grep -rnI 'KnifeLemon/Filee' --exclude-dir=.git --exclude-dir=Releases --exclude-dir=engines --exclude-dir=.cache --exclude-dir=bin --exclude-dir=obj README.md 2>/dev/null | head -5 || true
git diff --stat
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
git remote set-url origin https://github.com/juanKuganda/Verto.git
git remote -v
if [ -n "$(git status --porcelain)" ]; then
  git add -A
  git commit -m "Verto: perbarui tautan repo sesudah rename"
else
  echo "Tidak ada perubahan untuk di-commit."
fi
git push origin fase1-scope
git status --short
git log -1 --oneline
echo "VERTO LINKS SELESAI"
