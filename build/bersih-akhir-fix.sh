#!/usr/bin/env bash
set -e
cd "$HOME/Filee2"
echo "== Terapkan .new perbaikan =="
mv -f src/Filee.Core/Gallery/SharedBundleCheck.cs.new src/Filee.Core/Gallery/SharedBundleCheck.cs
mv -f tests/Filee.Core.Tests/AiPolicyTests.cs.new tests/Filee.Core.Tests/AiPolicyTests.cs
mv -f src/Filee.App/Filee.App.csproj.new src/Filee.App/Filee.App.csproj
mv -f README.md.new README.md
echo "4 file .new diterapkan" 
echo "== Build Release =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
echo "== Test Core Release =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
echo "== Test Engines relevan =="
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Docx|FullyQualifiedName~Pdf|FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~RmbgAi"
echo "== Commit =="
git add -A
git commit -m "Juanvert: buang Connect, Gallery, dan workflow upstream"
echo "== Push =="
git push origin fase1-scope
git status --short
git log -1 --oneline
echo "BERSIH AKHIR SELESAI"
