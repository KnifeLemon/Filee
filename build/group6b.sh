#!/usr/bin/env bash
set -u
cd ~/Filee2 || exit 1
echo "Branch: $(git branch --show-current)"
for f in $(find src tests -name '*.new'); do echo "Terapkan $f -> ${f%.new}"; mv -f "$f" "${f%.new}"; done
for keep in src/Filee.Engines/Archives/ArchiveSafety.cs src/Filee.Engines/Archives/CompoundFile.cs src/Filee.Engines/Archives/SevenZip.cs src/Filee.Engines/EngineRegistry.cs src/Filee.Engines/Infrastructure/SubtitleEncoding.cs; do
  if [ ! -f "$keep" ]; then echo "PENJAGA: file simpan hilang: $keep"; exit 1; fi
done
echo "File simpan lengkap: ArchiveSafety CompoundFile SevenZip EngineRegistry SubtitleEncoding"
git rm -r -q -- src/Filee.Engines/Ocr src/Filee.Engines/Subtitles tests/Filee.Engines.Tests/CleanOcrTests.cs tests/Filee.Engines.Tests/DvdSubtitleTests.cs tests/Filee.Engines.Tests/OcrTests.cs tests/Filee.Engines.Tests/PdfCalendarTests.cs tests/Filee.Engines.Tests/PdfOcrLayerTests.cs tests/Filee.Engines.Tests/PgsTests.cs tests/Filee.Engines.Tests/SubtitleTests.cs tests/Filee.Engines.Tests/VideoSubtitleOcrTests.cs tests/Filee.Engines.Tests/VisionOcrTests.cs tests/Filee.App.Tests/SupPresetEditorTests.cs
echo "Gerbang grep namespace Ocr/Subtitles yang dihapus:"
grep -rnE "Filee\.Engines\.(Ocr|Subtitles)" src tests --include='*.cs' --include='*.axaml' || true
echo "(akhir gerbang grep, lanjut build)"
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx
if [ $? -eq 0 ]; then
  git add -A
  git commit -m "Juanvert: hapus Ocr dan Subtitles, SubtitleEncoding pindah Infrastructure"
  git status --short
else
  echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."
  git status --short
fi
