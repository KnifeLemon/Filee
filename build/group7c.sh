#!/usr/bin/env bash
# Lanjutan Kelompok 7 dari strip i18n
set -e
cd "$HOME/Filee2"

echo "== Strip kunci i18n yatim semua locale =="
"$HOME/AppData/Local/Programs/Python/Python312/python.exe" - <<'PYEOF'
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
    keysets[path.replace(chr(92), "/")] = set(data.keys())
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
