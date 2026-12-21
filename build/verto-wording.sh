#!/usr/bin/env bash
set -e
cd ~/Filee2
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx -c Release
"/c/Program Files/dotnet/dotnet.exe" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
git add README.md src/Filee.App/Assets/i18n/en.json src/Filee.App/Assets/i18n/id.json build/verto-wording.sh
git commit -m "Verto: wording kredit lebih rendah hati, modifikasi pribadi dari Filee"
git push origin fase1-scope
git status --short
git log -1 --oneline
echo VERTO WORDING SELESAI
