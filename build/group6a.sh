#!/usr/bin/env bash
set -u
cd ~/Filee2 || exit 1
echo "Branch: $(git branch --show-current)"
if [ "$(git branch --show-current)" != "fase1-scope" ]; then echo "BUKAN fase1-scope, berhenti."; exit 1; fi
for f in $(find src tests -name '*.new' -type f); do echo "Terapkan $f -> ${f%.new}"; mv -f "$f" "${f%.new}"; done
for keep in src/Filee.Engines/Archives/ArchiveSafety.cs src/Filee.Engines/Archives/CompoundFile.cs src/Filee.Engines/Archives/SevenZip.cs src/Filee.Engines/EngineRegistry.cs; do
  if [ ! -f "$keep" ]; then echo "FILE SIMPAN HILANG: $keep, berhenti."; exit 1; fi
done
echo "File simpan lengkap: ArchiveSafety CompoundFile SevenZip EngineRegistry"
git rm -r -q --ignore-unmatch -- \
  src/Filee.Engines/Upscale \
  src/Filee.App/ViewModels/UpscaleViewModel.cs \
  src/Filee.App/Views/UpscaleWindow.axaml \
  src/Filee.App/Views/UpscaleWindow.axaml.cs \
  src/Filee.Core/Presets/UpscaleTool.cs \
  src/Filee.Engines/Infrastructure/upscale-models.json \
  tests/Filee.Engines.Tests/CustomUpscaleModelTests.cs \
  tests/Filee.Engines.Tests/UpscalerTests.cs \
  tests/Filee.App.Tests/CustomUpscaleModelAvailabilityTests.cs \
  tests/Filee.App.Tests/UpscaleTileSizeTests.cs \
  tests/Filee.Core.Tests/UpscaleRouteTests.cs \
  tests/Filee.Core.Tests/UpscaleToolTests.cs
echo "Gerbang grep upscale/upscayl/ncnn (sisa disengaja: tool-upscale OutOfScope, komentar v73, never upscales, 22 locale):"
git grep -inE "upscal|upscayl|ncnn" -- src tests ':!src/Filee.App/Assets/i18n/*.json' ':!src/Filee.App/Assets/i18n/en.json' ':!src/Filee.App/Assets/i18n/id.json' || true
echo "(akhir gerbang grep, lanjut build)"
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx
if [ $? -eq 0 ]; then
  git add -A && git commit -m "Juanvert: hapus Upscale beserta UI-nya" && git status --short
else
  echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."
  git status --short
fi
