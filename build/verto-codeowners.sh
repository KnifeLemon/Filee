#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."

echo "== 1. CODEOWNERS milik repo sendiri =="
# CODEOWNERS warisan upstream (KnifeLemon) ada di branch main dan sudah
# terhapus di fase1-scope, jadi GitHub tetap meminta review KnifeLemon.
# Tulis ulang di .github/CODEOWNERS dengan pemilik juanKuganda.
mkdir -p .github
cat > .github/CODEOWNERS <<'EOF'
# Verto: modifikasi pribadi Juan Pablo Putra Kuganda dari Filee.
# Code owner repo ini pemilik fork sendiri, bukan upstream KnifeLemon.
* @juanKuganda
EOF
# Hapus lokasi CODEOWNERS lain bila ada sisa warisan.
for f in CODEOWNERS docs/CODEOWNERS; do
  if [ -f "$f" ]; then git rm -f "$f"; fi
done
cat .github/CODEOWNERS

echo "== 2. Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
echo "== Test Core penuh =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build

echo "== 3. Commit dan push (hanya sampai sini bila hijau) =="
git add .github/CODEOWNERS build/verto-codeowners.sh
git commit -m "Verto: code owner repo sendiri"
git push origin fase1-scope
git status --short
git log -1 --oneline
echo "VERTO CODEOWNERS SELESAI"
