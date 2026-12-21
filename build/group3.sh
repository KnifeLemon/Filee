#!/usr/bin/env bash
set -u
cd ~/Filee2 || exit 1
branch=$(git branch --show-current)
echo "Branch: $branch"
if [ "$branch" != "fase1-scope" ]; then echo "STOP: branch bukan fase1-scope"; exit 1; fi
for f in $(find src tests -name '*.new'); do mv -f "$f" "${f%.new}"; done
echo "Gerbang grep referensi Ebooks/Email/Ofd/Translation di luar folder yang dihapus:"
grep -rn "using Filee.Engines.Ebooks\|using Filee.Engines.Email\|using Filee.Engines.Ofd\|using Filee.Engines.Translation" src tests --include='*.cs' | grep -v "src/Filee.Engines/Ebooks/\|src/Filee.Engines/Email/\|src/Filee.Engines/Ofd/\|src/Filee.Engines/Translation/" || true
git rm -r -- src/Filee.Engines/Ebooks src/Filee.Engines/Email src/Filee.Engines/Ofd src/Filee.Engines/Translation src/Filee.Engines/Pdf/PdfPageOutlineSidecar.cs src/Filee.App/ViewModels/OllamaModelManagerViewModel.cs src/Filee.App/Views/OllamaModelManagerWindow.axaml src/Filee.App/Views/OllamaModelManagerWindow.axaml.cs src/Filee.App/Views/AiServerWindow.axaml src/Filee.App/Views/AiServerWindow.axaml.cs tests/Filee.Engines.Tests/EbookBuilders.cs tests/Filee.Engines.Tests/EbookTests.cs tests/Filee.Engines.Tests/KepubTests.cs tests/Filee.Engines.Tests/PdfToEpubTocTests.cs tests/Filee.Engines.Tests/EmlTests.cs tests/Filee.Engines.Tests/MhtmlTests.cs tests/Filee.Engines.Tests/MsgBuilder.cs tests/Filee.Engines.Tests/MsgTests.cs tests/Filee.Engines.Tests/PstBuilder.cs tests/Filee.Engines.Tests/PstTests.cs tests/Filee.Engines.Tests/OfdTests.cs tests/Filee.Engines.Tests/TranslationTests.cs tests/Filee.Engines.Tests/TranslationIntegrationTests.cs tests/Filee.Engines.Tests/SubtitleTranslationTests.cs tests/Filee.Engines.Tests/AiServerTimeoutTests.cs tests/Filee.Engines.Tests/OllamaEndpointTests.cs tests/Filee.Engines.Tests/OpenAiServerTests.cs
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx
if [ $? -eq 0 ]; then
  git add -A
  git commit -m "Juanvert: hapus Ebooks Email Ofd Translation"
  git status --short
else
  echo "BUILD GAGAL, tidak commit. Kirim error-nya ke Pablo."
  git status --short
fi
