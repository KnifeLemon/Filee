#!/usr/bin/env bash
# Kelompok 7 sapu akhir Fase 1 Juanvert
set -e
cd "$HOME/Filee2"

echo "== Penjaga file simpan =="
for f in src/Filee.Engines/Archives/ArchiveSafety.cs \
         src/Filee.Engines/Archives/CompoundFile.cs \
         src/Filee.Engines/Archives/SevenZip.cs \
         src/Filee.Engines/Archives/ArchiveFiles.cs \
         src/Filee.Engines/Archives/Crc32.cs \
         src/Filee.Engines/Infrastructure/engines.json \
         LICENSE; do
  test -f "$f" || { echo "HILANG: $f"; exit 1; }
done
grep -q '"rhwp"' src/Filee.Engines/Infrastructure/engines.json
grep -q '"vcruntime"' src/Filee.Engines/Infrastructure/engines.json
if grep -Eq '"(libreoffice|pandoc|ffmpeg|calibre|tesseract|exiftool|ghostscript|weasyprint|7zip)"' src/Filee.Engines/Infrastructure/engines.json; then
  echo "engines.json masih memuat engine mati"; exit 1
fi

echo "== Terapkan perbaikan tabrakan .new2 =="
for f in RenderTests PortugueseLocalizationTests WhatsNewTests; do
  mv -f "tests/Filee.App.Tests/$f.cs.new2" "tests/Filee.App.Tests/$f.cs.new"
done

echo "== Terapkan .new =="
count=0
while IFS= read -r -d '' f; do
  mv -f "$f" "${f%.new}"
  count=$((count+1))
done < <(find . -path ./Releases -prune -o -path ./.git -prune -o -name '*.new' -print0)
echo "$count file .new diterapkan"
if [ "$count" -lt 94 ]; then echo "Jumlah .new kurang dari 94, berhenti"; exit 1; fi
powershell.exe -NoProfile -Command "Get-ChildItem build/*.ps1 | Unblock-File" || true

echo "== git rm =="
git rm -q --ignore-unmatch -- \
  src/Filee.Core/Conversion/ArchivePassword.cs \
  src/Filee.Core/Conversion/FrameSequences.cs \
  src/Filee.Core/Formats/DvdVideoFolders.cs \
  src/Filee.Core/Presets/IsoVolumeLabels.cs \
  src/Filee.Core/Presets/ClipCutter.cs \
  src/Filee.Core/Presets/ClipEdit.cs \
  src/Filee.Core/Presets/ClipRange.cs \
  src/Filee.Core/Presets/ClipTool.cs \
  src/Filee.Core/Presets/FrameExport.cs \
  src/Filee.Core/Presets/VideoCrop.cs \
  src/Filee.Core/Presets/WhisperLanguages.cs \
  src/Filee.Core/Presets/AskedDvd.cs \
  src/Filee.Core/Presets/AskedRingtone.cs \
  src/Filee.Core/Presets/MetadataTool.cs \
  src/Filee.App/Views/LibreOfficeOptionsWindow.axaml \
  src/Filee.App/Views/LibreOfficeOptionsWindow.axaml.cs \
  src/Filee.Engines/Infrastructure/ocr-languages.json \
  tests/Filee.Engines.Tests/AiPolicyEngineTests.cs \
  tests/Filee.App.Tests/EngineStatusTests.cs \
  tests/Filee.Cli.Tests/EnginesCommandTests.cs \
  tests/Filee.App.Tests/EngineSetupReleaseTests.cs \
  tests/Filee.App.Tests/WhatsNewMedia.cs \
  tests/Filee.Core.Tests/NewExtensionsTests.cs \
  tests/Filee.Core.Tests/SourceFormatTests.cs \
  tests/Filee.Core.Tests/IsoVolumeLabelTests.cs \
  tests/Filee.Core.Tests/FitFormatRegistrationTests.cs \
  tests/Filee.Core.Tests/FonFormatTests.cs \
  tests/Filee.Core.Tests/GamePackFormatTests.cs \
  tests/Filee.Core.Tests/MsiFormatTests.cs \
  tests/Filee.Core.Tests/MsixFormatTests.cs \
  tests/Filee.Core.Tests/OsmFormatRegistrationTests.cs \
  tests/Filee.Core.Tests/PackageArchiveFormatTests.cs \
  tests/Filee.Core.Tests/PlistFormatTests.cs \
  tests/Filee.Core.Tests/SequenceAlignmentFormatTests.cs \
  tests/Filee.Core.Tests/SplitArchiveFormatTests.cs \
  tests/Filee.Core.Tests/ThreeDsFormatTests.cs \
  tests/Filee.Core.Tests/ZxpFormatTests.cs
