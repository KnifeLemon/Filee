#!/usr/bin/env bash
# Verto: terapkan rename Juanvert -> Verto (semua file .new yang disiapkan
# agen), hapus file lama yang digantikan, build + test, lalu commit dan push
# hanya bila semuanya hijau. Berhenti pada kegagalan pertama (set -e).
# Aman dijalankan ulang sesudah gagal di tengah: .new yang sudah diterapkan
# tidak ada lagi (count 0), file lama yang sudah terhapus dilewati, dan commit
# dilewati bila tidak ada perubahan ter-stage (mis. push yang gagal kemarin).
set -euo pipefail
cd "$HOME/Filee2"

branch="$(git rev-parse --abbrev-ref HEAD)"
if [ "$branch" != "fase1-scope" ]; then
  echo "STOP: branch sekarang '$branch', bukan fase1-scope. Tidak ada yang diubah."
  exit 1
fi

dotnet="/c/Program Files/dotnet/dotnet.exe"
[ -x "$dotnet" ] || dotnet="dotnet"

# Tujuan akhir semua .new rename Verto (45 file). Daftar eksplisit supaya
# staging tidak menyapu file lain yang kebetulan kotor di clone ini.
expected=(
  Directory.Build.props
  README.md
  THIRD-PARTY-NOTICES.md
  build/tools/make-verto-explorer-package.cs
  build/verto-build-explorer-menu.ps1
  build/verto-build-installer.ps1
  build/verto-explorer-menu-AppxManifest.xml
  build/verto-installer.ps1
  build/verto-integrate.ps1
  build/verto-publish.ps1
  build/verto-test-routes.ps1
  docs/VERTO-INSTALLER.md
  src/Filee.App/App.axaml
  src/Filee.App/App.axaml.cs
  src/Filee.App/Assets/Icons/filee.ico
  src/Filee.App/Assets/Icons/filee.png
  src/Filee.App/Assets/i18n/en.json
  src/Filee.App/Assets/i18n/id.json
  src/Filee.App/PortableStartupFailure.cs
  src/Filee.App/Program.cs
  src/Filee.App/Services/CommandLine.cs
  src/Filee.App/Services/SingleInstance.cs
  src/Filee.App/Services/TrayService.cs
  src/Filee.App/Services/WindowService.cs
  src/Filee.App/ViewModels/Pages/AboutPageViewModel.cs
  src/Filee.App/Views/CloseAskWindow.axaml
  src/Filee.App/Views/DonutPreviewWindow.axaml
  src/Filee.App/Views/ElevationNoticeWindow.axaml
  src/Filee.App/Views/EngineUpdateNoticeWindow.axaml
  src/Filee.App/Views/FormatRequestNoticeWindow.axaml
  src/Filee.App/Views/MainWindow.axaml
  src/Filee.App/Views/Pages/AboutPage.axaml
  src/Filee.App/Views/RadialWindow.axaml
  src/Filee.App/Views/ToastWindow.axaml
  src/Filee.App/Views/UpdateNoticeWindow.axaml
  src/Filee.App/Views/UpdateProgressWindow.axaml
  src/Filee.Cli/Program.cs
  src/Filee.Core/Ai/RmbgModel.cs
  src/Filee.Core/Settings/AppIdentity.cs
  src/Filee.Core/Settings/PortableMode.cs
  src/Filee.Core/Settings/UserDataStore.cs
  src/Filee.Setup/Filee.Setup.csproj
  tests/Filee.App.Tests/SingleInstanceTests.cs
  tests/Filee.Core.Tests/AppIdentityTests.cs
  tests/Filee.Core.Tests/PortableModeTests.cs
)

echo "== Terapkan .new =="
mapfile -d '' news < <(find . -type d \( -name .git -o -name Releases -o -name engines -o -name bin -o -name obj -o -name .cache \) -prune -o -type f -name '*.new' -print0)
count=${#news[@]}
if [ "$count" -ne 0 ] && [ "$count" -lt 45 ]; then
  echo "STOP: hanya $count .new ketemu, rename Verto butuh 45. Ada .new yang hilang, tidak ada yang diterapkan."
  exit 1
fi
if [ "$count" -eq 0 ]; then
  echo "Tidak ada .new (jalan ulang sesudah gagal atau sesudah commit), lanjut verifikasi."
fi
applied=()
for f in "${news[@]}"; do
  dest="${f#./}"
  dest="${dest%.new}"
  mv -f -- "$f" "${f%.new}"
  applied+=("$dest")
  echo "  $dest"
done
echo "$count file .new diterapkan"
for dest in "${expected[@]}"; do
  if [ ! -f "$dest" ]; then
    echo "STOP: file tujuan hilang sesudah menerapkan .new: $dest"
    exit 1
  fi
done

echo "== Hapus file lama yang digantikan =="
old=(
  build/juanvert-publish.ps1
  build/juanvert-integrate.ps1
  build/juanvert-installer.ps1
  build/juanvert-build-installer.ps1
  build/juanvert-build-explorer-menu.ps1
  build/juanvert-explorer-menu-AppxManifest.xml
  build/tools/make-juanvert-explorer-package.cs
  docs/JUANVERT-INSTALLER.md
  build/juanvert-test-routes.ps1
)
# git rm mencatat penghapusan file ter-track; rm -f sesudahnya membersihkan
# file lama yang belum sempat ter-track (git rm --ignore-unmatch membiarkannya).
git rm -f --ignore-unmatch -- "${old[@]}"
rm -f -- "${old[@]}"

echo "== Stage =="
git add -- "${expected[@]}" build/verto.sh
if [ "$count" -gt 0 ]; then
  git add -- "${applied[@]}"
fi
git diff --cached --stat

echo "== Build Release =="
"$dotnet" build Filee.slnx -c Release

echo "== Test Core (penuh) =="
"$dotnet" test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build

echo "== Test Engines (Docx|Pdf|BackgroundRemoval|RmbgAi) =="
"$dotnet" test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build --filter "FullyQualifiedName~Docx|FullyQualifiedName~Pdf|FullyQualifiedName~BackgroundRemoval|FullyQualifiedName~RmbgAi"

echo "== Commit =="
if git diff --cached --quiet; then
  echo "Tidak ada perubahan ter-stage, commit dilewati (sudah ter-commit di jalan sebelumnya)."
else
  git commit -m "Verto: ganti nama dari Juanvert, logo V panah"
fi

echo "== Push =="
git push origin fase1-scope

git status --short --branch
git log -1 --oneline
echo "VERTO SELESAI"
