#!/usr/bin/env bash
set -u
cd ~/Filee2 || exit 1
echo "Branch: $(git branch --show-current)"
if [ "$(git branch --show-current)" != "fase1-scope" ]; then echo "Branch bukan fase1-scope, berhenti."; exit 1; fi

for f in $(find src tests -name '*.new'); do echo "Terapkan $f -> ${f%.new}"; mv -f "$f" "${f%.new}"; done

for keep in src/Filee.Engines/Vector/VectorConverter.cs src/Filee.Engines/Vector/SvgRenderer.cs src/Filee.Engines/Vector/GhostscriptConverter.cs src/Filee.Engines/Icns/IcnsConverter.cs src/Filee.Engines/Archives/ArchiveSafety.cs src/Filee.Engines/Archives/CompoundFile.cs src/Filee.Engines/Archives/SevenZip.cs; do
  if [ ! -f "$keep" ]; then echo "FILE SIMPAN HILANG: $keep, berhenti."; exit 1; fi
done
if [ ! -d src/Filee.Engines/Vector/Tracing ]; then echo "FILE SIMPAN HILANG: Tracing, berhenti."; exit 1; fi
echo "File simpan lengkap: VectorConverter SvgRenderer GhostscriptConverter Tracing Icns ArchiveSafety CompoundFile SevenZip"

git rm -r -q --ignore-unmatch -- \
  src/Filee.Engines/Cad \
  src/Filee.Engines/Vector/Canvas \
  src/Filee.Engines/Vector/Chemistry \
  src/Filee.Engines/Vector/DrawIo \
  src/Filee.Engines/Vector/Gerber \
  src/Filee.Engines/Vector/XMind \
  src/Filee.Engines/Vector/DstEmbroidery.cs \
  src/Filee.Engines/Vector/EmbroiderySvg.cs \
  src/Filee.Engines/Vector/HpglPlot.cs \
  src/Filee.Engines/Vector/JefEmbroidery.cs \
  src/Filee.Engines/Vector/PesEmbroidery.cs \
  src/Filee.Engines/Vector/SvgDxfWriter.cs \
  tests/Filee.Engines.Tests/CadBuilder.cs \
  tests/Filee.Engines.Tests/CadColorTests.cs \
  tests/Filee.Engines.Tests/CadFrameTests.cs \
  tests/Filee.Engines.Tests/CadLayoutTests.cs \
  tests/Filee.Engines.Tests/CadTests.cs \
  tests/Filee.Engines.Tests/CadVersionTests.cs \
  tests/Filee.Engines.Tests/DrawIoTests.cs \
  tests/Filee.Engines.Tests/DstEmbroideryTests.cs \
  tests/Filee.Engines.Tests/GerberTests.cs \
  tests/Filee.Engines.Tests/HpglPlotTests.cs \
  tests/Filee.Engines.Tests/JefEmbroideryTests.cs \
  tests/Filee.Engines.Tests/JsonCanvasTests.cs \
  tests/Filee.Engines.Tests/MolTests.cs \
  tests/Filee.Engines.Tests/PesEmbroideryTests.cs \
  tests/Filee.Engines.Tests/XMindTests.cs \
  tests/Filee.Core.Tests/CadOptionsTests.cs \
  tests/Filee.Core.Tests/CanvasFormatTests.cs \
  tests/Filee.Core.Tests/DrawIoFormatTests.cs \
  tests/Filee.Core.Tests/DstFormatTests.cs \
  tests/Filee.Core.Tests/GerberFormatTests.cs \
  tests/Filee.Core.Tests/MolFormatTests.cs \
  tests/Filee.Core.Tests/PltFormatTests.cs \
  tests/Filee.Core.Tests/XMindFormatTests.cs

echo "Gerbang grep referensi simbol yang dihapus (sisa historis Core/i18n urusan Kelompok 7):"
grep -rnE 'Filee\.Engines\.(Cad|Vector\.(Canvas|Chemistry|DrawIo|Gerber|XMind))|\b(CadConverter|CadFonts|CadScene|CanvasRenderer|JsonCanvas|DrawIoSvg|GerberReader|XMindSvg|MolFile|DstEmbroidery|HpglPlot|SvgDxfWriter|CadBuilder|ShowCad|Model3DCad)\b' src tests --include='*.cs' --include='*.axaml' || true
echo "(akhir gerbang grep, lanjut build)"

"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx
if [ $? -eq 0 ]; then
  git add -A
  git commit -m "Juanvert: Vector hanya SVG dan tracing, hapus Cad Canvas Chemistry DrawIo Gerber XMind"
  git status --short
else
  echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."
  git status --short
fi
