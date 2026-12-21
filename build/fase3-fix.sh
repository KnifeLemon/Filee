#!/usr/bin/env bash
# Perbaikan 120 test Core Fase 3 Juanvert
set -e
cd "$HOME/Filee2"
echo "== Terapkan .new =="
count=0
while IFS= read -r -d '' f; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done < <(find src tests -name '*.new' -print0)
echo "$count file .new diterapkan"
if [ "$count" -lt 12 ]; then echo "Jumlah .new kurang dari 12, berhenti"; exit 1; fi
echo "== Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
echo "== Test Core Release =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
echo "== Test Engines BackgroundRemoval|Image|RmbgAi =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~Image|FullyQualifiedName~RmbgAi"
echo "== Commit =="
git add -A
git commit -m "Juanvert: Fase 3 hapus background AI RMBG-1.4"
git status --short
echo "FASE3 SELESAI"
