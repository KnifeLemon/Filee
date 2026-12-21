#!/usr/bin/env bash
# Fase 2 Juanvert: mode opsional Akurasi Word via Word COM
set -e
cd "$HOME/Filee2"

echo "== Terapkan .new =="
count=0
while IFS= read -r -d '' f; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done < <(find src tests -name '*.new' -print0)
echo "$count file .new diterapkan"
if [ "$count" -lt 13 ]; then echo "Jumlah .new kurang dari 13, berhenti"; exit 1; fi

echo "== Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release

echo "== Test Core Release =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build

echo "== Test Engines Docx|Pdf Release =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Docx|FullyQualifiedName~Pdf"

echo "== Commit =="
git add -A
git commit -m "Juanvert: Fase 2 mode Akurasi Word opsional"
git status --short
