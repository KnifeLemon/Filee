#!/usr/bin/env bash
set -e
cd ~/Filee2
DOTNET="/c/Program Files/dotnet/dotnet.exe"
"$DOTNET" build Filee.slnx -c Release
"$DOTNET" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
"$DOTNET" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Docx|FullyQualifiedName~Pdf|FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~RmbgAi"
git add -A
git commit -m "Verto: ganti nama dari Juanvert, logo final, README, installer publik"
git push origin fase1-scope
git status --short
git log -1 --oneline
echo VERTO SELESAI