git rm -q -r --ignore-unmatch -- src/Filee.App/Assets/WhatsNew/latest
git rm -q --ignore-unmatch -- \
  src/Filee.App/Views/SponsorWindow.axaml \
  src/Filee.App/Views/SponsorWindow.axaml.cs \
  src/Filee.App/Services/SponsorLinks.cs \
  src/Filee.App/Views/SupportersView.axaml \
  src/Filee.App/Views/SupportersView.axaml.cs \
  src/Filee.App/Services/Supporters.cs \
  src/Filee.App/Assets/Sponsors/sponsors.json \
  src/Filee.App/Views/FeedbackNoticeWindow.axaml \
  src/Filee.App/Views/FeedbackNoticeWindow.axaml.cs \
  src/Filee.App/Views/WhatsNewWindow.axaml \
  src/Filee.App/Views/WhatsNewWindow.axaml.cs \
  src/Filee.App/Styles/Brands.axaml \
  tests/Filee.App.Tests/SponsorTests.cs \
  tests/Filee.App.Tests/SupportersTests.cs

echo "== Strip kunci i18n yatim semua locale =="
python3 - <<'PYEOF'
import json, glob, re, sys
dead = """format.category.Archive format.category.Video format.category.Audio format.category.Ebook
format.category.Cad format.category.Font format.category.Subtitle format.category.Data format.category.Model3D
engines.lo_title engines.lo_description engines.lo_slides engines.lo_slides_hint engines.lo_documents
engines.lo_documents_hint engines.lo_sheets engines.lo_sheets_hint engines.lo_hwp engines.lo_hwp_hint
general.zip_geo presets.zip_result presets.zip_result_hint error.iso_label
fields.name.cad fields.name.model3d fields.name.font""".split()
dead += ["preset." + p for p in """caption_video clip compress_audio compress_video crop_video_16_9
crop_video_1_1 crop_video_21_9 crop_video_4_3 crop_video_9_16 crop_video_auto extract extract_audio
extract_frames_jpg extract_frames_png extract_motion extract_subtitles frames_to_video
geo_colours_terrain geo_colours_viridis geo_split_bands geo_stack_bands group_crop_video half_size
iphone_ringtone iso_image live_photo_iphone merge_audio merge_videos metadata motion_photo_android
pdf_slides searchable_pdf translate upscale video_from_images zip_all""".split()]
dead += """sponsor.lead sponsor.note.fairy sponsor.note.github sponsor.note.kofi sponsor.note.patreon
sponsor.note.paypal sponsor.star sponsor.thanks sponsor.title feedback.issue feedback.notice_text
feedback.notice_title feedback.star whats_new.about_link whats_new.done whats_new.next whats_new.previous
whats_new.title whats_new.latest.clean.text whats_new.latest.clean.title whats_new.latest.formats.text
whats_new.latest.formats.title whats_new.latest.raw.text whats_new.latest.raw.title
whats_new.latest.sign.text whats_new.latest.sign.title whats_new.latest.slides.text
whats_new.latest.slides.title about.sponsor about.tile_sponsor_hint""".split()
dead = set(dead)
files = sorted(glob.glob("src/Filee.App/Assets/i18n/*.json"))
assert len(files) == 24, files
keysets = {}
for path in files:
    raw = open(path, "rb").read()
    nl = "\r\n" if b"\r\n" in raw else "\n"
    text = raw.decode("utf-8")
    lines = text.splitlines()
    kept = []
    removed = 0
    for line in lines:
        m = re.match(r'\s*"([^"]+)"\s*:', line)
        if m and m.group(1) in dead:
            removed += 1
            continue
        kept.append(line)
    # rapikan koma terakhir sebelum kurung tutup dan baris kosong ganda
    out = []
    for line in kept:
        if line.strip() == "" and out and out[-1].strip() == "":
            continue
        out.append(line)
    for i in range(len(out) - 1, -1, -1):
        if out[i].strip() == "}":
            for j in range(i - 1, -1, -1):
                if out[j].strip():
                    out[j] = out[j].rstrip()
                    if out[j].endswith(","):
                        out[j] = out[j][:-1]
                    break
            break
    new = nl.join(out) + nl
    data = json.loads(new)
    keysets[path] = set(data.keys())
    open(path, "wb").write(new.encode("utf-8"))
    print(path, "dibuang", removed, "sisa kunci", len(data))
en = keysets["src/Filee.App/Assets/i18n/en.json"]
bad = [p for p, ks in keysets.items() if ks != en]
if bad:
    print("Locale tidak selaras en:", bad)
    sys.exit(1)
print("Semua locale selaras en:", len(en), "kunci")
PYEOF

echo "== Gerbang grep =="
if grep -rn "WhatsNewMedia" tests/ --include='*.cs'; then
  echo "Masih ada pemakai WhatsNewMedia"; exit 1
fi
if grep -rnE "ArchiveOptions|MediaOptions|CadOptions|IsoVolumeLabels|IMediaJoiner|TrimTesseract" src/ tests/ --include='*.cs' | grep -v "RemovedBuiltInPresets"; then
  echo "Masih ada simbol plumbing mati"; exit 1
fi
for f in src/Filee.Engines/Archives/ArchiveSafety.cs src/Filee.Engines/Archives/SevenZip.cs; do
  test -f "$f" || { echo "File simpan hilang: $f"; exit 1; }
done

echo "== Build =="
"/c/Program Files/dotnet/dotnet.exe" build Filee.slnx

echo "== Commit =="
git add -A
git commit -m "Juanvert: sapu akhir Fase 1, engines.json rhwp, paket dan plumbing yatim dibuang"
git status --short
