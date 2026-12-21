#!/usr/bin/env bash
# Juanvert Fase 3: hapus background AI RMBG-1.4.
# Menerapkan semua file .new hasil agen (plus .merged.new hasil rekonsiliasi
# tiga file konflik), build Release, test, dan commit hanya bila semua hijau.
# File baru bernama asli (RmbgConverter.cs, RmbgModel.cs, RmbgDownloadViewModel.cs,
# RmbgDownloadWindow.axaml(.cs)) sudah di tempatnya dan tidak disentuh skrip ini;
# RmbgAiTests.cs datang sebagai RmbgAiTests.cs.new dan diterapkan seperti .new lain.
set -eo pipefail
cd "$(dirname "$0")/.."

DOTNET="/c/Program Files/dotnet/dotnet.exe"
[ -x "$DOTNET" ] || DOTNET=dotnet

echo "== Terapkan file .new di src dan tests =="
find src tests -name '*.new' ! -name '*.ui.new' ! -name '*.merged.new' -print0 |
    while IFS= read -r -d '' f; do
        echo "  $f -> ${f%.new}"
        mv -f "$f" "${f%.new}"
    done

echo "== Terapkan file .new di root =="
for f in Directory.Packages.props.new THIRD-PARTY-NOTICES.md.new; do
    if [ -f "$f" ]; then
        echo "  $f -> ${f%.new}"
        mv -f "$f" "${f%.new}"
    fi
done

echo "== Terapkan hasil gabungan .merged.new (menimpa versi agen 1) =="
find src tests -name '*.merged.new' -print0 |
    while IFS= read -r -d '' f; do
        echo "  $f -> ${f%.merged.new}"
        mv -f "$f" "${f%.merged.new}"
    done

echo "== Hapus sisa konflik UI .ui.new =="
find src tests -name '*.ui.new' -exec rm -f {} +

if find src tests -name '*.new' | grep -q .; then
    echo "MASIH ADA file .new tersisa, berhenti sebelum build:"
    find src tests -name '*.new'
    git status --short
    exit 1
fi

echo "== Build Release =="
"$DOTNET" build Filee.slnx -c Release || { echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."; git status --short; exit 1; }

echo "== Test Core penuh (Release) =="
"$DOTNET" test tests/Filee.Core.Tests -c Release --no-build || { echo "TEST CORE GAGAL, tidak commit. Kirim error-nya ke Pablo."; git status --short; exit 1; }

echo "== Test Engines BackgroundRemoval|Image|RmbgAi (Release) =="
"$DOTNET" test tests/Filee.Engines.Tests -c Release --no-build --filter "FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~Image|FullyQualifiedName~RmbgAi" || { echo "TEST ENGINES GAGAL, tidak commit. Kirim error-nya ke Pablo."; git status --short; exit 1; }

echo "== Semua hijau, commit =="
git add -A src tests Directory.Packages.props THIRD-PARTY-NOTICES.md build/fase3.sh
if git diff --cached --quiet; then
    echo "Tidak ada perubahan ter-stage, tidak commit."
else
    git commit -m "Juanvert: Fase 3 hapus background AI RMBG-1.4"
fi
git status --short
echo "SELESAI Fase 3."
