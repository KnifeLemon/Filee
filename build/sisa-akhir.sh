#!/usr/bin/env bash
set -e
cd "$HOME/Filee2"
echo "== Cek i18n =="
"$HOME/AppData/Local/Programs/Python/Python312/python.exe" "$HOME/juanvert-i18n-gallery.py" || true
echo "== Terapkan .new =="
count=0
while IFS= read -r -d '' f; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done < <(find src build docs -name '*.new' -print0 2>/dev/null; find . -maxdepth 1 -name '*.new' -print0)
echo "$count file .new diterapkan"
echo "== Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
echo "== Test Core =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
echo "== Test Engines =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Docx|FullyQualifiedName~Pdf|FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~RmbgAi"
echo "== Commit =="
git add -A
git commit -m "Juanvert: perbaiki SubmitUri, bersihkan i18n dan notices, installer dan menu Win11"
git push origin fase1-scope
git status --short
git log -1 --oneline
echo "SISA AKHIR SELESAI"
