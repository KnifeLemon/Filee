#!/usr/bin/env bash
set -e
cd "$HOME/Filee2"
echo "== Terapkan .new =="
count=0
while IFS= read -r -d '' f; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done < <(find src tests docs -name '*.new' -print0)
for f in Directory.Packages.props.new THIRD-PARTY-NOTICES.md.new; do
  if [ -f "$f" ]; then mv -f "$f" "${f%.new}"; count=$((count+1)); fi
done
echo "$count file .new diterapkan"
echo "== git rm Connect, Gallery, workflow =="
git rm -q -f --ignore-unmatch -- \
  src/Filee.App/Services/Connect/ConnectModels.cs \
  src/Filee.App/Services/Connect/FileeConnectService.cs \
  src/Filee.App/Services/Connect/FileExecutionSafety.cs \
  src/Filee.App/Services/Connect/LocalWebServer.cs \
  src/Filee.App/Services/Connect/SharedFolderManager.cs \
  src/Filee.App/Resources/Connect/app.css \
  src/Filee.App/Resources/Connect/mobile.html \
  src/Filee.App/Resources/Connect/mobile.js \
  src/Filee.App/Resources/Connect/shared-files.js \
  src/Filee.App/ViewModels/FileeConnectViewModel.cs \
  src/Filee.App/Views/FileeConnectWindow.axaml \
  src/Filee.App/Views/FileeConnectWindow.axaml.cs \
  src/Filee.App/Views/FileeConnectQrWindow.axaml \
  src/Filee.App/Views/FileeConnectQrWindow.axaml.cs \
  tests/Filee.App.Tests/FileeConnectTests.cs \
  docs/FILEE-CONNECT.md \
  src/Filee.App/Services/PresetGalleryClient.cs \
  src/Filee.App/ViewModels/PresetGalleryViewModel.cs \
  src/Filee.App/ViewModels/GallerySummaries.cs \
  src/Filee.App/Views/PresetGalleryWindow.axaml \
  src/Filee.App/Views/PresetGalleryWindow.axaml.cs \
  src/Filee.Core/Gallery/GalleryIndex.cs \
  src/Filee.Core/Gallery/GalleryInstaller.cs \
  tests/Filee.Core.Tests/PresetGalleryIndexTests.cs \
  tests/Filee.Core.Tests/PresetGalleryInstallTests.cs
git rm -q -r -f --ignore-unmatch -- .github/workflows .github/ISSUE_TEMPLATE .github/CODEOWNERS .github/FUNDING.yml .github/labeler.yml .github/PULL_REQUEST_TEMPLATE.md .github/release.yml
echo "sisa .github:"; git ls-files .github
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
