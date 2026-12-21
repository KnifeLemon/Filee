#!/usr/bin/env bash
# Perbaikan 185 test Core Juanvert sesudah penghapusan kode mati Fase 1
set -e
cd "$HOME/Filee2"

echo "== Terapkan .new =="
count=0
while IFS= read -r -d '' f; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done < <(find src tests -name '*.new' -print0)
echo "$count file .new diterapkan"
if [ "$count" -lt 37 ]; then echo "Jumlah .new kurang dari 37, berhenti"; exit 1; fi

echo "== git rm test mati =="
git rm -q -f --ignore-unmatch -- tests/Filee.Core.Tests/ComicCopyPresetTests.cs

echo "== Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release

echo "== Test Core Release =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build

echo "== Commit =="
git add -A
git commit -m "Juanvert: sesuaikan test Core ke scope Fase 1"
git status --short
