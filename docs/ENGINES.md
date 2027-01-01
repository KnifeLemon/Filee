# Conversion engines

Filee chooses engines automatically. Settings → *Engines* shows their status, lets you change the priority
(higher wins when two engines can do the same conversion), and install or remove the optional engines.

| Engine | How it gets there | Handles |
|---|---|---|
| ImageMagick (Magick.NET) | built in (library) | JPG, PNG, WEBP, TIFF, BMP, GIF, ICO, AVIF, JPEG XL, JPEG 2000, PSD/PSB, TGA, PPM, MNG, QOI, DDS, PCX, CUR, XPM, XBM, WBMP, PAM, PFM, SGI, Sun Raster, MIFF, DPX ↔ each other, and **APNG** (Filee's own reader and writer); HEIC (written with FFmpeg), camera RAW (LibRaw), DICOM (uncompressed ones by Filee's own reader), **FITS** (Filee's own reader; TIFF at the file's own depth by Filee's own writer), **SRTM elevation tiles (`.hgt`)** (Filee's own reader; signed 16-bit GeoTIFF by Filee's own writer), **CALS raster (`.cal`, `.cals`)** (Filee's own Type 1 reader wrapping CCITT Group 4 into TIFF), Photo CD, OpenEXR, Radiance HDR, EMF/WMF (Windows), the photo of an iPhone LIVP, the merged picture of a Krita KRA or an OpenRaster ORA, a **Paint.NET PDN** (Filee's own reader and writer: layers merged as Paint.NET shows them, or kept between PDN and PSD/PSB), a **GIMP XCF** (Filee's own reader and writer: layers merged as GIMP shows them, or kept between XCF, PDN and PSD/PSB), a **Valve Texture VTF** (Filee's own reader and writer, for the Source engine and Garry's Mod), a **Blizzard Texture BLP** (Filee's own reader, for Warcraft III and World of Warcraft), **IFF ILBM / PBM** (`.lbm`, `.ilbm`, `.iff`; Filee's own reader, for Deluxe Paint on Amiga and MS-DOS), **Aseprite sprites (`.aseprite`)** (Filee's own reader: RGBA, grayscale or indexed pixels; layers and groups with their blend modes and opacity; cels clipped to the canvas; frame durations kept for GIF and other animated formats), the icon of a Windows program or library (EXE, DLL) and a Windows **animated cursor** (ANI, Filee's own reader) read |
| Windows Imaging Component | part of Windows (Windows only) | **JPEG XR** (JXR, WDP, HDP; HDR screenshots of Windows) → the images ImageMagick writes, and PDF, ICNS, HEIC and SVG through PNG; HDR tone-mapped to SDR |
| Vector graphics | built in (Svg.Skia, SkiaSharp, ACadSharp) | **SVG/SVGZ → PDF (vector) and images**, SVG ↔ SVGZ, **SVG → DXF** (→ DWG with the CAD engine), **raster images → SVG (tracing)**, PDF-compatible AI/AIT → PDF, **HP-GL / HP-GL/2 plot files (PLT) → SVG**, PDF and images (pen moves, packed PE polylines, arcs and filled polygons; text labels are not drawn), **52 machine embroidery formats (including Tajima DST, Janome JEF, Brother PES, Melco EXP, Pfaff VP3, Husqvarna Viking HUS, Brother PEC, Singer XXX and Janome SEW) → SVG** (stitches shaded like thread and DST sequins as discs, or plain lines above 5,000 stitches, a sequin counting as 8, and for DXF / DWG; DST has no thread colours, so a palette colour per thread, JEF and PES in their threads' Janome and Brother chart colours; → PNG, JPG, PDF from there) **and into each other** (Filee's own readers and writers: each thread in the nearest chart colour, a JEF centred in its hoop; DST loses the colours, and its sequins aren't written to JEF or PES; nine popular targets sit in the Embroidery folder, and a target equal to every selected file's own format is left out of the donut), **Obsidian boards (JSON Canvas `.canvas`) → SVG** (→ PDF, PNG, … from there) **and Markdown** (→ DOCX, HTML, TXT, … from there), **Excalidraw drawings (`.excalidraw`) → SVG** (→ PDF, PNG, … from there), **XMind mind maps (`.xmind`) → SVG** (laid out by Filee itself, sheets stacked; → PNG, JPG, DXF, … from there) **and multi-page PDF** (one sheet per page), **draw.io diagrams (`.drawio`, `.dio`) → SVG** (the first page with something on it; → PNG, JPG, DXF, … from there) **and multi-page PDF**, **MOL chemical structures (V2000 `.mol`) → PNG, SVG** (→ PDF, JPG, … from there), **Gerber PCB layers → SVG** (RS-274X / X2, see [below](#gerber-pcb-layers); → PDF, PNG, DXF from there) |
| ICNS | built in | images → ICNS (16–1024 px), ICNS → images |
| XPS reader | built in (SkiaSharp) | **XPS and OpenXPS → PDF** (vector, text kept as text; → images through PDFium), see [below](#xps-reader) |
| **Apple Wallet passes** | built in (SkiaSharp, QRCoder) | **`.pkpass` → PDF** (vector card; a second page for the back of the pass and NFC), **PNG, JPG, WEBP and other images**, **HTML, DOCX, HWPX, TXT, Markdown**: colours, logo/strip/background/thumbnail/footer pictures, field groups, localization, back fields, QR, PDF417, Aztec, Code 128, Code 39, Codabar, EAN-13 and Interleaved 2 of 5 barcodes (fallback shows the message), see [below](#apple-wallet-passes-pkpass) |
| PDFsharp | built in (library) | images → PDF (CMYK pictures stay CMYK; CALS raster embeds its CCITT Group 4 stream directly), merge, split, page ranges, page organising, lossless rotate and crop-box edits, pages per sheet (N-up), spreadsheet print-studio assembly, **compression** (smaller PDFs, see below), PDFs without their metadata |
| PDFium | built in (library) | PDF → images (multi-page TIFF/GIF supported); CMYK pages → CMYK JPG/TIFF through Ghostscript when it is installed |
| Unhwp | built in (library) | HWP/HWPX → TXT, Markdown, HTML (pictures in a `<name>_files` folder next to the Markdown, embedded in the HTML) |
| Text & Markdown (Markdig) | built in (library) | **Markdown → HTML, TXT**; **TXT, LOG, CXLOG, PY, PAC, BAT, CMD, COMMAND, LUA, CSS, PS1, SQL, AHK, INI, RSC, C, H, CPP, CC, CXX, HPP, HH, HXX, CS, DART, HQL, DBML, JAVA, INO, PDE, JSP, JSX, TSX, VBS, PATCH, DIFF, XSR → UTF-8 TXT**, preserving source text without running scripts (and → PDF / DOCX through the HWPX writer, rhwp or LibreOffice) |
| Spreadsheets (ExcelDataReader for XLS and XLSB) | built in (library) | **XLSX, XLS, XLSB, ODS, CSV, TSV, OMV (jamovi, read only) → XLSX, ODS, CSV, TSV** (one CSV / TSV per sheet) |
| Office Open XML | built in | **DOCM / DOTX / DOTM ↔ DOCX, XLSM / XLTX ↔ XLSX, PPTM / POTX / POTM / PPSX / PPSM ↔ PPTX** (macros removed for macro-free types) |
| Fonts | built in | **TTF, OTF, WOFF, WOFF2, EOT ↔ each other**; **FON (NE monochrome FNT v2/v3, supported single-byte charsets) and TTC / OTC collections → TTF, OTF, WOFF, WOFF2, EOT only**; CFF (PostScript) outlines become TrueType for TTF and EOT |
| **HWPX writer** | built in | **DOCX (+ DOCM/DOTX/DOTM), XLSX (+ XLSM/XLTX), XLS, XLSB, ODS, CSV, TSV, PPTX (+ PPTM/POTX/POTM/PPSX/PPSM), PDF, OFD, HTML, MHTML, EPUB, MOBI/AZW3, FB2, HWPX, TXT, Markdown → HWPX** (and with rhwp → PDF and images); ODT, RTF, reStructuredText, LaTeX → HWPX with Pandoc |
| **DOCX writer** | built in | **HWPX (and HWP through rhwp), PDF, OFD, HTML, MHTML, EPUB, MOBI/AZW3, FB2, Markdown, TXT, XLSX, XLS, XLSB, ODS, CSV, PPTX (+ variants) → DOCX** |
| PDF text | built in (PdfPig) | **PDF → TXT, Markdown** (reading order, also two columns; Markdown keeps headings, emphasis, links and the pictures; no OCR) |
| PDF slides | built in (PDFium, PdfPig, PDFsharp) | **PDF → PPTX**: editable slides (the text as text boxes, the pictures as pictures of their own, over the rest of the page), or a picture of each page on its own slide with the page's text in the speaker notes |
| PDF tables | built in (PdfPig) | **PDF → XLSX, ODS, CSV** (#267): each table drawn with lines on its own sheet, numbers and dates as real values, merged cells and column widths kept |
| Document tables | built in | **DOCX (+ DOCM/DOTX/DOTM), HTML, MHTML → XLSX, ODS, CSV** (#1016): each table on its own sheet, numbers and dates as real values, merged cells, borders and column widths kept |
| E-mail | built in (MimeKit, MsgReader) | **EML, Outlook MSG → HTML** (headers + body, inline pictures), **TXT**, **ZIP** (the attachments); **MSG → EML**; **Outlook PST → ZIP / folder** (one EML per message, in its PST folders); **MHTML → HTML** (the saved page in one file, pictures inlined; on to PDF, DOCX, HWPX, TXT, Markdown, EPUB from there) |
| Signed files | built in (System.Security.Cryptography.Pkcs) | **P7M → the signed file inside** (CMS / PKCS #7, CAdES: Italian e-invoices `*.xml.p7m`, signed PDFs `*.pdf.p7m`), then on from its format (P7M → PDF → JPG); the signature isn't checked |
| HLS playlists | built in | **M3U8 → TS or MP4** (local, unencrypted HLS playlists whose MPEG-TS or fragmented MP4 segments sit in the same folder), joined by byte-concatenation without FFmpeg, then converted on through FFmpeg's video/audio routes |
| Data | built in (System.Text.Json, YamlDotNet, Tomlyn, System.Xml) | **JSON, JSON Lines, YAML, TOML, XML, CSV ↔ each other** (CSV for tables); **vCard, iCalendar ↔ CSV**; **RIS and BibTeX references (.ris, .bib) → CSV**; **electronic invoices (UBL, CII `.xml`) → CSV, and a page for Word, PDF, HTML …**; **property lists (.plist, XML and binary) → each of them and TXT**; **Access Jet 4 databases (.mdb) → JSON**; **Sogou Pinyin dictionaries (.scel) → TXT, Rime YAML**; **NEXUS, FASTA, PHYLIP sequence alignments ↔ each other**; **SnapGene DNA (.dna) → FASTA, GenBank (.gb)**; FreeMASTER oscilloscope TXT → CSV; spreadsheets, contacts and events reach JSON / YAML / TOML / XML through CSV |
| Final Cut Pro XML | built in | **Final Cut Pro X timelines (`.fcpxml`, 1.6–1.11) → Final Cut Pro 7 XML (`.xml`, `<xmeml version="4">`)** for Adobe Premiere Pro and DaVinci Resolve: sequence frame rate and timecode, spine clips, gaps, connected clips on higher video / extra audio tracks, synchronized clips (`sync-clip`) with their video and separate sound trimmed to the sync clip's window, disabled clips, stereo audio tracks linked to picture; clips with only their picture or only their sound on (`srcEnable`), the picked clip of an audition; transitions become cuts, speed changes stay normal speed, and the first project sequence is converted. Titles, generators and multicam (`mc-clip`) are left out, with a notice; clips connected to a title or a multicam clip are kept |
| **E-books** | built in | **EPUB, MOBI/AZW/AZW3/PRC, FB2, HTMLZ, TXTZ → EPUB, HWPX (→ PDF), TXT, HTML, Markdown, FB2, HTMLZ, TXTZ**; HTML, Markdown, TXT, DOCX → EPUB/FB2/HTMLZ/TXTZ; HTML → TXT; comics CBZ/CBR/CB7/CBT/CBC → PDF, EPUB, CBZ; PDF → CBZ; ZIP → CBZ, RAR → CBR (copied as they are); AZW4 → PDF; **EPUB ↔ KEPUB** (Kobo) |
| CAD (ACadSharp + built-in renderer) | built in (library) | **DWG ↔ DXF**; DWG/DXF → **PDF** (vector), **SVG**, PNG, JPG, WEBP, TIFF, BMP, GIF, ICO, AVIF |
| G-code | built in | **G-code (3D printers, CNC machines) → PDF** (vector), **SVG**, PNG, JPG, WEBP, TIFF, …: the toolpath from above or isometric, or the preview the slicer saved in the file |
| **Subtitles** | built in | **SRT, YouTube SBV, ASS/SSA, WebVTT, SAMI (SMI), LRC, KuGou KRC, TTML, MicroDVD, SCC → SRT, ASS, WebVTT, SAMI, LRC, TTML, MicroDVD, TXT**, always UTF-8 (Korean CP949 / EUC-KR files read correctly); **Blu-ray picture subtitles (`.sup`)** read by Filee's own PGS reader, and **the subtitles of a DVD image or folder (`.iso`, `.ifo`) or a DVD rip (VobSub, `.idx` with its `.sub`)** by its DVD subpicture reader, text recognized with Tesseract or Apple Vision (see *Text recognition (OCR)*) |
| Color palettes | built in | **PAL (RIFF, JASC-PAL or a raw 768-byte palette), GIMP GPL, Adobe ACT → GPL, ACT**, a list of HEX codes (**TXT, JSON**) or a **swatch (SVG**; → PNG, JPG, PDF from there), see [below](#color-palettes-pal-gpl-act) |
| **MIDI** | built in | **Standard MIDI files (`.mid`, `.midi`, format 0 and 1, or RIFF RMID) → MusicXML 4.0 partwise (`.musicxml`); MusicXML (`.musicxml`) and compressed MusicXML (`.mxl`) → Standard MIDI format 1 (`.mid`)**, see [below](#midi--musicxml--mxl) |
| **Audacity projects** | built in | **Audacity 3 and 4 projects (`.aup3`, `.aup4`) → 32-bit float WAV**, then FFmpeg to the other audio formats, see [below](#audacity-projects) |
| **Cover editor** | built in (ImageMagick for pictures) | **the Cover art tool**: adds, replaces or removes the embedded cover picture of **MP3, M4A and FLAC** files directly in their tags (ID3v2.2–2.4 `APIC`/`PIC`, M4A `covr` with `stco`/`co64` offsets shifted, FLAC `PICTURE` blocks) without FFmpeg, keeping every other tag, lyrics, chapters and the sound untouched (see ARCHITECTURE.md, *Cover art tool*) |
| 3D models (SharpGLTF for glTF) | built in (library) | **GLB, glTF, STL, OBJ (+ MTL), 3MF, PLY ↔ each other**; FBX, 3DS → each of them; → PNG, JPG, … (an isometric preview) |
| Pictures to 3D relief | built in | **PNG, JPG, WEBP, … (every picture ImageMagick reads) → GLB, glTF, STL, OBJ, 3MF, PLY**: a relief, brighter areas higher |
| **Geospatial vector data** | built in | **GeoJSON, KML, KMZ, GPX, RTZ, Shapefile ↔ each other and CSV** (longitude / latitude or WKT); Garmin FIT (activities), OpenStreetMap XML (`.osm`) and OGC GeoPackage vector tables (`.gpkg`), all read only, → each of them and CSV; projected Shapefiles and GeoPackages (UTM, Web Mercator, Lambert, Albers) are converted to WGS 84; through CSV to XLSX, JSON, … (see below) |
| rhwp | bundled with the installer (`engines/rhwp`, with the Microsoft C++ runtime, see below) | HWP/HWPX → PDF, **HWP → HWPX, HWPX → HWP** |
| Archives (7-Zip) | bundled with the installer (`engines/7zip`, ~2.5 MB) + built-in readers | ZIP (including ANSYS Workbench WBPZ and AI agent skills SKILL), 7Z, RAR, TAR (+ GZ/BZ2/XZ/Z/7Z/LZ), CAB, ISO, DMG, split (.001), Minecraft and Modrinth packs, Garry's Mod addons (GMA), Valve paks (VPK), the files packed into Source maps (BSP), Windows Installer packages (MSI), … **→ folder, ZIP, 7Z, TAR, TAR.GZ/BZ2/XZ, the packs, GMA**; ALZ, EGG, lzip, GMA, VPK, MSI read in-process; "Compress into one archive" for any files |
| LibreOffice + H2Orestart + Java | **optional download** (~420 MB, 1.3 GB on disk) | older and rare formats only: DOC, XLS, PPT, RTF and OpenDocument → PDF and to each other, output as DOCX/ODT/ODS/ODP; HWP/HWPX → DOCX/ODT; read-only formats (see below) → PDF and their kind's editable formats; FODT, OpenDocument templates (OTT, OTS, OTP) and XLT out; SVG → EMF/WMF/ODG, a PDF page → SVG |
| Pandoc | **optional download** (~42 MB, 240 MB on disk) | Markdown ↔ DOCX/ODT/RTF, DOCX/ODT/HTML/RTF → Markdown, HTML ↔ DOCX/ODT, markup languages (reStructuredText, LaTeX, Org, AsciiDoc, Typst, MediaWiki, DocBook, Jupyter, Textile, man, OPML) ↔ Markdown/HTML/DOCX/ODT and each other (and → RTF, EPUB, TXT), Markdown and markup → PPTX slides |
| Ghostscript | **optional download** (~20 MB, 31 MB on disk) | EPS/PS → PDF, PDF → EPS/PS, PostScript-based AI/AIT → PDF (images through PDF and PDFium); smaller PDFs when a preset asks for it; PDF/A-2b for PDF/A presets; gray PDFs for the Grayscale preset; renders CMYK PDF/AI pages for CMYK JPG/TIFF |
| Tesseract | **optional download** (~50 MB, 160 MB on disk; each language 0.4–10 MB when first used) | **text recognition (OCR)**: scans and pictures → searchable PDF, and their text into DOCX, TXT, Markdown and HWPX ("Recognize text" in the preset, see below); **Blu-ray (`.sup`) and DVD (`.iso`, `.ifo`, `.idx`) picture subtitles, and a video's (MKV, TS …), → SRT, ASS, WebVTT, … and TXT** |
| Windows text recognition | part of Windows 10 and 11 (Windows only) | **text with word boxes for Clean** (Windows.Media.Ocr, the languages of the user's profile, no download; pictures only; see *Clean tool* in ARCHITECTURE.md) |
| Apple Vision | part of macOS (Mac only) | **text recognition (OCR) on a Mac**, the same step as Tesseract without a download (scans, pictures, Blu-ray `.sup` and DVD subtitles); Tesseract reads the languages Vision doesn't (see "Apple Vision on macOS") |
| FFmpeg | **optional download** (~100 MB, 272 MB on disk) | **all video and audio**: video ↔ video (H.264, HEVC, AV1), video → animated GIF / APNG / WebP, a still frame or every frame, audio and subtitle extraction, audio ↔ audio (also APE, WavPack, TTA, DSD, DTS, ALAC, …), GIF, APNG and photos → MP4/WEBM/MOV, Live / Motion Photos → their video, a clip of a video → an iPhone Live Photo or Android Motion Photo (experimental), images → HEIC, clips or audio files joined into one, pictures → a slideshow MP4, numbered image sequences → video (MP4/MOV/MKV/WebM), a video split into parts every so often or into equal parts (copied, not encoded), copies without metadata (see "Media tools") |
| Calibre | **optional download** (~297 MB on Windows, 660 MB on disk) | rare e-book formats: LIT, LRF, CHM, PDB, PML, RB, SNB, TCR, OEB → EPUB; EPUB → MOBI, AZW3, LIT, LRF, PDB, PML, RB, SNB, TCR; e-books → PDF (ranked above the HWPX writer, see below) |
| Mayo | **optional download** (Windows x64 and Windows 11 on ARM: ~46 MB download, ~115 MB on disk. Linux x64 and ARM64: ~47–50 MB download, ~140 MB on disk.) | **STEP (.step, .stp) → GLB**. The built-in 3D engine converts that GLB to other meshes and pictures, with a picture route to PDF. |
| WeasyPrint | **optional download** (Windows only for now; ~32 MB, 65 MB on disk) | **HTML, Markdown, EML, MSG, MHTML → PDF** laid out as a browser prints them (headings, tables, bold, Arabic and Indic shaping), instead of the built-in route; nothing changes without it (see below) |
| Whisper | **optional download** on Windows (~157 MB with model, ~160 MB on disk); on Linux and macOS your own `whisper-cli` and model | **Speech-to-text transcription**: video and audio → SRT subtitles or plain TXT in ~100 languages using OpenAI Whisper (whisper.cpp); runs locally and offline; needs FFmpeg |
| ExifTool | **optional download** (~11 MB on Windows, ~8 MB elsewhere; 30 MB on disk) | **the Metadata tool**: reads every metadata field of pictures, PDFs, video and sound, and writes changes into a copy in the file's own format without re-encoding it (JPG, PNG, TIFF, WEBP, HEIC, AVIF, JPEG XL, GIF, PSD, camera RAW, PDF, MP4, MOV, M4A, 3GP, …; not MP3, FLAC, WAV, MKV, AVI or BMP, which it shows read-only). Without it the Metadata tool shows nothing and offers it. **Shift dates** reads and writes the dates of photos through it too (100 files to a read, a run that fails read again a file at a time; EXIF, XMP and IPTC dates and their zones, years 1 to 9999; never GPS dates, maker notes or videos; the dates on disk only with *Replace the original*; see ARCHITECTURE.md, *Shift dates tool*); without it that window offers it the same way. Also copies **a camera RAW file's EXIF** into the pictures converted from it, and reads whether its camera's JPEG is Adobe RGB, see *Camera RAW* below |

DOCX, XLSX, XLS, XLSB, ODS and PPTX → PDF need neither Microsoft Office nor LibreOffice: they are read in-process, written as HWPX
and rendered by rhwp. Anything the built-in readers understand (including PDF) is written as DOCX by the DOCX writer.
LibreOffice's and Pandoc's costs are set so the built-in route always wins where one exists.

Except for text that needs shaping. rhwp draws one glyph per character from left to right without OpenType shaping,
so Arabic and Hebrew come out unjoined and in the wrong order, and Indic vowel signs and conjuncts as separate glyphs
with dotted circles (#185 Gujarati, #202 Arabic). Its PDF edges are marked `Unshaped`, and rhwp tells
(`ITextShapingCheck`) whether a source has such text: `Infrastructure/ComplexScripts.cs` scans the text parts of the
file without reading it into the document model (DOCX `word/document.xml`, headers, footers and notes, PPTX slides,
XLSX shared strings and sheets, HWPX sections, OFD pages and templates, EPUB chapters, or a text file with its HTML /
RTF character references) for the Hebrew, Arabic, Syriac, Thaana, N'Ko, Indic, Sinhala, Thai, Lao, Tibetan, Myanmar,
Khmer, Mongolian and other South / Southeast Asian blocks. For such a file `JobQueue` plans again without unshaped
edges: DOCX, TXT, Markdown, HTML, XLSX, PPTX and HWPX → PDF (and → images through PDF) go through LibreOffice even
when Settings → *Engines* doesn't choose it for documents; HTML, Markdown and e-mails go through WeasyPrint instead
when it is installed (it shapes text, see *WeasyPrint*). Without LibreOffice the file fails with "This script needs
LibreOffice to convert correctly" and the script's name instead of becoming a broken PDF. The same scan also finds
text rhwp has no widths for: its width tables cover only ASCII and Latin-1, general punctuation, math, the CJK forms
and Hangul (rhwp#8143), so a letter of any other script — Polish, Turkish, Vietnamese, Greek, Cyrillic, ... — or a
combining mark is laid out at a fixed half-em. Such a document takes a route without unshaped edges when one exists
and is never refused when none does: Filee then gives those letters a letter spacing that takes rhwp's half-em to the
real width in the font rhwp draws them with (LATIN for Latin Extended, HANGUL for other scripts; issue #1262), so
they don't overlap. Combining marks keep the half-em. Only letters inside words
count (an extended Latin letter next to any letter, a letter of another script next to one of its own script), so a
symbol or unit on its own (α, Ω, μm in a Korean report) keeps rhwp, and an HWPX stays with rhwp for this (only text
that needs shaping sends it elsewhere). Documents in French, German or Spanish (Latin-1 letters only), Chinese,
Japanese and Korean keep the built-in route; a binary HWP is not scanned and stays with rhwp.

All built-in document readers are registered in one place, `Hwp/Hwpx/DocumentReaders.cs` (format id → reader, and
which formats need Pandoc). The HWPX writer and the DOCX writer take their input formats from it: adding a reader
there is one line and makes both writers (and every route through them) accept the format.

Every engine is built in, bundled with the installer or downloaded into Filee's own folder, so a conversion behaves
the same on every PC. An external engine is looked for in this order:

1. a copy the user picked in Settings → *Engines*;
2. Filee's own copy (bundled or downloaded);
3. a copy already on the computer: on `PATH`, in Homebrew's and the usual Unix folders, or where the LibreOffice,
   calibre, Ghostscript and Tesseract installers put it (not for WeasyPrint — see *WeasyPrint* — Mayo, rhwp or 7-Zip). On
   Windows, FFmpeg, Tesseract and Whisper are also looked for last in the native environments (`ucrt64`, `clang64`,
   `mingw64`, with `clangarm64` first on ARM64) of an MSYS2 installed with its installer, found from its Windows
   uninstall record. An MSYS2 unpacked from the self-extracting archive leaves no uninstall record, so put its
   environment's `bin` folder on `PATH` or pick the program with *Use my copy…* in Settings → *Engines*. MSYS2's
   `whisper.cpp` package ships no model, so Whisper still needs a `ggml-*.bin` model before it is usable.

Settings → *Engines* shows every engine that works as "Ready" (green, or amber while its card recommends an update),
with where it comes from underneath ("Filee's download", "On this computer", "Your copy", with the folder and version),
and a note when a copy is older than the one Filee is tested with. Filee's download is offered over a copy on the
computer only when that copy is older, or when its version can't be read (it may not start at all, or tell no version,
as an FFmpeg nightly named by date or Upscayl), once its version check has come back. When Filee's download is installed
and a copy that runs is also on the computer, the card says so and offers to use that copy instead, which removes
Filee's download (`EngineInstaller.StatusOf` reports it as `EngineCopy.OtherFolder`). Only where Filee's download is
that one program: on Windows, LibreOffice's (with H2Orestart and Java), Whisper's (with its model), Ghostscript's and
Upscayl's (with a C++ runtime) have parts the copy on the computer doesn't, so none is offered there. The copy is
started again just before Filee's download is removed, and Filee's download is kept if it no longer starts. A copy whose
folder or programs lead (through links at any level) to a folder with Filee's installed marker is Filee's own download
reached by another path, not another copy; a wrapper script that runs Filee's download can't be told apart.

Where Filee has no download of an engine (FFmpeg, Ghostscript and Tesseract on macOS, LibreOffice, Ghostscript and
Tesseract on Linux),
step 3 is how it is found. Microsoft Office
and Hancom Office are never used, even when installed. Running from source, the repository's `engines/` folder
(filled by `build/fetch-engines.ps1`) is used.

## Optional engines

The installer contains only the small engines. On first start Filee asks which of the large ones to download;
they can be installed or removed later in Settings → *Engines*. A conversion that needs a missing engine shows
"Needs LibreOffice …" on its donut slice.

- Downloads are pinned in `src/Filee.Engines/Infrastructure/engines.json` (URL, SHA-256, size). The same file is
  read by `build/fetch-engines.ps1`, so development and the app always use the same versions. A macOS download can
  name the oldest macOS it runs on (`minimumMacOS`); an older Mac isn't offered it.
- `EngineInstaller` verifies the SHA-256 before unpacking and unpacks into a staging folder that replaces the
  engine folder only when complete. Redirects to mirrors (even plain HTTP) are followed, because the hash decides.
- Without internet (#447) the same downloads can come from a folder: the card's *Offline* menu saves them on a
  computer with internet (*Save the files for another computer…*, `filee engines download <id> -o <folder>`), copies
  their links, and installs them (*Install from downloaded files…*, `filee engines install <id> --from <folder>`). A
  file counts as a component's when it has the exact size engines.json pins (its download's name breaks a tie), and
  only the top level of a folder is looked at. Every file is copied into `.downloads` and checked against its
  SHA-256 before the first one is unpacked, so a missing or wrong file leaves the package as it was. Only the
  downloads are taken, never an installed engine folder: an unpacked and trimmed folder has nothing pinned to check
  it against. The other computer needs the same Filee version (the same engines.json).
- Downloads (engines, OCR languages, update checks, links dragged from a browser) go through the proxy in
  Settings → *General* → *Network* when one is set (`AppSettings.Proxy`, `ProxySetting`): `http`, `https`, `socks4`,
  `socks4a` or `socks5` with a host and port (`http://127.0.0.1:7890`), optionally with `user:password@`. It is for
  Filee alone (#879), so the system can stay without a proxy, and the CLI reads the same setting. Empty: the system
  proxy and `HTTPS_PROXY` / `NO_PROXY`, as before. Addresses on this computer and the local network (Ollama, an
  intranet) never go through it, and logs show only its scheme, host and port.
- Engines go to `%LOCALAPPDATA%\Filee\engines`: outside the app folder, so updates keep them, and inside Filee's
  install root, so uninstalling removes them.
- LibreOffice and calibre come as MSIs and are unpacked with an administrative install (`msiexec /a`): files only,
  no registry entries, no admin rights. LibreOffice's help, gallery and most dictionaries are removed afterwards
  (~500 MB). msiexec gets the real paths of the package, the target and its log: the Windows Installer service won't
  follow a junction a user made (error 1620 or 1622, #527), as when `AppData\Local` was moved to another drive.
- Mayo comes as a ZIP on Windows and an AppImage on Linux. The AppImage is never run: Filee's own
  7-Zip unpacks it (`appimage` kind), and its `usr` folder is installed, with `bin/mayo-conv`, the bundled libraries
  and their notices. So FUSE isn't needed.
- Ghostscript comes from conda-forge (Artifex publishes only an NSIS installer): a `.conda` package is a zip with a
  zstd tarball, of which only `Library/bin` is unpacked (SharpCompress; `fetch-engines.ps1` uses Windows' `tar.exe`).
  Its fonts and resources are compiled into `gsdll64.dll`. The Microsoft C++ runtime it was built against
  (`vcruntime` component) is copied next to `gswin64c.exe`, so it runs on PCs without the VC++ Redistributable.
- Tesseract is UB Mannheim's Windows build (the one Tesseract's documentation points to), published only as an NSIS
  installer. It is never run: Filee's own 7-Zip unpacks it (`nsis` kind), and the training programs, manuals,
  installer files and bundled language data are removed (`TrimTesseract`, ~80 MB). The languages come from
  `tessdata_fast` 4.1.0, pinned like the engines in `Infrastructure/ocr-languages.json` (`traineddata` kind, one
  folder per language under `engines/ocr-languages`), and are downloaded the first time a preset uses one.
- ExifTool is Phil Harvey's Windows build (a Perl bundled with it), whose `exiftool(-k).exe` is renamed `exiftool.exe`:
  the "-k" makes it wait for a key before it exits. On macOS and Linux it is the Perl distribution
  (`Image-ExifTool-*.tar.gz`), run by the Perl both come with.

### Microsoft C++ runtime (Windows)

Programs built with Visual C++ import `MSVCP140.dll` / `VCRUNTIME140.dll`, which a fresh Windows does not have (they
come with the Visual C++ Redistributable). Windows looks for a program's DLLs in its own folder first, so Filee puts
the runtime next to every program that needs it and does not ship it (`Infrastructure/AppLocalRuntime.cs`):

| Binary | Runtime |
|---|---|
| `engines/rhwp/rhwp.exe` (bundled) | `vcruntime` component copied next to it by `fetch-engines.ps1` (#248) |
| `unhwp.dll` (NuGet, loaded into Filee.exe and filee-cli.exe) | `vcruntime` component copied next to `Filee.exe` (`build-installer.ps1` → `fetch-engines.ps1 -RuntimeTo`) |
| Ghostscript (download) | `vcruntime` component copied next to `gswin64c.exe` (`EngineInstaller`, `fetch-engines.ps1`) |
| LibreOffice (download) | its own copy, which the administrative install leaves in `System64`, copied into `program/` (`EngineInstaller`, `fetch-engines.ps1`; `LibreOfficeConverter` also repairs a copy installed by an earlier Filee) |
| calibre, Java (downloads) | ship their own next to their programs (`app/bin`, `bin`) |
| Mayo (download) | ships its own Microsoft Visual C++ runtime DLLs next to mayo-conv.exe |
| WeasyPrint (download) | ships its own (the MinGW / UCRT runtime and `VCRUNTIME140.dll` of its Python) in `_internal` |
| 7-Zip, FFmpeg (GyanD), Tesseract (UB Mannheim, MinGW), Pandoc, PDFium, SkiaSharp / HarfBuzz, Magick.Native, the Explorer menu DLL, .NET | import neither (static runtime or MinGW / GHC builds) |

The installer and the portable zip are made from the same publish folder, so both have the DLLs. Filee installed in
Program Files cannot repair its own bundled files, so an older installation gets them by installing the new version.
When a DLL is still missing, Windows does not start the program and reports `0xC0000135` (STATUS_DLL_NOT_FOUND;
`0xC0000139` for an outdated one) as its exit code: `ProcessRunner` and `FfmpegRunner` turn that into
`error.runtime_missing` ("A Microsoft Visual C++ runtime file this engine needs is missing or outdated …", with the
program and the code in brackets) instead of the raw exit code, and `UnhwpConverter` does the same when `unhwp.dll`
cannot be loaded. To check binaries after an engine update, list the DLLs each `.exe` / `.dll` imports (its PE import
table, e.g. `dumpbin /dependents`) and look for `MSVCP140*.dll`, `VCRUNTIME140*.dll` or `CONCRT140.dll`.

To bump a version, change `url`, `sha256` and `size` in engines.json together, run
`pwsh build/fetch-engines.ps1`, test, and update `THIRD-PARTY-NOTICES.md`. Then run `pwsh build/mirror-engines.ps1` so Filee's mirror has the
new file: when a pinned URL stops working, the app and `fetch-engines.ps1` take the file from
`https://dl.filee.sh/engines/<sha256>/<file name>` (Cloudflare R2, bucket `filee-downloads`) and check the same SHA-256. For rhwp, also update `RHWP_VERSION`,
`RHWP_COMMIT` and `RUST_TOOLCHAIN` in `build/build-native.py` (see below); CI fails until they match. The Windows
ARM64 builds of rhwp and Unhwp need a new build and pin too (see [Windows on ARM64](#windows-on-arm64)).
LibreOffice is pinned to its permanent archive, `downloadarchive.documentfoundation.org/libreoffice/old/<build>/`, where
`<build>` is the full build number (26.2.6.3): `download.documentfoundation.org/libreoffice/stable/` drops a version as
soon as the next one comes out, and a URL there stops working in released copies of Filee (#1474). The file in the
archive is the same one, so its `sha256` and `size` stay; check them against the archive's `.sha256` file.

## Linux builds for older glibc

Linux packages run on Ubuntu 22.04 (glibc 2.35). rhwp's Linux release is linked on Ubuntu 24.04 (needs glibc 2.39).
The `linux-native` job of `.github/workflows/portable.yml` builds it from its pinned, unmodified source on Ubuntu 22.04
(x64 and arm64) with `build/build-native.py`:

- `rhwp`: `cargo build --release --locked --bin rhwp` at the tag's commit with its pinned Rust toolchain, in the
  layout of rhwp's release archive.
- `unhwp` (arm64 only): Unhwp's NuGet package ships no linux-arm64 library, so `libunhwp.so` is built from the commit
  the package's nuspec names (`cargo build --release --locked -p unhwp --lib --features ffi`, as upstream builds it).
- `check` (also run on its own): fails when engines.json pins another rhwp version, or Directory.Packages.props
  another Unhwp version, than the script builds.

The Linux package jobs pass the result to `build/build-portable.ps1 -RhwpOverride <dir>` (arm64 also
`-UnhwpOverride <libunhwp.so>`, which the arm64 tests are built with too: `-p:UnhwpNativeLibrary`). Local builds without it use
the downloaded rhwp (fine on the machine that builds it). SharpHook's native libraries are packaged as they come
from NuGet: SharpHook 8.0.0 built its X11 back ends against glibc 2.38, 8.0.1 needs glibc 2.34 at most again.

`build/check-elf-glibc.py` lists the newest GLIBC version every ELF file in the package needs and fails above 2.35,
and the packages are unpacked and started on Ubuntu 22.04 (`build/smoke-portable.ps1`: CLI, rhwp conversions, loading
the X11 input hook back end; `build/smoke-launch-app.py`: the app under Xvfb). If a SharpHook or engine update fails
these checks, keep the previous version until upstream builds for an older glibc again, or build the binary from its
pinned source in `build/build-native.py` like rhwp (PR #113 did this for SharpHook 8.0.0's libuiohook back ends).
The check covers the package, not the engines downloaded later: read their release notes. Calibre stays on 9.17.0 on
Linux for this reason (9.20.0 needs glibc 2.38), and on macOS until it is clear that its newer builds still start on
macOS 14; Windows has the newer one.

## Windows on ARM64

`build/build-installer.ps1 -Runtime win-arm64` builds `Filee-<version>-win-arm64-Setup.exe` (and `-Portable.zip`): the
app, the command line and Setup for win-arm64, the Explorer menu DLL for ARM64 (`build-explorer-menu.ps1
-Architecture arm64`, packaged as `arm64`), and ARM64 builds of the bundled engines (`fetch-engines.ps1 -Runtime
win-arm64`). The engines the app downloads stay x64: on Windows 11 on ARM, which runs them under emulation, the app
offers the win-x64 downloads (`EngineDownloads.DownloadRuntime`); Windows 10 on ARM can't run them and gets none.
Setup's engine list is made when it is packed (`build/tools/make-setup.cs --runtime=win-arm64`, also on the x64 PC
that signs the release): the x64 downloads, without the packages the ARM64 app has none of (the upscaler).

- **7-Zip**: the official ARM64 installer of the version engines.json pins, a 7z self-extracting archive unpacked by
  the x64 7-Zip (Windows' `tar.exe` can't undo its ARM64 executable filter).
- **rhwp** and **Unhwp's library** have no ARM64 release. `.github/workflows/windows-arm64-native.yml` (run it from the
  Actions tab once per version) builds them on a Windows ARM64 runner with `build/build-native.py`, from the same
  pinned commits as above, with the C runtime linked statically (`+crt-static`): they import no Visual C++ runtime DLL,
  so the ARM64 build ships none. Its artifact is hosted on dl.filee.sh and pinned by SHA-256 in `$arm64Pins` of
  `build/fetch-engines.ps1`; until a pin is filled in, a win-arm64 build stops and says so. `unhwp.dll` goes next to
  `Filee.exe` through the build (`-p:UnhwpNativeLibrary`).

`UnhwpConverter` reports Unhwp as available where its library loads, so a build without it shows the engine as not
available on this platform. CI's `windows / build (win-arm64)` job builds and tests on Windows 11 ARM64; once both pins are filled
in it also builds the package (artifact `windows-arm64-package`). Releases ship it next to the x64 files: the release
workflow's `windows-arm64` job builds and tests it the same way and keeps it unsigned for `build/sign-release.ps1`
(see [Releasing](../CONTRIBUTING.md#releasing-maintainers)), and the in-app updater of an ARM64 build takes
`-win-arm64-Setup.exe` (an x64 build keeps to the x64 Setup, also on Windows on ARM). Both are in the one Windows
`Filee-<version>-SHA256SUMS.txt`: Filee 2.4.0 and older take the last Windows-looking SHA256SUMS file of a release,
so a separate ARM64 one would break their updates.

## Images and vector graphics

- **Clean scan** (preset *Clean scan*, `ImageOptions.CleanScan`, #1512) cleans a phone photo of a paper page with
  ImageMagick alone (`Magick/ScanCleaner.cs`): no model and no download. First the page's four corners are looked for
  on an 800 px copy (`Magick/PageCorners.cs`, #1603): the ink is closed away, Otsu splits bright from dark, and the
  outermost points of the largest bright area along both diagonals are the corners. They count only when the area
  covers 20 % of the photo, lies whole inside it, fills a shape of four 45° to 135° corners, has no second bright area
  a fifth its size, and is clearly brighter than one even surrounding on every side and past the corners (a shadow's
  edge isn't). Then a perspective warp makes them the whole picture and 0.5 % is shaved off each side; otherwise, or
  when the page is already upright and square, this step does nothing. Crop's **Perspective → Auto** uses the same
  search and warp. Next, before the picture is resized, a border
  darker than the middle of the page in all four corner patches (a table, a scanner lid) is trimmed with a 12 % fuzz
  and its colour noted; a shadow across paper that fills the photo leaves a corner light, is not a border and stays.
  After resizing, a page that had such a border is turned straight first, the uncovered corners filled with the
  border's colour, then trimmed again with the same fuzz and shaved a few pixels (the paper/table blend at the edge),
  so a crooked page on a table keeps no dark wedges. Then the paper's light is estimated on a 200 px
  copy (a morphological close with a disk wider than a 2.5 cm seal takes the ink away, then a blur) and the page is
  divided by it, so shadows and a lamp's falloff go and the paper becomes white. For paper filling the photo the tilt is
  then measured with `-deskew 40%` on an 800 px copy and the page turned within its own size (under 0.2° it is left alone, turning would
  only soften 1 px lines), and a gentle level (8 %–92 %) follows. **Colour** stops there, **Grey** makes it grey, and
  **Black & white** takes one global Otsu threshold: no local threshold, which eats thin lines and stamps; the
  flattening already did the local part. Into a PDF (`PdfSharpConverter.EncodeForPdf`) colour and grey pages go as
  JPEG at the preset's quality (80 in the preset), black and white as a 1-bit BMP, which PDFsharp keeps at 1 bit (its
  PNG reader takes 8 bits only); the preset puts every photo on an A4 page at 200 dpi. On a route with two picture
  steps the cleaning runs on the first one only. With *Recognize text* on, the page is first cleaned into a JPEG (a 1-bit PNG for
  black and white) and Tesseract reads that (`RoutePlanner.Plan(ocrThrough:)`); without Tesseract the PDF is made
  without text and the file gets the notice `notice.scan_without_text`. A 12 MP photo takes about 1.5 s here.

- **Trim transparent borders** (preset *Trim transparent borders*, `ImageOptions.TrimTransparent`, #332) crops a PNG,
  WebP, … to the box around its pixels that aren't fully transparent (`ImageEncoder.TrimTransparentBorders`) and saves
  `name_trimmed` in the same format; the source is never overwritten. Only alpha counts: ImageMagick's own trim
  takes the corners' colour, so content touching a corner would lose a solid border. Pictures without transparent
  borders, fully transparent ones and multi-frame animations (each frame alone would shift) come out as they are.
  Formats that can't be transparent (JPG, HEIC, …) have nothing to trim: the preset is greyed out for them, and a
  JPG in a mixed selection fails with that reason instead of being re-encoded.
- **Animations.** An animated GIF, WebP, APNG, MNG, JPEG XL or AVIF keeps every frame and its timing when converted to
  one of these (animated GIF ↔ animated WebP ↔ APNG ↔ MNG ↔ JPEG XL ↔ AVIF, WebP lossy or lossless as the preset says,
  #988) and becomes a multi-page TIFF;
  other targets get the first frame. Multi-page TIFFs and PDFs stay one image per page in WebP and AVIF.
  - **Video → animated WebP** needs FFmpeg: one looping pass with its `libwebp_anim` encoder (`MediaEncoding.AnimatedWebp`).
    `FfmpegConverter` has a direct video → WebP edge (cost 15). Without it the route planner took video → still PNG →
    WebP (10 + 10), cheaper than the animated routes through GIF or APNG (15 + 10), so the WebP was one frame. The
    preset's image options decide the encoding: the quality slider sets a lossy WebP, *Lossless WEBP* writes every frame
    losslessly. Lossy output follows the video quality for its limits (20 / 15 / 12 frames a second, at most 1920 / 1280 /
    854 px wide, never upscaled: a 930 × 480 clip stays 930 × 480); lossless has no width limit (WebP's own is
    16,383 px) and keeps up to 30 frames a second, so its files are large. "Ask every time" for the compression offers the
    picture quality for a video → WebP (`AskedCompression.KindOf`); its size estimate reads a picture tile, so it can
    show "unknown" for a video.
  - **Animated AVIF** (#1200) needs no FFmpeg, but goes much faster with it. ImageMagick reads the frames and applies
    the preset either way. With FFmpeg and its libaom-av1 encoder (Filee's FFmpeg download has it),
    `Media/AvifSequenceWriter.cs` packs the frames into an APNG in the work folder (`Magick/Apng.cs`, exact delays) and
    FFmpeg's avif muxer writes the image sequence (`avis`): FFmpeg encodes 60 busy 480 × 270 frames in about 3 s, where
    ImageMagick's writer takes 50 s or more. Cancelling stops it, and the loop count stays (the muxer's `-loop`, the edit list's repeat). Only
    libaom-av1 is used: the avif muxer takes the alpha track as one grey plane, which SVT-AV1 doesn't encode, and
    FFmpeg's SVT-AV1 wrapper passes no packet durations, so the last frame's length would be a guess (a GIF's long
    pause at the end cut short). Colour is full-range BT.709 4:2:0 tagged as sRGB, the preset's quality the quantizer
    libheif would pick. An FFmpeg without libaom-av1, or one whose run fails (an old avif muxer), leaves the file to
    ImageMagick, which writes the sequence through libheif. Its writer stores no loop count (an animation that plays a
    set number of times loops for ever) and can't be interrupted. Both ways, the first frame is also stored as the
    still picture for viewers that don't play sequences, and ImageMagick reads such a file back frame by frame, also
    one FFmpeg wrote. Transparency stays (one alpha track, so `ImageEncoder.MatchAlpha` gives every frame an alpha
    channel when any frame is transparent, and none when all are opaque, which leaves out the alpha track). An AVIF
    source is an animation only when it is a sequence (`Magick/AvifSequence.cs`: major brand `avis` and a `moov` box).
    The items of any other AVIF (a burst, a visible gain map, pictures of their own sizes) stay separate pictures, one
    `_pN` file each. A still picture takes the same one-picture path as ever. On the way to video an AVIF counts as a
    photo (`ImageEncoder.Edge`): nearly all of them are, so an animated one becomes a video of its first frame rather
    than every AVIF going through a 256-colour GIF.
- **Playback speed** (preset option *Playback speed*, `ImageOptions.AnimationSpeed`: 0.25×, 0.5×, 0.75×, 1×, 1.5×,
  2×, 4×; shown for GIF, WebP, APNG, MNG, JPEG XL, AVIF and "same as source") rewrites the frame delays of an animation that stays
  animated (`Magick/AnimationTiming.cs`). Delays are divided by the speed in the target's own units (hundredths of a
  second for GIF, MNG and JPEG XL, milliseconds for WebP, APNG and AVIF) and rounded on the running total, so the whole animation
  keeps its new length. Players show a frame of 10 ms or less for 100 ms, so no delay goes below 20 ms (50 frames a
  second): a frame that would start sooner than that after the one before is dropped and its time goes to that one,
  which leaves frames out evenly. Source delays of 10 ms or less count as the 100 ms players show. Loop count and
  disposal stay; 1× (also every preset saved before the option) leaves the timing untouched. Video → GIF / APNG / WebP
  (FFmpeg) puts `setpts=PTS/<speed>` before the `fps` filter, so the frame rate limits stay. The speed changes only in
  the step that writes the output (`JobQueue`), never twice on a longer route.
- **APNG** (`Magick/Apng.cs`) is Filee's own code, written from the APNG specification: ImageMagick reads only an
  APNG's default image and writes APNG through an external FFmpeg. Every frame is an ordinary PNG decoded or encoded by
  ImageMagick; Filee handles the chunks around them.
  - Reading composes each frame onto the canvas as a player shows it: `fcTL` regions and offsets, blend `SOURCE` / `OVER`,
    dispose `NONE` / `BACKGROUND` / `PREVIOUS`, delays (a denominator of 0 means hundredths) and the loop count. A
    default image that comes before the first `fcTL` is not part of the animation and is skipped. Animated PNGs saved
    as `.png` are recognised by their `acTL` chunk and stay animated as GIF, WebP or APNG; other targets get the first
    frame.
  - Writing gives every frame the same pixel format (8-bit RGB, or RGBA when any frame is transparent or smaller than
    the canvas): the first frame is the default image (`IDAT`, so viewers without APNG support show it), the others are
    `fdAT` chunks holding only the rectangle that changed (dispose `NONE`, blend `SOURCE`); a frame identical to the one
    before lengthens its delay instead. Checked with FFmpeg's APNG demuxer.
  - APNG ↔ video needs FFmpeg: video → APNG uses its `apng` encoder and muxer (24-bit RGB, looping, the GIF's frame rate
    and width limits), APNG → MP4/WEBM/MOV its APNG demuxer. Animated WebP and GIF still reach video through GIF, a
    still picture through PNG.
- **More raster formats** through ImageMagick's own coders, each checked against `MagickNET.SupportedFormats` and
  converted there and back in `ImageFormatTests`: QOI, MNG (animated), DDS (DXT block compression, which is lossy; of
  a texture with mipmaps the largest image is read; uncompressed 32-bit pixels stored R, G, B, A, which ImageMagick
  reads with red and blue swapped, are swapped back when converting and in the crop tool), PCX, CUR (at most 256 × 256, larger pictures are scaled down; ImageMagick writes it as an icon, type 1, whose
  directory holds colour planes and bits per pixel where Windows reads the hotspot, so `CursorFile` makes every .cur a
  real cursor, type 2, clicking at the top left corner, or, from a CUR or ANI, where the source's hotspot is once the
  picture is resized, turned or mirrored), XPM,
  XBM and WBMP (1-bit), PAM, PFM, SGI (`.sgi`, `.rgb`, `.rgba`, `.bw`, always read as SGI; ImageMagick would take
  `.rgb` for headerless pixels), Sun Raster (`.ras`, `.sun`), MIFF and DPX. XBM, WBMP, PFM, PCX and Sun Raster are written
  without transparency (flattened onto the preset's background): PFM has none, and the alpha planes ImageMagick can
  put into PCX and Sun Raster are read by hardly any other program. Not offered: PICT, because ImageMagick can't read
  back direct-colour PICTs wider than about 130 pixels that it wrote itself.
- **Read only**: Photo CD (the 768 × 512 base image), OpenEXR and Radiance HDR. The bundled Magick.NET is the 8-bit
  (Q8) build without HDRI, so high-dynamic-range values are clipped to the displayable range and stored with 8 bits per
  channel; there is no tone mapping. Writing EXR or HDR from 8-bit pictures would only make larger files, so they are
  not targets.
- **JPEG XR** (`.jxr`, `.wdp`, `.hdp`, read only, Windows only; `Wic/`). ImageMagick has no JPEG XR coder in any build,
  so the picture is decoded by Windows' own codec (WIC's JPEG XR decoder, in every Windows 10 and 11) and handed to
  ImageMagick for the preset's options and the output format. Elsewhere the engine reports "not available on this
  platform". 8- and 16-bit pictures are converted to 8-bit sRGB by WIC. Fixed-point and float ones are linear scRGB
  (1.0 = SDR white at 80 nits), like the 64-bit half-float screenshots Windows saves on an HDR display (Xbox Game Bar,
  Win + Alt + PrtScn, Snipping Tool), and are tone-mapped (`Wic/HdrToneMap.cs`) instead of clipped:
  - the reference white is the luminance 99 % of the pixels stay below, between 1.0 and 4.0 (80–320 nits). Windows
    draws SDR content at the display's "SDR content brightness", so the white of a desktop screenshot lands there and
    its SDR parts come out as they were drawn; small highlights don't darken the picture;
  - values up to 80 % of that white are kept; above, an extended Reinhard shoulder takes everything up to the brightest
    pixel into the last 20 %, on the largest of R, G and B so colours keep their hue. A picture with nothing brighter
    than white is left as it is;
  - colours outside the sRGB gamut are clipped, then the sRGB transfer curve and 8 bits. An alpha channel that is
    opaque everywhere (HDR screenshots have one) is dropped.
- **DICOM** (`.dcm`, `.dicom`, read only). The Q8 build reads only 8-bit DICOM, while CT, MR and X-ray scanners store
  12 or 16 bits, so `Magick/Dicom.cs` (written from the DICOM standard, PS3.5 and PS3.3 C.7.6.3 / C.11.2) reads
  uncompressed files itself: implicit and explicit VR little endian, explicit VR big endian and deflated files, with or
  without the 128-byte preamble; 8 or 16 bits allocated, signed or unsigned; MONOCHROME1 (inverted) and MONOCHROME2,
  RGB and YBR_FULL (interleaved or planar); every frame of a multi-frame file. Grey values go through the rescale
  slope / intercept and the file's first window (centre / width) like a viewer's default view, or are stretched over
  the file's range when there is no window, to 8 bits. Compressed pixel data (JPEG, JPEG-LS, JPEG 2000, RLE) is left to
  ImageMagick, which manages only 8-bit images; others fail with a message asking for an uncompressed export.
- **FITS** (`.fits`, `.fts`, read only; `.fit` is left to Garmin's FIT). Astronomy pictures from telescope cameras,
  capture and stacking programs. `Magick/Fits.cs` (written from the FITS 4.0 standard) reads the first HDU with a
  picture, the primary one or the first IMAGE extension: 2880-byte blocks of 80-character cards, big-endian data,
  BITPIX 8, 16, 32, 64, -32 and -64, physical values BZERO + BSCALE × stored (BLANK integers become undefined), a
  cube of three planes as red, green and blue (other cubes give their first plane). The Bayer pattern comes from
  `BAYERPAT` or `COLORTYP` (RGGB, BGGR, GRBG, GBRG) at the first stored pixel, shifted by `XBAYROFF` / `YBAYROFF`.
  `ROWORDER = 'BOTTOM-UP'` turns the picture upright; without it rows are taken top-down, as capture programs write
  them. Tile-compressed files (fpack, a BINTABLE with `ZIMAGE = T`) fail with a message asking to `funpack` them.
  - **PNG, JPG and every other target** (`FitsRendering`): stretched automatically like a capture program's preview.
    The values are scaled to 0–1 over their range; per channel, the shadows are clipped 2.8 normalized MADs
    (1.4826 × the median absolute deviation) below the median and a midtones transfer function takes the median to
    0.2. A colour camera's mosaic is debayered first (bilinear: each missing colour is the average of the neighbours of
    that colour) unless the preset's *Debayer FITS from a colour camera* is off (`ImageOptions.FitsDebayer`); its
    channels are stretched one by one, so the sky comes out neutral. 8 bits per channel, then ImageMagick as usual.
  - **TIFF** (`TiffWriter`, as the Q8 build stores 8 bits): *Linear* (the data as it is, the default) or *Stretched*
    (`ImageOptions.FitsTiff`), at the file's own depth: 8-bit and 16-bit data stay so when they are whole numbers in
    range (unsigned 16-bit through BZERO 32768 included); 32-bit integers, floating point and signed or scaled values
    that don't fit become 32-bit floating point. Never debayered, so another program can still debayer the mosaic.
    Uncompressed, LZW or Deflate as the preset's TIFF compression says (integers with the horizontal predictor);
    turning and mirroring apply, resizing and the other picture options don't. FITS → TIFF costs a little more than
    other edges, so other formats are reached through a stretched picture, never through the linear TIFF.
- **SRTM elevation tiles** (`.hgt`, read only; `Magick/Hgt.cs`). Headerless square grids of big-endian signed 16-bit
  elevations in metres (north row first; 1201 × 1201 for SRTM-3, 3601 × 3601 for SRTM-1, or any `2 × n × n` byte grid
  with `n` in `2..10001`), `-32768` marking voids.
  - **TIFF** (`TiffWriter`): single-channel signed 16-bit (`SampleFormat = 2`, `BitsPerSample = 16`) keeping the exact
    elevations and `-32768` voids (`GDAL_NODATA` tag 42113). When the file name encodes a south-west tile corner (such
    as `N37W122.hgt` or `S12E045.hgt`, case-insensitive) and the tile is not rotated or mirrored, GeoTIFF placement tags
    are added (`ModelPixelScaleTag` 33550 with `1 / (n - 1)` degree spacing, `ModelTiepointTag` 33922 mapping raster
    `(0, 0)` to `(lon, lat + 1)`, and `GeoKeyDirectoryTag` 34735 for WGS 84 geographic `EPSG:4326` with
    `PixelIsPoint`). Uncompressed, LZW or Deflate follows the preset's TIFF compression.
  - **PNG and every other picture target**: valid elevations stretched linearly from min..max to 8-bit grayscale with
    voids in black, or colour-mapped RGBA PNG with voids transparent when `ImageOptions.RasterColours` is set
    (`Magick/RasterColouring.cs`). HGT → TIFF costs a little more than other edges so multi-step routes use the
    stretched picture.
- **CALS raster** (`.cal`, `.cals`, read only, #2175; `Magick/Cals.cs`, `Pdf/CalsPictures.cs`). MIL-PRF-28002 Type 1
  black-and-white scans of engineering and defence drawings: a 2048-byte ASCII header (sixteen 128-byte `keyword: value`
  records in any order, requiring `rtype: 1` and bounded `rpelcnt`, with optional `rdensty` defaulting to 200 dpi and
  optional `rorient`) followed by raw CCITT T.6 (Group 4) data. Tiled Type 2/3 files, non-CALS headers and truncated
  files without image data are refused. Filee never decodes Group 4 itself:
  - **PDF**: embeds the raw Group 4 stream directly as a 1-bit `/DeviceGray` Image XObject with `/Filter /CCITTFaxDecode`
    (`/K -1`, `/Columns`, `/Rows`, `/EndOfBlock false`, `/BlackIs1 false`), sized from `rpelcnt` / `rdensty` and turned
    or mirrored into place from `rorient` (unless the preset edits pixels).
  - **TIFF and other picture formats**: wraps the raw Group 4 bytes into a minimal one-strip Group 4 TIFF (`Compression 4`,
    `PhotometricInterpretation 0` WhiteIsZero, `X/YResolution` from `rdensty`, `Orientation` from `rorient`) — written
    directly for CALS → TIFF (unless the preset edits pixels), or handed in memory to ImageMagick for PNG, JPG, WEBP and
    every other picture target.
- **GeoTIFF** (`Magick/GeoTiff.cs`, `Magick/RasterColouring.cs`, `Magick/GeoTiffBands.cs`): 16/32-bit integer and
  32/64-bit float GeoTIFF bands are read by Filee and stretched linearly to grayscale (1–2 bands) or RGB (3+ bands)
  pictures, with `GDAL_NODATA` and NaN cells drawn black; ordinary 8-bit TIFFs stay on ImageMagick.
  Smaller copies (overviews, a preview) and masks inside a TIFF aren't pages: `Magick/TiffPages.cs` knows them by
  tag 254, and the readers leave them out. With
  `ImageOptions.RasterColours` (`Terrain` or `Viridis`, built-in **Elevation colours** and **Value colours** presets in
  the Maps field) and a PNG target, single-band GeoTIFFs (including 8-bit unsigned) and SRTM `.hgt` tiles render onto a
  5-stop sRGB colour ramp with no-data / NaN cells transparent (multi-band TIFFs and other formats are refused). With
  `ImageOptions.RasterBands` (`Split` or `Stack`, built-in **Split bands** and **Stack bands** presets in the Maps
  field) and a TIFF target, multi-band GeoTIFFs of any supported sample type (8/16/32-bit signed or unsigned integer,
  32/64-bit float) split losslessly into one single-band GeoTIFF per band (`_b1.tiff`, `_b2.tiff`, …) in a subfolder,
  and two or more GeoTIFFs with matching dimensions, sample type, map grid (`33550`/`33922`/`34264`) and `GDAL_NODATA`
  stack in user-chosen order into one multi-band GeoTIFF (`{name}_stacked.tiff`). Georeferencing tags (`33550`, `33922`,
  `34264`, `34735`, `34736`, `34737`) and `GDAL_NODATA` (`42113`) are kept; per-band `GDAL_METADATA` (`42112`) is
  dropped so band-indexed items do not become wrong. Caps: 64M pixels, 128M total samples, 256 MB per strip/tile, 64
  stacked bands, 64 KB per geo tag, 1024 B `GDAL_NODATA`, and 4096 GeoKeys.
- **Fujifilm HEIF** (`.hif`) is read as HEIC.
- **Rotate and flip** happen after the EXIF orientation is applied, in the one step of a route that turns images
  (`IImageTransformer`). There is no lossless JPEG rotation: a turned JPEG is re-encoded, at its own estimated quality
  when that is lower than the preset's, so a phone photo saved at 75 doesn't come back bigger at 95.
- **Logo watermark** (preset card *Watermark*, `ImageOptions.Watermark`, #2093; `Magick/Watermarker.cs`) puts a logo on
  every picture a preset writes, in the same step of the route as rotate and flip, after the picture is upright, resized
  and made black and white, before a background or frame is added. The card is offered where the editor shows the image
  options (a picture target, not a tool, GeoTIFF bands split or Live Photo), and a shared preset of another kind comes
  in without it. A file whose route has no step that changes pictures fails rather than being written without the logo
  ("works on images only"). PDFs keep their own text watermark.
  - **The logo** is a PNG, WebP or SVG file of at most 32 MB and 3000 × 3000 pixels (an SVG is drawn at 3000 pixels
    on its longer side when it is chosen, and kept as that picture; an animated WebP is refused). When it is chosen,
    Filee copies it into the `watermarks` folder of its data folder, named by its content (the first 16 bytes of its
    SHA-256), and the preset names only that copy: moving or deleting the original doesn't break the preset, and the
    preset says nothing about where one's files are. When the app starts it removes copies that no preset and no
    history entry names and that no conversion has used for 30 days, and removes none while the presets or history
    can't be read. A preset shared, exported or installed from the gallery keeps its watermark settings but not the
    logo; its pictures fail ("the watermark logo is missing") until a logo is chosen. A logo that can't be read also
    fails the picture rather than writing it without the watermark. A portable Filee's first start copies the logos
    with the presets or history; the command line reads the logos of the data folder it uses.
  - **Place and size** are parts of each picture's shorter side, so a logo looks the same on tall, wide and panorama
    pictures: its longer side is 2–60 % of the shorter side (25 % by default), placed at one of nine places with a
    margin of 0–20 % (4 %), and always kept inside the picture. Opacity is 5–100 % (85 %).
  - **Colour.** *Automatic* (the default) turns a white, grey or black logo into whichever of white and black stands
    out against the part of the picture under it: black when that part's mean relative luminance is above
    √(1.05 × 0.05) − 0.05 ≈ 0.18, where the two have the same WCAG contrast. Transparent parts count as the preset's
    background colour, or as Add background's colour (the middle of its gradient) when the picture is set on one; a
    picture behind isn't read for this. A logo in colour (more than 1 in 20 of its visible pixels with channels more
    than 24 apart) keeps its colours, also on a black-and-white preset; so does one with both light and dark parts
    (more than 1 in 20 of its visible pixels each in the top and bottom thirds of brightness), such as a mark on white
    saved without transparency, which one colour would make a solid block. *White* and *Black* make any logo that
    colour. An animation gets one colour, judged on its first frame, so the logo doesn't flicker; the pages of a
    document each get their own.
  - **Colours of the picture.** The logo's sRGB colours are brought into a picture's own colour profile (Adobe RGB, a
    CMYK print profile such as FOGRA39) before it is laid on, so a brand colour stays that colour; a CMYK picture
    without a profile gets ImageMagick's plain conversion.
  - **One watermark per picture written:** each page of a PDF or multi-page TIFF turned into pictures, each frame of an
    animation, one on a picture merged from several. "Only if smaller" never keeps the original in place of a
    watermarked result, since the original has no watermark; the compression window's estimate says so too.
- **Layered files.** PSD/PSB convert from Photoshop's composite (ImageMagick merges the layers when a file was saved
  without "maximize compatibility"). GIMP's XCF and Paint.NET's PDN are read by Filee itself (below).
- **LIVP** (an iPhone Live Photo as iCloud downloads it: a ZIP of the photo, HEIC or JPEG, and its MOV) is read as its
  photo, taken out of the package in memory (`LivePhotoSource.ReadStill`, at most 64 MB); its video is FFmpeg's (see
  Live / Motion Photos there).
- **Pictures → PDF** (`PdfSharpConverter.ImageToPdf`, also each picture of *Merge PDF*): lossy photos, JPEG and HEIC
  (.heic, .heif, .hif), go in as JPEG at the preset's quality, never below 85 (#1873: a HEIC stored losslessly made a
  PDF many times its size and looked no better). Every other picture, and a photo with transparency, goes in
  losslessly as PNG. AVIF and WebP can be lossless, so they stay PNG.
- **CMYK pictures → PDF** (#1027, #1055): print work keeps its colours. PDFsharp's image import takes grey and RGB
  only, so `Pdf/CmykPictures.cs` writes the image itself: CMYK, with the picture's own ICC profile as an ICCBased
  colour space (else DeviceCMYK); a JPEG or HEIC source as JPEG data (ImageMagick writes CMYK JPEGs inverted with Adobe's
  APP14 marker, undone with a Decode array), others as their samples compressed losslessly; transparency as a soft
  mask. Grey and RGB pictures go in through PDFsharp as before.
- **KRA** (Krita's own file, a ZIP of the layers) is read as the merged picture Krita stores at its top for other
  programs (`mergedimage.png`, `Krita.ReadMerged`, at most 256 MB, in memory), so it looks as it does in Krita. A file
  without one gives a clear error. Krita's backup of the previous save, `name.kra~`, is the same file and is read the
  same way; its output is named `name.png`. Watch folders skip it (and any name ending in `~`), as it is written next
  to the drawing on every save.
- **ORA** (OpenRaster layered art, written by Krita, MyPaint and GIMP: a ZIP of the layers and the stack's XML) is read
  as the merged picture its editor stores at its top for other programs (`mergedimage.png`, `OpenRaster.ReadMerged`, at
  most 256 MB, in memory), the same way as a Krita file, so it looks as it does in its editor. A file without one gives
  a clear error. Exporting it as PNG from Krita, MyPaint or GIMP is the fallback.
- **PDN** (Paint.NET's own file) is read by Filee itself (`PaintNet`): an XML header, the document in .NET binary
  serialization, read as plain data with System.Formats.Nrbf (no type it names is ever created), then each layer's BGRA
  pixels in gzip-compressed chunks. For PNG, JPG and every other target the visible layers are merged with Paint.NET's
  own blend formulas (all 14 modes, layer opacity), so the picture looks as it does in Paint.NET. To **PSD / PSB** the
  layers are kept, for Photoshop, GIMP and Krita: names (also as Unicode, `luni`), opacity, visibility and the blend
  modes Photoshop shares (Multiply, Additive as Linear Dodge, Color Burn, Color Dodge, Overlay, Difference, Lighten,
  Darken, Screen; Reflect, Glow, Negation and Xor become Normal), with the merged picture first. ImageMagick's PSD
  writer stores a layer's visibility in the wrong bit and locks its transparency, so `PaintNet.SetLayerFlags` sets the
  flags afterwards. A preset that changes the picture (resize, rotate, …) gives one merged picture instead.
  Filee also **writes** PDN (`PaintNetWriter`), in the shape Paint.NET 4.2 saves and every later version opens (the
  same records, class metadata and 256 KB gzip chunks, and a thumbnail in the header): any picture becomes one layer
  named Background, and a **PSD / PSB** keeps its pixel layers, each at its place on the canvas, with its Unicode name,
  opacity, visibility and the blend modes Paint.NET shares. PDN → PSD → PDN gives back the same layers, pixel for
  pixel. A PDN is a target only where the Design & print field is on.
- **XCF** (GIMP's own file) is read by Filee itself (`Xcf`), for every version GIMP writes (0 to the latest of GIMP 3):
  64-bit pointers from XCF 11, tiles uncompressed, RLE or zlib, 8, 16 and 32-bit integer, half, float and double
  precision, RGB, grayscale and indexed, layer groups and layer masks. ImageMagick reads only 8-bit files without
  zlib and merges them its own way. For PNG, JPG and every other target the layers are merged as GIMP 2.10 and 3 draw
  them (`XcfBlend`): every layer mode, legacy ones included, but Dissolve (GIMP scatters its pixels at random; Filee
  draws it as Normal, so a Dissolve layer that isn't fully opaque looks different), each in its blend and composite space (linear RGB,
  perceptual RGB or CIE Lab) with its composite mode, the opacity, masks, groups and pass-through groups (with GIMP's
  shortcut of drawing some as ordinary groups), and GIMP's rule that a layer over nothing yet is drawn as it is. On
  260 random pictures GIMP 2.10 made (every mode, opacity, offset, mask and group), 246 come out pixel for pixel as
  GIMP shows them and the others within one level. Pixels are kept at 8 bits, so a picture of a higher precision is
  merged from 8-bit values: of 120 such random pictures, 105 come within one level of GIMP, the rest within a few,
  more only where a mode blows small differences up (Dodge or Burn close to white or black). Non-destructive filters
  of GIMP 3 aren't applied. Before any pixel is read, a file is refused when its layers and masks (groups' masks
  included) claim more than the pixel budget, more tiles than the file can point at, or more merging than sixteen
  times the budget (canvas × shown layers and groups); a pointer listed twice is damage, and names are kept to 1 KB.
  Merging can be cancelled row by row, whatever the target (every engine that reads pictures passes the job's
  cancellation on). To **PSD / PSB** and **PDN** the layers are kept:
  names (Unicode), opacity, visibility, the place on the canvas and the blend modes the target shares (others become
  Normal), with GIMP's merged picture first in a PSD. When the layers, each on a canvas of its own, would take more
  than Paint.NET's pixel budget (canvas × layers), the merged picture becomes the one layer instead, so the
  conversion still works and Filee can read the result back. Neither has layer groups: a group whose layers look the same
  without it (pass-through at full opacity, or Normal holding only Normal layers, without a mask) gives its layers,
  named "Group / Layer"; any other becomes one layer of its merged result. Masks are applied to the layers' alpha.
  Filee also **writes** XCF (`XcfWriter`): 8-bit RGB with alpha, RLE tiles, no groups, at the lowest version that
  holds the layers as GIMP itself chooses it (version 0 for most, 2, 9 or 10 for later modes), with 32-bit pointers,
  which GIMP 2.10 and 3 open. Any picture becomes one layer named Background; PDN and PSD / PSB keep their layers,
  each cut to its pixels at its place, in GIMP's legacy modes, which mix in perceptual RGB as Paint.NET and Photoshop
  do. XCF → PDN → XCF gives back the same layers pixel for pixel; through PSD, ImageMagick rounds the alpha of layers
  below full opacity. An XCF is a target only where the Design & print field is on.
- **VTF** (Valve Texture, the Source engine's texture: Garry's Mod, Counter-Strike: Source, Team Fortress 2, Half-Life 2
  mods) is read and written by Filee itself (`Vtf`, `VtfWriter`), so no VTFLib or VTFEdit is needed. Written as VTFEdit
  does by default: version 7.2, each side rounded to the nearest power of two (at most 4096 px, as Source draws other
  sizes wrong), every mipmap down to 1 × 1 made from the full-size picture, **DXT1** for an opaque picture and **DXT5**
  (with the eight-bit-alpha flag) for one with transparency, a DXT1 thumbnail of at most 16 × 16 and the reflectivity
  (the average colour in linear light) Source uses for bounced light. ImageMagick resizes and compresses the DXT blocks
  (its DDS writer, without its header). The frames of an animation or the pages of a multi-page file become the frames
  of one animated texture. Read: versions 7.0 to 7.5 (from 7.3 the image data is found through the resource list), DXT1,
  DXT3, DXT5 and every uncompressed format VTFLib knows except the palette format P8; the largest mipmap of every frame,
  the first face of a cube map and the first slice of a volume texture. Before any pixel is read, a file is refused
  when a side is over 16,384 px, its frames claim more than Paint.NET's pixel budget (256 million pixels), it claims
  more mipmaps than its sides allow or it holds less image data than its header claims (sizes counted in 64 bits); the
  writer keeps to the same budget (16 frames at 4096 × 4096), so Filee reads back every texture it writes. The `.vmt`
  material that points to a texture is not written: its path depends on where the texture goes under `materials/`. A
  VTF is a target only where the Games field is on.
- **BLP** (Blizzard Texture, #644: Warcraft III's BLP1 and World of Warcraft's BLP2) is read by Filee itself (`Blp`,
  read only). The largest mipmap (level 0) is decoded as one picture. **BLP1** reads palette-indexed textures (0, 1, 4
  or 8 alpha bits) and JPEG-compressed textures (shared header plus mipmap 0 decoded by ImageMagick, blue-first 3- and
  4-channel data mapped back to RGBA, opaque when `alphaBits` is 0). **BLP2** reads palette-indexed textures, DXT1,
  DXT3 and DXT5 (reusing `Vtf`'s block decoder) and uncompressed BGRA textures, opaque when `alphaDepth` is 0. BLP0
  (Warcraft III beta, mipmaps in separate files), dimensions of 0 or over 65,535 px, textures over the 256-million-pixel
  budget and files whose offsets or sizes extend past the end are refused before allocating pixel buffers.
- **IFF ILBM / PBM** (Deluxe Paint pictures, #2264: `.lbm`, `.ilbm`, `.iff`) is read by Filee itself (`Ilbm`, read
  only). Supports Amiga planar **ILBM** (1–8 bit paletted, Extra Half-Brite, HAM6, HAM8, and 24-/32-bit true colour)
  and MS-DOS chunky 8-bit **PBM**, both uncompressed and ByteRun1-compressed. Scales 4-bit OCS palettes whose low
  nibbles are all zero, falls back to a grey ramp when `CMAP` is absent, applies transparency from a mask plane
  (`masking = 1`) or transparent colour (`masking = 2`), and outputs RGB when all pixels are opaque. Keeps exact pixels
  without aspect-ratio scaling. Non-picture IFF forms (`8SVX`, `ANIM`, …), missing `BMHD`/`BODY` chunks, unsupported
  plane counts, truncated streams and images over the 256-million-pixel budget are refused before allocating pixel
  buffers.
- **Aseprite sprites** (#2351: `.aseprite`, also from LibreSprite) are read by Filee itself (`Aseprite`, read only):
  32-bit RGBA, 16-bit grayscale and 8-bit indexed pixels, raw, zlib-compressed and linked cels, all 19 blend modes, and
  a palette that changes between frames. Cels are stacked by layer and z-index. The layers of a group are drawn straight
  onto the sprite, unless its header says groups are composited on their own; then the group's opacity and blend mode
  apply too. Hidden and reference layers are left out. Tilemap layers, sprites over the 256-million-pixel budget (all
  frames together, and all cels together) and small files that would draw large cels over and over are refused. The
  `.ase` extension isn't taken: Adobe's colour swatches use it too.
- **EXE / DLL** (a Windows program or library, #1188) is read as its icon, the one Explorer shows: the first icon group
  of its resources, put back together as an `.ico` in memory (`ProgramIcon`, Filee's own reader for 32 and 64-bit PE
  files; only the headers and the icon are read, at most 64 MB, and the file is never loaded or run). To ICO it is
  that icon as it is, every size the program has, unless the preset changes the picture or asks for other icon
  sizes; then, as for every other target, the largest size is converted. A file without an icon of its own, or a
  16-bit or damaged one, gives a clear error. Programs are converted only when dropped or named: watch folders and
  folders given to the command line skip them, and Recent conversions never opens one.
- **ANI** (a Windows animated cursor, #1365) is read by Filee itself (`Ani`): a RIFF file whose frames are whole .cur or
  .ico files, each decoded by ImageMagick at its largest size. To GIF, APNG, WebP and the other animated targets every
  step plays in the order of its `seq ` chunk (frames can come back), for the time its `rate` chunk or the header gives
  (jiffies of 1/60 s, rounded to hundredths), looping forever; other targets get the first step. To **CUR** the first
  frame is written as stored, every size and its hotspot; a preset that changes the picture converts it, and the
  hotspot follows it when it is resized, turned or mirrored (trimmed or set on a background, it goes to the top left
  corner; see CUR above). Files are read in memory with their sizes checked (at most 64 MB, 1,024 frames, 4,096
  steps, 32 sizes a frame, 1,024 px a side, and a pixel budget for all sizes and steps together, checked before
  ImageMagick decodes anything); frames stored as raw bitmaps (no `AF_ICON` flag, which Windows' own loaders hardly use) and
  damaged files give a clear error.
- **Live / Motion Photos from a video** (JPG and HEIC targets) are FFmpeg's: the clip and the photo's frame come from
  it, ImageMagick or the HEIC writer only encode that frame (see *Making Live / Motion Photos* there).
- **Camera RAW** (DNG, CR2, CR3, NEF, ARW, …, and `.raw`) is decoded by LibRaw to sRGB, by default with the camera's
  white balance and AHD demosaicing, and turned upright (EXIF orientation). LibRaw gives no EXIF, only the RAW file's
  XMP, and ImageMagick's own `dng:*` values are rounded (#1545). So with ExifTool installed and "Keep metadata (EXIF)"
  on, ExifTool copies the RAW's EXIF (`ExifTool.ExifBlockAsync`) while LibRaw decodes, and it is attached to the picture
  as a JPEG's EXIF is: it goes wherever a JPEG's goes (JPG, PNG, WebP, AVIF, JPEG XL, HEIC, APNG, MNG, an upscaled
  picture; not TIFF, JPEG 2000 or PSD, which don't get a JPEG's either) and is counted in the size limit; with "Keep
  metadata" off nothing is copied. The maker notes and the embedded previews are left out, and Orientation is 1, as the
  picture is upright. The values are copied as they are, not as ExifTool prints them. What describes the RAW rather than
  the decoded picture is left out or set: no resolution (ImageMagick would write it as 0 dpi), no gamma, no Panasonic
  IFD0 CFA pattern (a number, not an EXIF table), ColorSpace sRGB. The picture's width and height in the EXIF are its
  own, in a HEIC too. The EXIF is copied only for those targets, when the picture is the conversion's output (not a picture
  on its way to another engine, nor a page or frame joined into a PDF, a multi-page TIFF, a video or merged images). A
  RAW with no EXIF (Canon CRW, old Sigma X3F, Kyocera `.raw`) has nothing to copy; one ExifTool can't read at all is
  told apart from it by ExifTool's own error and counts as a failure. ImageMagick leaves an EXIF block longer than a
  JPEG's segment holds (64 KB) out of a JPEG. Without ExifTool the picture converts as before, without the EXIF; when
  ExifTool fails, too, and the file says the EXIF couldn't be copied (the reason is logged).
  A preset that makes pictures has **Camera RAW settings** (#1551, `ImageOptions.Raw`, the preset editor's Camera RAW
  card): the picture is either the RAW data developed or the **camera's JPEG**, the largest JPEG LibRaw finds in the
  file (`CameraJpeg`), used when its longer side is at least 0.9 of the picture's, given the RAW's orientation and XMP
  (and its EXIF, as above) and not changed further; otherwise the RAW data is developed, and the conversion says so
  (merged pictures can't say it). A camera set to Adobe RGB writes its JPEG in Adobe RGB with no profile and says so
  only in the RAW's EXIF or maker notes (a DNG in its preview's colour space): ExifTool reads them, whenever the
  camera's JPEG is read (Keep metadata on or off, the Develop RAW window too), and that JPEG is turned into sRGB, which
  is what viewers take a picture without a profile for and what the copied EXIF says. Without ExifTool, or when it can't
  read the file, the JPEG is used as it is and looks less colourful. LibRaw is told the white balance (as shot or auto)
  and the demosaicing (AHD, modified AHD, DHT, DCB, PPG, VNG or linear); the other settings are applied to the decoded
  picture after its sRGB curve (`RawDevelop`): exposure and the temperature and tint fine-tuning in linear light, the
  tone sliders (highlights, shadows, whites, blacks) and contrast as curves that never turn back, saturation around the
  Rec. 709 luma, then wavelet noise reduction and an unsharp mask. Their curves and strengths are Filee's own, not a
  match for another program. They work on the 8-bit picture LibRaw gives after its automatic brightness (the Q8 build),
  so a negative exposure darkens highlights that were already clipped but can't bring back their detail. Settings that
  change nothing decode as before, and the settings apply only when the target is a picture (not a PDF, a video or a
  vector), from the donut, watch folders and the command line alike. With "Adjust each picture before converting" the
  RAWs dropped on the donut open **Develop RAW** first (`RawDevelopWindow`), after the save dialog when the preset asks
  where to save; other files convert with the saved settings. It isn't offered for files from a browser, results for the
  clipboard, or a preset that makes one file of all the pictures. The RAW is read at full size and scaled to 1600 px
  (`RawPreview`), again only when the white balance, demosaicing or picture change; each slider develops a copy with the
  same steps, shown before, after, or split by a handle. The preset editor's "Adjust with a preview…" opens it on a RAW
  of one's own to set the preset's settings. Watch folders and the command line use the saved settings without asking.
- **EMF/WMF** are rendered through GDI+ (Windows only) at the preset's render DPI (at least 150), keeping their
  physical size in PDF output.
- **SVG → PDF** replays the drawing into Skia's PDF backend: paths, gradients and clips stay vector. Text is written
  as glyph outlines (shaped with HarfBuzz), because SkiaSharp's PDF backend has no font subsetter and would embed
  every font whole (13 MB for one line of Korean). SVG → images is rendered at its final size: the preset's DPI, at
  least 1024 px on the long edge, or exactly the preset's resize target. External files next to the SVG are
  loaded; nothing is fetched from the network and scripts don't run.
- **Obsidian Canvas** (`.canvas`, JSON Canvas 1.0, read only; `Vector/Canvas/`) is read by Filee itself and drawn as
  SVG in the look of Obsidian's light theme: groups as tinted frames with their label above, lines as curves from
  side to side with their arrow heads and labels, then the cards in the file's z-order. Text cards show their
  Markdown simply (headings, bold, italic, strikethrough, highlights, code, lists and task lists, quotes, tables,
  links and `[[internal links]]`), laid out with the typefaces the CAD text uses (a CJK font for the letters the
  sans-serif one lacks) and clipped to the card. File cards show a note (`.md`) or a picture (PNG, JPEG, GIF, BMP,
  WebP, AVIF, SVG) only when it is in the canvas's folder or below (vault paths from above it are looked for there
  without their first folders; `..`, absolute paths, other computers and URLs are never looked at), otherwise their
  name; link cards show their address and nothing is fetched. Pictures are checked before decoding (50 MB, 100
  megapixels), decoded by the reader of their extension, shrunk to at most 2048 px and embedded (at most 200 a
  board). Presets 1–6 are Obsidian's light-theme colours, `#RRGGBB` is taken as it is. → **Markdown** lists the
  cards group by group, top to bottom, the cards' headings moved below their group's, pictures copied beside it
  (`_files`), and the lines at the end (`A → B: label`); it costs 15, so PDF and pictures are the drawing. Files are
  checked before layout (32 MB, 10,000 cards, 20,000 lines, coordinates within ±1,000,000, a board at most 200,000
  px a side, 100,000 characters a card, an SVG of at most 96 MB): a `.canvas` without a `nodes` or `edges` array is
  refused as not a canvas, one without cards as empty, a damaged one with a clear error. Cards of an unknown type and
  lines to a missing card are left out, as Obsidian does.
- **Excalidraw drawings** (`.excalidraw`, #2480, read only; `Vector/Excalidraw/`) are read by Filee itself and drawn as
  SVG (then PDF, PNG and the other pictures through the vector engine). The JSON scene's elements are drawn in their
  saved z-order: rectangles, ellipses (whole or wedges), diamonds, sticky notes, lines, arrows, freehand strokes,
  text and embedded pictures. Position, rotation, stroke and fill colours, opacity, dashes, arrow heads (other
  arrow-head kinds fall back to a plain arrow), text alignment (left to right) and picture crops, flips and
  transparency are kept; clean vector strokes and flat fills replace
  rough.js's hand-drawn jitter and hachure texture, and the Excalidraw fonts fall back to Filee's installed sans-serif
  and CJK fonts. Sticky notes keep their box and text, without the fold, shadow or date footer. Frames are containers:
  their outlines and names aren't drawn, their children are clipped to the frame and take its opacity, and arrows and
  arrow labels aren't clipped. Element types Filee doesn't know yet and missing or damaged embedded pictures are left
  out with a notice (a supported element left in the output is never silently dropped). Files are checked before
  drawing (32 MB, 10,000 elements, 1,000,000 path points, coordinates within ±1,000,000, 200,000 px extent, 100,000
  characters of text, an SVG of at most 96 MB); embedded PNG, JPEG, WebP and GIF data URLs are checked before
  decoding (16,384 px a side and 100 megapixels all pictures together, 64 MB stored together), other URLs are never
  read or fetched, and the output is written through a sibling temp file.
- **MOL chemical structures** (`.mol`, MDL CTfile V2000, #954, read only; `Vector/Chemistry/`) are read by Filee itself
  and rendered directly to **PNG** and **SVG** with SkiaSharp (PDF and other picture formats follow from there). The
  file's 2D coordinates (Z ignored) are scaled so the median bond length is 60 px on a white background with black
  anti-aliased lines and capped at 4096 px per side. Single, double (inset and shortened toward the centroid inside
  3–8 membered rings, centred pair outside), triple, aromatic (bond type 4 drawn as a solid outer bond with a dashed
  inner line inset toward the ring centroid), wedge (stereo 1), hash (stereo 6) and wavy either (stereo 4) bonds are
  drawn. Heteroatoms and charged, isotopically labelled or isolated carbons are labelled with implicit hydrogens from
  standard valences, trailing superscript charges (`M  CHG` or atom-block codes) and leading superscript isotopes
  (`M  ISO` or atom-block mass difference); carbon skeleton vertices stay unlabelled and bond lines stop cleanly
  outside label boxes. Files are bounded before allocation (16 MB, 4096 bytes/line, 100,000 lines, 10,000 atoms,
  10,000 bonds); V3000 files are refused with their own error (`error.mol_v3000_unsupported`).
- **XMind mind maps** (`.xmind`, #1004, read only; `Vector/XMind/`) are read and laid out by Filee itself — both
  XMind Zen / 2020+ (`content.json`) and XMind 8 (`content.xml`, with optional `styles.xml`) — and rendered as **SVG**
  (all sheets stacked top to bottom under their sheet titles; PNG, JPG, DXF and other images follow from there; bundled
  thumbnails are not copied) and **PDF** (one vector page per sheet). When both `content.json` and `content.xml` are
  present, `content.json` wins. Balanced mind maps, logic charts (right/left) and top-down org charts are laid out with
  wrapped CJK/Latin titles, curved branch connectors, detached (floating) topics below the map, dashed relationship
  curves with labels, topic labels, note indicators, plain-text hyperlinks, image placeholders and plain `#RRGGBB`
  colours; markers, summaries, callouts and embedded image bitmaps are left out. Encrypted archives (`encryptionData`
  in manifest) are refused (`error.xmind_encrypted`), XML DTDs/entities are prohibited, and ZIP entries (100,000),
  decompressed content size (64 MB), sheets (50), topics (20,000), nesting depth (64), relationships (5,000) and
  canvas size (200,000 px) are bounded.
- **draw.io diagrams** (`.drawio`, `.dio`, #1220, read only; `Vector/DrawIo/`) are read by Filee itself — both plain
  `<mxGraphModel>` XML and `<mxfile>` pages whose diagram text is base64 + raw DEFLATE + URL-encoded XML — and drawn as
  **SVG** (the first page with something on it; PNG, JPG, DXF and other formats follow from there) and **PDF** (one vector page per non-empty
  `<diagram>` page). Parent-relative coordinates of groups, containers and swimlanes accumulate iteratively, hidden
  layers (`visible="0"`) are skipped, common shapes (rectangle, rounded rectangle, ellipse, rhombus, triangle, hexagon,
  cylinder, parallelogram, process, document, cloud, actor, note, swimlane, text and embedded `data:` images; external
  URLs are dropped) and connectors (straight, waypoints, orthogonal L/Z routing, boundary clipping, arrowheads and edge
  labels) are rendered, and `html=1` labels are converted to plain text lines. XML DTDs/entities are prohibited and
  input size (16 MB), decompressed size (64 MB, deflate-bomb guard), cell count (100,000), nesting depth (256) and
  coordinates (±1,000,000) are bounded before layout.
- **ICNS** files are written with every size iconutil makes (16–1024 px, PNG), the picture centred on a transparent
  square; reading takes the largest image (PNG, JPEG 2000 or the old RLE + mask entries).
- **Illustrator** files (`.ai`, and `.ait` templates) saved with "Create PDF compatible file" (the default since Illustrator 9) are PDFs and need
  nothing extra; PostScript-based ones need Ghostscript.
- **CMYK pages** (#1027). PDFium renders RGB only, so a print file (a CMYK PDF, or an Illustrator file through its
  PDF) → JPG or TIFF is rendered by Ghostscript instead when it is installed: `tiff32nc` (8-bit CMYK) at the preset's
  render DPI, cut to the crop box, anti-aliased, then written like PDFium's pages (quality, resize, `_p{n}` names,
  multi-page TIFF, long images, size limits). `Pdf/PdfCmykContent.cs` decides per document with PdfPig, from the
  first 20 selected pages: DeviceCMYK colours (`k` / `K`, also inside forms), four-channel ICC colour spaces,
  Separation / DeviceN (spot colours), CMYK pictures and gradients. DeviceCMYK values come out as the document gives
  them (Ghostscript's default CMYK profile is both their source and the output). When the colour spaces embed one CMYK
  ICC profile (Illustrator print files often do, such as Japan Color 2001 Coated) and there is no output intent,
  Ghostscript uses that profile at both ends too, so its ink values stay as written; several different embedded
  profiles are not guessed. When the PDF has an output intent with a CMYK profile (PDF/X), Ghostscript renders into
  that profile and the picture carries it; otherwise the picture is untagged CMYK, which keeps the numbers and leaves
  the profile to the print shop (Ghostscript's own default profile is removed). RGB documents, a grayscale preset,
  other targets (PNG, WebP, …), a PDF PdfPig can't read and PCs without Ghostscript keep PDFium's RGB rendering.
  When a CMYK file comes out in RGB only because Ghostscript is
  missing or failed on it, the result says so (`notice.cmyk_needs_ghostscript`, `notice.cmyk_render_failed`): print
  work shouldn't change colour unseen.
- EPS and PS → PNG go straight through Ghostscript's `pngalpha` device, so the background stays transparent;
  JPG, WebP, … and AI reach images through PDF (Ghostscript → PDFium), and SVG reaches EPS through PDF.

## Tracing (raster images → SVG)

Built in (`Vector/Tracing`), no Potrace or other program: Filee's own code, written from published descriptions of the
steps (no code of Potrace, AutoTrace or VTracer is used). Every raster format ImageMagick reads (PNG, JPG, BMP, GIF,
WEBP, TIFF, HEIC, PSD, RAW, DICOM, …) is traced, and other raster images through PNG (ICNS, APNG). Only raster images are traced:
PDF, EPS, PS, AI, EMF/WMF, CDR, documents and videos are never redrawn from a rendering, so without a real vector
route they have no SVG target (PDF → SVG, for example, needs LibreOffice). The first frame or page is used, turned upright, in sRGB. The SVG has the picture's pixel size
(`width`/`height`/`viewBox` in pixels), so it lines up with the original.

- **Black and white** (*Line art to SVG*: logos, signatures, scans): pixels darker than Otsu's threshold are ink
  (transparent pixels count as white paper). On a transparent background the opaque pixels are the ink, or only their
  darker part when the opaque area itself is light and dark. One black `<path>` on a transparent background.
- **Colour** (*Trace to SVG*: illustrations, icons): k-means reduces the picture to the preset's number of colours
  (2–64; run on the mean colours of 32 768 colour boxes weighted by their pixel counts, so it sees every pixel). One-pixel
  bands of in-between colours along edges (anti-aliasing) join the colour on either side; regions smaller than a few
  pixels (more on large pictures) join the neighbour they share most border with. Colours are stacked largest first,
  and each colour's shape is the union of itself and every colour above it: lower shapes run under upper ones, so no
  background shows through between neighbouring shapes. Transparent areas stay transparent. One `<path>` per colour.
- **Outlines**: each shape's boundary is followed along the pixel edges (inside always on the right, so holes come out
  reversed and fill correctly with the non-zero rule; pixels touching only at a corner stay one shape). Outlines
  smaller than the speck size are dropped (and small holes filled).
- **Curves**: the staircase is replaced by points on the edge it approximates (midpoints of the steps); corners are
  kept where two long pixel runs meet, at the ends of thin lines, where the direction turns sharply within two
  pixels, or where a gentler turn happens all at once (unlike a small circle). Points between corners are smoothed;
  stretches that stay within half a pixel of a line without bending become lines; the rest becomes cubic Béziers
  fitted by least squares (Philip J. Schneider, "An Algorithm for Automatically Fitting Digitized Curves", Graphics
  Gems, 1990), meeting lines and each other with matching tangents.
- **Options** (Settings → Presets): mode, colours (colour mode) and *Detail* 0–100. Low detail drops larger specks,
  smooths more and allows the curves 1.15 px of deviation; high detail keeps every pixel's shape (0.25 px). The
  default 50 drops specks under 6 px (black and white) or merges regions under 17 px (colour), at 0.7 px; speck and
  region sizes grow with pictures larger than 1000 px (up to four times).
- **Command limit** (*Limit path commands*, off by default): some laser software refuses an SVG with many path commands (Flux
  Beam Studio from 50 000). With the option, a picture that gives more than 40 000 is traced again with larger specks and
  regions, looser curves and then fewer colours, up to eight times, the last four at half the size each; the SVG keeps the
  picture's size and says so in a comment, also when the last try is still over the limit.
- **Size and speed**: pictures over 6 megapixels or 4096 px on a side are reduced before tracing; the SVG keeps the
  original size and says so in a comment. A 2000 × 2000 illustration traces in 1–3 s at 16 colours and well under a
  second in black and white; a noisy 2000 × 2000 photo at 16 colours takes about 4 s (64 colours about 5 s, and a
  20 MB SVG). Photos are not what tracing is for: they come out as posterized patches.
- **Routes**: tracing is the only raster → SVG route and costs 40 (`VectorConverter.TraceCost`), more than any route
  from an image to a format SVG leads to, so it is never a step on the way to PDF, PNG, EPS, …; a test checks every
  pair of formats. Its edges are marked `ImageSourcesOnly`: the planner uses them only when the file being
  converted is a raster image (`FormatCategory.Image`), so a vector file rendered to PNG can't be traced; a test
  checks this for every pair of formats too. Through SVG, pictures reach DXF and DWG.

## SVG → DXF / DWG

`Vector/SvgDxfWriter.cs` writes the drawing's outlines with ACadSharp (DXF in the preset's version like the CAD engine; DWG is
DXF → DWG by the CAD engine). The SVG is loaded with Svg.Skia as for PDF output, so groups, transforms, `<use>`,
nested `<svg>`, CSS and text are resolved the same way.

- Circles and ellipses become CIRCLE and ELLIPSE (also rotated, scaled or skewed: the transformed axes come from the
  singular values of the transform). Paths, lines, polylines, polygons and rectangles (rounded too) become
  LWPOLYLINEs, closed where the shape is closed, or a LINE for one straight segment. Bézier curves and arcs are divided
  into straight pieces within 0.01 mm of the curve: every CAD and CAM program reads polylines, while SPLINE support
  varies. Text becomes its glyph outlines.
- Units: SVG user units are CSS pixels, 96 per inch, so 1 px = 25.4 / 96 mm and the DXF is in millimetres
  (`$INSUNITS` 4, metric): a drawing 100 mm wide in the SVG is 100 mm wide in CAD. The y axis is flipped (SVG points
  down, DXF up) with the viewport's bottom-left corner at (0, 0).
- Colours are kept as true colours (the stroke's, else the fill's; black for gradients). Fills, stroke widths,
  clipping, masks, images and filters are not represented; a shape both filled and stroked is written once. An SVG
  with nothing to outline fails with a message.

## HWPX writer

Filee writes OWPML (HWPX) itself, so saving as HWPX needs no Hancom Office and shows no approval dialog.
Readers turn the source into a small document model (`Hwp/Hwpx/HwpxModel.cs`) and `HwpxWriter` writes the package:

- **DOCX** is read directly (`Hwp/Hwpx/Docx/DocxReader*.cs`) so the layout survives:
  - page size, orientation and margins per section; columns, also when they change mid-page;
  - headers and footers (odd/even pages, hidden on the first page) with page numbers and page counts;
  - paragraph formatting (alignment, indents, spacing, line spacing, tab stops, keep with next);
  - character formatting (fonts incl. theme fonts, size, colour, highlight and shading, bold/italic/underline/strike, super/subscript, spacing);
  - lists with Word's numbering formats (1., 가., ①, i., bullets);
  - symbols of Wingdings, Wingdings 2, Wingdings 3, Webdings and Symbol (Insert → Symbol, bullets, text typed in
    those fonts) as the Unicode characters they show: check boxes ☐ ☑ ☒, check marks and crosses, arrows, stars,
    hands, phone and mail signs, Greek letters and math signs (`Hwp/Hwpx/SymbolFonts.cs`, #350; PPTX bullets and
    text too). Codes without a table entry stay as before (an unknown bullet is "●");
  - tables with merged cells, column widths, borders and shading from the table style and cells, repeated header rows;
  - pictures inline and floating, text boxes, rectangles/ellipses/lines with solid or gradient fills, groups;
  - footnotes, endnotes, bookmarks, hyperlinks (web and within the document, e.g. a table of contents);
  - equations (Word's equation editor, Office Math) as 한글 equations, see *Equations* below;
  - Word's document grid ("lines"), which 한글 does not have, as an "at least" line spacing.
- **XLSX, XLS, ODS, CSV and TSV** (`Office/Sheets`, see [Spreadsheets](#spreadsheets)): every visible sheet becomes a section with one table. Cells show what Excel
  shows (number formats via ExcelNumberFormat, dates, percentages, cached formula results), with fonts, fills,
  borders, alignment and merged cells; an XLSX's rows to repeat at the top (Print Titles, #407), else frozen top
  rows, repeat on every page, and rows above the print titles come once before them. The page is A4 with narrow margins,
  landscape when the columns are much wider than portrait, and the table is scaled to the page width like
  Excel's "Fit all columns on one page". CSV is read with its delimiter (comma, semicolon, tab) and encoding
  (UTF-8 / UTF-16 with BOM; else CP949 when it looks Korean or on Korean Windows, as Korean Excel saves it; else the PC's code page). Not converted: charts, pictures, conditional
  formatting, print areas and page breaks.
- **PPTX** (`Hwp/Hwpx/Pptx`): one page per slide, sized like the slide, with every object floating at its place:
  placeholders inherit position and text style from the layout and master, text with bullets and numbering,
  shapes (rectangles, rounded rectangles, ellipses, lines) with solid or gradient fills and outlines, pictures,
  tables with PowerPoint's default table style, groups, master decorations and the slide background. Not
  converted: charts, SmartArt, rotation, effects (shadows, glow), picture cropping, animations, notes and hidden
  slides.
- **TXT** needs no reader (one paragraph per line; UTF-8, UTF-16, CP949 when the bytes look Korean or, on Korean
  Windows, are valid CP949, else the PC's code page: GBK on Chinese Windows, Shift-JIS on Japanese, Windows-1252 on
  Western, as subtitles are read; a `charset=` in the text isn't followed).
- **Markdown** is parsed with Markdig (`MarkdownReader.cs`): headings, emphasis, code, lists (1. / a. / i. with
  start numbers), task lists, quotes, tables with spans, links, images, footnotes and math. No Pandoc needed.
- **PDF** is read with PdfPig (see *PDF reader* below); DOCM / DOTX / DOTM, XLSM / XLTX and PPTM / POTX / POTM / PPSX / PPSM
  are read like DOCX, XLSX and PPTX.
- **HTML** is parsed with AngleSharp (`HtmlReader.cs`, `HtmlCss.cs`): headings, paragraphs, bold / italic /
  underline / strike / sub / sup / code / mark, the basic inline CSS (colour, background, font weight, style and
  size, text-align, text-indent, page breaks) and simple `tag` / `.class` rules of style sheets, nested lists with
  start numbers and types, tables with spans / header rows / borders, pictures (local files and data: URIs; remote
  pictures are skipped), links and anchors, quotes, `pre`, `hr` and figures. Scripts, styles, forms and `nav` are
  skipped. The encoding comes from the BOM, the XML declaration or `<meta charset>`, else UTF-8 or the system
  code page. No Pandoc needed.
- **MHTML** (`.mhtml`, `.mht`) is turned into its standalone page first (see *E-mail* below) and that page read like
  HTML; it refers to nothing but data: URIs, so no file outside the job's scratch folder is looked at.
- **ODT, RTF** are parsed by Pandoc into its JSON AST (`PandocAstReader.cs`, following
  [pypandoc-hwpx](https://github.com/msjang/pypandoc-hwpx)), in Pandoc's `--sandbox`: Pandoc reads nothing but the
  file, so include directives stay unread and pictures the document links to are found by Filee.
- Markdown, HTML and Pandoc keep structure only, so page setup comes from the built-in template (A4).
- Pictures (and HTML style sheets) a Markdown, HTML or Pandoc document links to are read only from the document's
  own folder and its subfolders (`DocumentFiles.cs`, also for e-books, MHTML and translation): `../`, absolute paths
  and `file:` URLs outside are left out like missing pictures. A path or `file:` URL naming another computer
  (`\\host\share`, `file://host/`, `//host/`) is refused by its text alone, so no network connection is made.
- **Limits** (`Hwp/Hwpx/Nesting.cs`, `Infrastructure/BoundedXml.cs`): the XML parts of DOCX, PPTX, XLSX, HWPX and
  ODS packages (and FB2 and OPF files) are read without DTDs, each up to 256 MB unpacked, 1 GB per package, with
  elements nested at most 1,000 levels; larger or deeper files are refused (`error.document_too_large`). Tables in
  table cells, text boxes, notes and links nested more than 32 deep become plain paragraphs of their text, in the
  DOCX and HWPX readers and again in every writer (whatever reader made the model); an equation deeper than 200
  levels becomes its text, notes inside notes are not followed, and PPTX groups are opened without recursion. The
  readers run on a thread with a 16 MB stack. The scan for text rhwp can't draw (`ComplexScripts.cs`) stops at the
  same sizes: it runs before any reader, finds nothing in a file over them, and the reader then refuses that file.

Element order and attribute values follow files saved by 한글 where the schema and 한글 disagree, for example:

- `hp:default` repeats paragraph margins and fixed line spacing doubled (`hp:case` holds the real values);
- page width/height are always those of the portrait sheet, `landscape="NARROWLY"` turns it;
- 한글 keeps a hanging paragraph's first line at `left` and indents the other lines;
- object offsets are unsigned: objects reaching into the margin are anchored to the paper instead;
- layout caches (table row heights, inline tab widths) are estimated, because simpler readers use them as-is.

Every generated file is checked in the tests with three independent readers: rhwp (renders it), Unhwp (reads the
text) and LibreOffice + H2Orestart (opens it), see `tests/Filee.Engines.Tests/DocxToHwpxTests.cs` and
`OfficeTests.cs`.

Not converted: Word charts, SmartArt, free-form shapes, tracked changes and comments.

### Equations

Word equations (`m:oMath`, `m:oMathPara`) become 한글 equation objects (`hp:equation`) with an equation script
(`Hwp/Hwpx/Docx/OmmlReader.cs` reads them into a small math tree, `Hwp/Hwpx/EquationScript.cs` writes the script),
so DOCX → HWPX and HWP keep editable equations and DOCX → PDF draws them with rhwp (#143):

- fractions (`{a} over {b}`, also without bar or written linear `a/b`), sub- and superscripts and scripts before the
  base, square roots and roots with an index, sums, products, unions and integrals with their limits, brackets that
  grow (`LEFT ( … RIGHT )`), matrices (`pmatrix`, `bmatrix`, `dmatrix`), cases, equation arrays (`pile`), function
  names and `lim` with what goes under it, accents (hat, bar, vec, dot, tilde …), over- and underlines;
- Greek letters, operators and arrows as 한글's commands (`omega`, `TIMES`, `LEQ`, `INF`, `rarrow` …), upright text
  (`m:sty="p"`, normal text) in `rm`, bold in `bold`; a display equation alone in its paragraph is centred;
- variables are written letter by letter when they read like a command (`x _{i n}`, not `in` = ∈);
- boxes, phantoms and group characters (braces above or below) keep only their content; other characters are
  written as they are.

The box an equation is stored with (`hp:sz`) is measured like rhwp lays the script out (estimated character
widths, script scale 0.7, fraction and root spacing, from rhwp's `equation/layout.rs`): rhwp stretches an equation to
its stored width, so a wrong box would distort it. 한글 lays the script out again when the equation is edited.
The model's other writers (HTML, EPUB, Markdown, TXT …) write a linear form instead, `(a+b)/(2c)`, `x_i^2`, `√(x)`,
which is also the equation's alternative text in HWPX.

## Spreadsheets

`SpreadsheetConverter` (engine id `spreadsheet`) converts between XLSX, XLS (and XLT templates, read only), XLSB (read only), ODS, CSV, TSV (also
`.tab`) and jamovi OMV (read only) in-process; every format goes through one in-memory workbook (`Office/Sheets/Workbook.cs`) whose cells keep
the text the spreadsheet shows, the value behind it and its Excel number format.

| Format | Read | Written |
|---|---|---|
| XLSX | own reader: values, number formats, fonts, fills, borders, alignment, merges, widths, heights, hidden rows / columns / sheets, frozen rows, print titles (rows) | every sheet, numbers and dates as numbers with their formats, booleans, styles, merges, widths, heights, hidden rows / columns, frozen rows |
| XLS (Excel 97–2003, also Excel 5/95) | ExcelDataReader (MIT): values, number formats, merges, horizontal / vertical alignment; widths, heights and hidden rows / columns from the BIFF records (`XlsLayout.cs`) | no (LibreOffice) |
| XLSB (Excel binary workbook) | ExcelDataReader (MIT): values, number formats, merges, horizontal / vertical alignment and visible sheets (`XlsbReader.cs`) | no |
| ODS | own reader (`content.xml`, `styles.xml`, `settings.xml`): repeated rows / columns (the empty repeats up to the end of the sheet are skipped), spans, every value type, the text Calc shows (`text:p`), data styles as Excel codes, cell styles, widths, heights, hidden rows / columns / sheets, frozen and header rows | every sheet, typed cells (float, percentage, currency, date, time, boolean) with data styles and the shown text, styles, merges, widths, heights, hidden rows / columns, frozen rows |
| CSV / TSV | delimiter (CSV: comma, semicolon or tab; TSV: tab) and encoding (UTF-8 / UTF-16 with BOM, CP949 when it looks Korean or on Korean Windows, else the PC's code page) | UTF-8 with BOM, CRLF, one file per sheet |
| OMV (jamovi, `.omv`, #1818) | own reader (`OmvReader.cs`): single sheet with column names on row 1 and data rows below (`meta` / `META-INF/MANIFEST.MF`, `metadata.json`, `xdata.json`, column-major `data.bin`, `strings.bin`); integer and decimal columns stay real numbers, nominal/ordinal text uses `xdata.json` labels, ID text reads UTF-8 strings from `strings.bin`, missing values stay blank; Filter columns, analyses and results are ignored (every row is kept) | no |

- Number formats: Excel codes and OpenDocument data styles are converted both ways (`OdsNumberStyles.cs`) for
  digits, decimals, grouping, thousands scaling, percent, scientific, currency symbols, literal text, colours,
  positive / negative / zero sections, dates, times and durations. Codes with conditions (`[>100]`), fractions or
  text between digits are written as plain numbers (General).
- Column widths use Excel's unit (a digit of Calibri 11 = 7 px); in ODS a character is 5.25 pt. LibreOffice
  measures with its own fonts, so a width can differ by up to a fifth after LibreOffice opens the file.
- XLS and XLSB cells keep the default font, fill and borders (ExcelDataReader does not expose them); XLS output still
  needs LibreOffice. Password-protected XLS, XLSB and ODS files stop with a clear message.
- Not converted: formulas (their cached results are kept), charts, pictures, comments, conditional formatting,
  data validation, print areas and page breaks.

The XLSX donut also offers **PDF + Edit** (`tool-sheet-studio`). Unlike an ordinary routed XLSX → PDF conversion,
this interactive tool always requires LibreOffice regardless of engine priority: it preserves the original workbook,
makes one disposable copy per selected sheet region, applies that region's print settings, and asks LibreOffice to
render it. PDFsharp combines the resulting PDFs. The live preview follows this exact studio export path and uses
PDFium/PDFtoImage for lazy thumbnails and the selected large page; the ordinary donut's PDF can differ because its
built-in XLSX route reads the workbook into Filee's document model.

## Fonts

Fonts are converted in-process (`Filee.Engines/Fonts`); zlib and Brotli come with .NET. The input format is
recognised by content, so a mislabelled file still converts. FON is the exception: it is chosen by its `.fon`
extension, and the file must then have an NE header with FNT resources.

- **WOFF 1.0**: every table zlib-compressed (stored as-is when that isn't smaller). Lossless both ways.
- **WOFF2**: one Brotli stream at the highest quality with the glyf/loca transform and, where it applies, the hmtx
  transform, so files come out the size of Google's reference encoder's. Reading handles both transforms, the
  overlap bitmap, untransformed tables and the first font of a WOFF2 collection. Like other encoders, Filee drops
  the DSIG signature and sets bit 11 of head.flags. Brotli is slow on big fonts (about 10 s per MB, so about a
  minute for a 4.6 MB CJK font); the job shows progress and can be cancelled.
- **EOT**: written as version 0x00020001 (names and OS/2 fields in the header, no MicroType Express compression, no
  XOR obfuscation, no URL restriction). Uncompressed EOT files are read (XOR-obfuscated ones too); MTX-compressed
  ones fail with a clear message.
- **TTF → OTF** keeps the TrueType outlines: TrueType-flavoured OpenType is valid OpenType and what systems and
  browsers expect; cubic outlines would gain nothing.
- **OTF with CFF outlines → TTF** (and → EOT, because Internet Explorer renders only TrueType outlines in EOT)
  converts the glyphs: Type 2 charstrings with subroutines, flex, seac accents and CID-keyed fonts are drawn, curves
  are approximated with quadratic splines within 1/1000 em (the approach of fontTools' cu2qu) and contours are
  reversed to TrueType's direction. glyf, loca, maxp 1.0 and post (format 2 with the CFF glyph names, format 3 for
  CID fonts) are built; head, hhea, hmtx and, from VORG, vmtx are updated; CFF, VORG and DSIG are dropped; every
  other table (cmap, name, OS/2, GSUB, GPOS, kern, ...) is kept. PostScript hints are not converted: the font gets a
  gasp table (smoothing at every size) and a prep that switches on dropout control instead.
- **FON → TTF, OTF, WOFF, WOFF2, EOT** (input only): Filee reads the monochrome FNT v2/v3 bitmap resources of an NE
  executable and turns each lit pixel into a straight, grid-aligned TrueType outline. The result retains the
  original pixel shape, per-glyph advance, ascent and baseline; there is no smoothing or curve tracing. A FON with a
  single font resource produces `Name.ttf` (or the corresponding OTF/WOFF/WOFF2/EOT extension). Several resources
  produce one file per strike, such as `Name-13px.ttf`, `Name-13px-Bold.ttf`, `Name-13px-2.ttf` and
  `Name-14px.ttf`; the font family names distinguish heights, group different styles at the same height, and number
  only repeated styles at the same height. Existing output files follow the usual Skip, Rename and Overwrite
  policies independently for each strike. Invalid resources fail the whole input before output files are allocated.
  Character mapping uses the Windows single-byte code page indicated by the resource charset, not the computer's
  locale. Undefined bytes (including those that Windows decodes to Private Use code points in the Greek, Hebrew,
  Baltic and Thai code pages), non-round-tripping bytes and Unicode control characters retain their glyphs and
  spacing but receive no text mapping; charset hints cannot recover the meaning of custom glyphs. PE resources, vector or
  externally stored bitmaps, color FNT, standalone `.fnt` files and double-byte or unrecognized charsets are not
  supported. FON cannot be an output format.
- **TTC / OTC → TTF, OTF, WOFF, WOFF2, EOT** (input only): one file for each font of the collection, named after the
  font (`msyh-Microsoft YaHei UI.ttf`), or `Name.ttf` when it holds one. A collection with another extension is
  recognised by its content. Tables the fonts share are written into each file, so together they are larger than the
  collection. Every font is read before the first file is written, so a damaged collection leaves nothing behind.
- Not supported: CFF2 (variable) outlines to TTF or EOT (to WOFF, WOFF2 and OTF they convert), writing font
  collections, and WOFF/WOFF2 extended metadata (dropped).

`tests/Filee.Engines.Tests/FontTests.cs` checks every conversion with small OFL fonts in
`tests/Filee.Engines.Tests/Fonts` (see `OFL.txt` there): round trips keep every table byte for byte, a WOFF2 made
by Google's encoder decodes to the source font, and converted CFF glyphs are compared with the originals in Skia.
`tests/Filee.Engines.Tests/FonTests.cs` builds synthetic FON samples in code (`FonBuilder`) and compares every
rendered glyph with its source bitmap.

## DOCX writer

The counterpart of the HWPX writer: `Hwp/Hwpx/Docx/DocxWriter*.cs` writes WordprocessingML by hand from the same
document model, so every reader in `DocumentReaders` can produce an editable Word file without Word, LibreOffice or
Pandoc. It writes:

- sections with page size, orientation, margins (header and footer distances), columns, page number restarts;
  columns that change mid-page become continuous section breaks, as Word does it;
- headers and footers (odd/even pages, "different first page") with PAGE / NUMPAGES fields; a section without its
  own header gets an empty one, since Word would otherwise repeat the previous section's;
- paragraphs: alignment, indents (first line / hanging), spacing, line spacing (the model's percent of the font
  size is converted back to Word's multiple, the inverse of DocxReader), keep with next / keep lines / widow
  control, tab stops with leaders, page and column breaks;
- runs: Latin and East Asian fonts, size, bold, italic, underline, strike, colour, highlight (Word's named colours)
  or shading, super/subscript, letter spacing;
- headings as Word's built-in "heading 1".."heading 9" styles (outline levels, so the navigation pane and tables of
  contents work), lists as real numbering definitions (1., a., 가., ①, bullets, start numbers, nine levels);
- tables with column widths, horizontal and vertical merges, borders, fills, cell alignment, row heights and
  repeated header rows;
- pictures inline and floating (anchored to page, margin, column or paragraph, with wrapping), text boxes and
  rectangles / rounded rectangles / ellipses / lines as Word 2010 shapes (wps) with solid or gradient fills and
  outlines, hyperlinks (web and to bookmarks), bookmarks, footnotes and endnotes.

Parts, relationships and content types are written per part (pictures and links in headers and notes are related
from their own part), children in schema order. The tests validate every file with the Open XML SDK schema
validator, read it back with DocxReader (DOCX → model → DOCX → model keeps the layout) and convert it with
LibreOffice as an independent reader, see `tests/Filee.Engines.Tests/DocxWriterTests.cs`.

Its edges cost 8, less than Pandoc's and LibreOffice's direct conversions, so Markdown → DOCX, PDF → DOCX, ... use
it. DOCX → DOCX is no edge; the Word variants are the Office Open XML engine's job.

## PDF reader

`Pdf/PdfDocumentReader*.cs` reads PDFs with PdfPig (Apache-2.0) into the document model, for PDF → DOCX, HWPX and
(with `PdfTextConverter`) TXT and Markdown:

- words with their positions, fonts, sizes and colours → lines → paragraphs: a line continues the paragraph above
  when it follows at about one line pitch, unless it starts with a bullet or number, is indented as a first line,
  or the previous line ended although the next word would have fitted; hyphenated line ends are joined, and no
  space is added between Chinese or Japanese lines;
- tab stops: a line split at wide gaps ("1.  RFP Published   08/14/2026") stays one paragraph with tabs and left tab
  stops where its parts start, unless a column gutter lies between them; a gap counts as a tab after a list number,
  when it is wider than 6 em, or when a row right above or below has a tab at the same place (a form's value column);
- line breaks: in a paragraph narrower than its column (an address block), a line that ended although the next
  line's first word would have fitted keeps its line break;
- reading order: gutters between columns are found where no narrow paragraph crosses; paragraphs that span the
  columns (titles, figures, closing text) split the page into bands, read column by column;
- text that needs shaping (`PdfDocumentReader.ComplexText.cs`): an `/ActualText` of marked content replaces the
  glyphs it covers on every page (LibreOffice writes one for each cluster whose glyphs don't map to its characters
  one to one: conjuncts, vowel signs drawn before their consonant, ligatures). On a page with Arabic, Hebrew, Indic,
  Thai, ... text, words are built from the glyphs in content-stream order instead of by position, because marks
  have no width and overlap their letter: a mark joins the letter before it, a vowel sign drawn before its consonant
  (Word's PDFs keep that visual order) joins the consonant after it, and the dotted circles of PDFs made by rhwp
  (mapped to U+0002 or to a vowel sign, wider than any mark) are left out. Right-to-left words are read from the
  right, with numbers and Latin words in them left to right, a line's words likewise; a paragraph of mostly
  right-to-left lines is marked right to left (`HParaFormat.RightToLeft`), its alignment and indents measured from
  the right, and DOCX gets `w:bidi` on it and `w:rtl` on its Arabic or Hebrew runs (HWPX has no right-to-left
  paragraphs). Fonts keep their family names (`ArialUnicodeMS` → Arial Unicode MS, `NirmalaUI` → Nirmala UI,
  `NotoSansGujarati` → Noto Sans Gujarati). Not recovered: a cluster drawn as one glyph whose ToUnicode entry is
  wrong, in a PDF without ActualText (some Word PDFs), and the word spacing of rhwp's broken layouts;
- headings from font sizes (short paragraphs clearly larger than the body text, the largest size is level 1), bold
  and italic from the fonts, colours, links from link annotations, alignment, indents, spacing and line pitch;
- pictures: JPEG streams are kept as they are, others are decoded to PNG, and what PdfPig cannot decode is cut out
  of the rendered page; a picture covering the page behind text (the scan under an OCR layer) is skipped;
- ruled tables (`PdfDocumentReader.Tables.cs`): tables drawn with lines become real tables in their place in the
  reading order. The rules come from the page's vector paths: stroked straight lines and rectangle edges, and thin
  filled rectangles (up to 4 pt, the way Word and many generators draw borders). Rules on one line (within 1.5 pt)
  that overlap or leave a gap of at most 2.5 pt are joined; horizontal and vertical rules that meet or cross form a
  grid, and grid lines closer than 3 pt are one edge. The edges give the columns and rows (the column widths and
  minimum row heights of the result); where a rule covers less than half of the edge between two grid units, the
  units are one merged cell (column and row spans). A table without side or bottom rules still reaches as far as
  most of its rules do. Words go into the cell under their centre and are read like the rest of the page
  (paragraphs, line breaks, alignment within the cell, fonts, sizes, bold / italic, colours); each cell gets the
  borders that are drawn around it (weight, colour, dashed or solid), shading from a filled rectangle under it, and
  a vertical alignment from where its text sits. Only clear tables are rebuilt: at least 2 rows and 2 columns,
  every merged cell a rectangle, no rule through the middle of a word, and text in at least two cells. A box around
  a note, underlines, separators and empty grids (a chart's frame) stay as they were. Not rebuilt: tables without
  rules (aligned by white space only, or with only horizontal rules), nested tables (their text stays in the outer
  cell), rotated pages; a table running over several pages becomes one table per page. PDF → TXT keeps the cell
  text in reading order;
- page size per page and margins shared by the document; what sits at the top or bottom edge only because it is a
  page is left out: running headers and footers that repeat on most pages (digits ignored, so "Page 3" matches
  "Page 4"), running heads that change with the chapter (the same text at the same height on three pages or more,
  no larger than the body text, so a heading that starts several pages stays), bare page numbers ("12", "- 12 -",
  "Page 3 of 10", "第 3 页", roman "iv") and the same picture (a logo) at the same place on most pages;
- a page without text (a scan, a page of drawings, a turned page) becomes the rendered page (PDFium, 150 dpi JPEG)
  as a picture behind the text of an empty page, so nothing is lost; there is no OCR. PDF → TXT includes the
  invisible OCR text layer of scanned PDFs that have one.

Password-protected PDFs fail with a clear message. Not converted: tables without rules (their cells come out as
paragraphs in reading order), other vector drawings on text pages, form fields and annotations other than links.

**PDF → Markdown** is one step (`PdfTextConverter`, a `DirectOnly` edge, so PDF → HTML, EPUB, ... never start going
through a Markdown file): the document is written by `MarkdownWriter` as for e-books, with headings (`#`, not bold
inside), bold / italic and links. Indents are the PDF's layout, not block quotes, and the PDF's information title
(often a file name) gives no front matter. A Markdown file can't hold pictures, so `Text/MarkdownPictures.cs` writes
them into a folder next to it, reserved through the output allocator like any output (`report.md` →
`report_files/img0001.jpg`, `report_files (2)` when that folder is taken), and links them relatively, so editors
show them and the pair can be moved together; JPEGs are the PDF's own, a scanned page is the picture of the page.
The preset option *Leave out pictures* (`DocumentOptions.LeaveOutPictures`, Documents card, shown for Markdown)
writes the text only, read like PDF → TXT (the invisible OCR layer of scans included) and without a folder. The same
option applies to every Markdown writer: e-books (`EbookConverter`), HWP / HWPX (`UnhwpConverter`) and Pandoc (a
Lua filter drops the pictures, figures keep their captions).

## OFD reader

OFD (GB/T 33190-2016) is China's fixed-layout format: fully digitalized e-invoices (数电票), contracts and official
documents. `Ofd/OfdReader*.cs` reads it into the document model with no external engine, so OFD → DOCX and HWPX are
one step, → PDF two (rhwp), and TXT, Markdown, HTML, EPUB follow from there. OFD is read only (`Writable: false`) and
sits on the office donut (settings schema 27 teaches existing donuts `.ofd`).

- **Package** (`Ofd/OfdPackage.cs`): OFD.xml → the first document (Document.xml) → its pages, template pages and
  resource files (PublicRes, DocumentRes, a page's PageRes, and the unnamed `Res.xml` WPS writes next to them).
  Parts are looked up by name inside the ZIP and never written out under their own names; references are resolved
  against the referring part (or the package root for "/…"), "." and ".." applied, and anything that leaves the
  package, a URL or a drive path finds nothing. XML is read without DTDs; a part may unpack to 64 MB, a picture to
  32 MB (larger ones are left out), the whole package to 1 GB; at most 100,000 parts, 10,000 pages, 2,000,000
  drawing objects, page blocks nested 32 deep. DeltaX / DeltaY "g n d" repeats never yield more values than the
  text has characters.
- **Encryption**: a package with an `Encryptions.xml` (GM/T 0099) or encryption entries in OFD.xml is refused with a
  clear message; nothing is decrypted. Parts that are not XML (encrypted or damaged) fail the same way.
- **Text**: TextObjects with their Boundary, CTM (scale, also of the font size), Size in millimetres, TextCode X / Y
  (missing ones continue where the previous code ended) and DeltaX advances; DeltaY alone moving the characters is
  vertical text. A DeltaX list shorter than the text goes on with its last value while the characters are as wide
  (a title with one advance for all its characters); a step back with DeltaX or down with DeltaY inside one TextCode
  starts a new line, kept with a line break (the four lines of a VAT invoice's 密码区 cipher text are one TextCode).
  Fonts from the resource files, with common Chinese names written in English (宋体 → SimSun, 黑体 → SimHei,
  楷体 → KaiTi, 仿宋 → FangSong, 微软雅黑 → Microsoft YaHei, …) so Word and LibreOffice find them on any system; bold
  from `Weight` ≥ 600 or the font, italic, colour from the object (FillColor element or attribute; RGB, grey, CMYK,
  decimal or #hex channels), its DrawParam or the layer's DrawParam (tax invoices colour the template that way),
  following `Relative` chains. Invisible objects (`Visible="false"`) are left out.
- **Templates**: the template pages a page names are read first, so an invoice's labels (发票号码：, 名称：) and its
  values come out together. In template content, single characters stacked in one column (购买方信息, 备注) or a
  pair spread over a line (合　计) become one word, once the page's own text is there: a pair with a value between
  (共 4 页 of a sales list) stays apart.
- **Annotations** (Annots): the text and pictures of each annotation's appearance, placed from its boundary (a stamp
  drawn as a picture, a note). Hidden annotations and their paths (highlights, underlines) are left out.
- **Seals** (`OfdReader.Seals.cs`): an e-invoice's or a contract's seal is stored in its signature
  (`Signs/Sign_n/SignedValue.dat`, GM/T 0031 SES_Signature). The seal picture in it is shown where the signature's
  StampAnnot puts it, floating in front of the text. PNG, JPEG, GIF and BMP are kept; a seal that is a small OFD
  package of its own (the red oval of 全国统一发票监制章 with its characters set round the edge) is drawn with
  SkiaSharp at 12 pixels per mm on a transparent PNG: text per character with its CTM rotation, stroked and filled
  paths (lines, Béziers, arcs) and pictures. The DER is walked with every length checked against what is left,
  nesting and the element count capped; a SignedValue is read up to 4 MB, a seal package unpacks to 16 MB, at most
  64 signatures with 16 stamps each. The signature is not verified: what shows is the picture the file carries.
- **Layout** (`OfdReader.Layout.cs`): fragments on one baseline form a line, in reading order top to bottom and
  left to right; a line that ran to the right edge from at least half the measure continues in the next one
  (justified, first-line indent kept, no space between Chinese lines). Wide gaps (1.5 em) become tabs with left
  tab stops where each part starts, so an invoice's item rows keep their columns; a line under such a row whose
  parts start in its columns and hold no amounts is the wrapped end of its cells and follows after a line break in
  the same paragraph. Centred and right-aligned lines, left indents and vertical distances (space before) follow
  the page; page size per page (a new section when it changes), margins from what is drawn. Line distances are
  exact where the largest text fits ("at least" grows each line to the font's own height in Word and LibreOffice,
  ~1.4 em for KaiTi, and a full 210 × 140 mm invoice ran onto a second page); a one-line paragraph closer to the one
  above than 1.2 sizes gets the distance between them. A block that starts above the end of the one before (the
  invoice number beside the title) is pushed down, and the next gaps take that back, so the frame stays at its
  place. A table gets its distance from the block above through a 1 pt paragraph, and is `Tight` in HWPX: no 5 mm
  under it and no empty line in the paragraph that holds it. The first block's distance from the top margin is an
  empty line of that height (rhwp draws no space before at the top of a page).
- **Ruled tables** (`OfdReader.Tables.cs`): the approach of the PDF reader in millimetres. PathObjects
  (AbbreviatedData M/S/L/Q/B/A/C, with Boundary, CTM, line width and stroke colour from the object or its
  DrawParams) give stroked straight rules and thin filled rectangles; joined rules that meet form grids, and a grid
  of at least 2 × 2 units with rectangular merged cells and text in two cells becomes a table with the page's
  column widths and row heights, borders in the drawn colour and shading. Text goes into the cell of its first
  character (widths without DeltaX are estimated) and is laid out like the page, with exact line spacing so the
  rows keep their heights. The frame of an e-invoice becomes one table: buyer and seller blocks, the item list
  (one cell with tabbed rows: the invoice draws no rules between item columns), totals and remarks. A cell with one
  paragraph about as far from its top as from its bottom is centred; any other keeps its text's distance from the
  top as the cell's top padding (space before a cell's first paragraph is not drawn by every renderer), and only
  lines at about single spacing (1.6 sizes) are one paragraph. So the columns of a sales list (销货清单: rules only
  between the columns, each column one cell with all its rows) keep their rows level, the 小计 at the bottom of 序号
  beside its amount.
- **Pictures**: ImageObjects (MultiMedia of type Image) with the box from their CTM. PNG, JPEG, GIF and BMP are
  kept as they are (the format comes from the bytes, not the name), TIFF and JPEG 2000 are converted to PNG
  (ImageMagick, at most 100 megapixels), anything else (JBIG2) is left out. A picture alone in its band of the page
  becomes a paragraph; one beside or over text (a QR code next to the title, a seal on a table) floats at its place
  on the paper, in front of the text.

Not converted: signature checks (a seal shows whether or not its signature is valid), seal pictures in SVG,
embedded fonts (the font name is kept), composite objects and other vector drawings (the ⊗ before an invoice's
amount in words), attachments, more than the first document of a package, tables without rules (their text stays
in tabbed rows), clipping. Two text blocks side by side without rules share their lines. Renderers place text
differently inside an exact line (Word and LibreOffice at its foot, 한글 and rhwp at its head), so in the rhwp PDF
text sits up to 0.2 sizes higher than on the page. LibreOffice adds cell borders to row heights: the DOCX of a
full 140 mm invoice opened there puts its last line on a second page (rhwp's PDF keeps it on one).

## XPS reader

XPS (`.xps`) and OpenXPS (`.oxps`, ECMA-388) are Windows' print-to-file page formats. `Xps/XpsRenderer*.cs` draws
their pages straight into a PDF with SkiaSharp (`SKDocument.CreatePdf`), with no external engine; PNG, JPG and the
other images come from that PDF through PDFium. Both are read only (`Writable: false`) and open with the office
donut.

Autodesk's DWFx (`.dwfx`, #999) is an XPS package as well: its 2D sheets are XPS FixedPages that the package's
`fixedrepresentation` relationship lists, beside the DWF parts (`DWFDocumentSequence.dwfseq`), which are ignored. So the
same reader draws each sheet as a PDF page. Only those XPS pages are drawn, not 3D models; old binary DWF (`.dwf`)
isn't read.

- **Package** (`Xps/XpsPackage.cs`, read like `Ofd/OfdPackage.cs`): `_rels/.rels` → the FixedDocumentSequence → its
  documents → their pages. Part names are percent-decoded and compared case-insensitively, a part split into
  interleaved pieces is read as one, and references are resolved against the referring part (or the root for "/…");
  anything that leaves the package, a URL or a drive path finds nothing. XML is read without DTDs; a part may unpack
  to 64 MB, a picture or font to 64 MB (larger ones are left out), the whole package to 1 GB, at most 100,000 parts.
- **Pages**: each page keeps its FixedPage size (1/96 inch → points). Canvas, Path and Glyphs elements, with
  RenderTransform, Clip and Opacity; `mc:AlternateContent` takes its Fallback. Resources come from inline and
  external ResourceDictionaries (`{StaticResource key}`).
- **Paths**: the abbreviated geometry syntax and PathGeometry / PathFigure segments (lines, Béziers, arcs), EvenOdd
  or NonZero; strokes with thickness, caps, joins, miter limit and dashes.
- **Brushes**: solid colours (#AARRGGBB, sc#), linear and radial gradients (mapping mode, spread, transform) and
  ImageBrush (Viewbox, Viewport, tiling, transform; PNG, JPEG, TIFF, read at their own DPI).
- **Text**: Glyphs draw their glyph ids and advances (Indices, clusters, right-to-left BidiLevel, style
  simulations) from the embedded font, de-obfuscated with the GUID in its part name (ECMA-388 §9.1.7.3), so the PDF
  keeps the text selectable in the document's own font.
- **Left out**: VisualBrush, opacity masks and JPEG XR pictures. A shape with such a fill is drawn as a thin gray
  outline (an opacity mask is ignored) and the file gets the notice `notice.xps_left_out`.

## Apple Wallet passes (.pkpass)

Apple Wallet passes (#2418) are ZIP packages with `pass.json`, optional pictures, localization folders, the legacy
manifest and signature, and the pass fields. `PkPass/PkPassPackage.cs` reads the ZIP defensively: entries are looked
up by name and never extracted, names that climb out of the package are ignored, at most 4,096 entries are read,
`pass.json` is capped at 4 MB, each picture at 32 MB and the whole package at 128 MB, counted while decompressing
too. `PkPass/PkPassReader.cs` reads the five styles (boardingPass with its transit type, coupon, eventTicket,
storeCard, generic; the newer `posterEventTicket`/`posterGeneric` keys use their legacy layouts) and the header,
primary, secondary, auxiliary and back fields. Colours are `rgb(r,g,b)` or `#rrggbb`; the foreground falls back to
black or white to contrast with the background. Field values are formatted for the computer's regional culture:
date/time styles, relative dates, currency, decimal/percent/scientific/spell-out numbers, and `attributedValue` (or old
HTML in a back field's value) reduced to text and its first link. Non-bearing optional keys (`changeMessage`, `userInfo`
and the like) are ignored.

- **Localization**: the `.lproj` folder matching Filee's language (the UI culture, falling back through its parent
  cultures and to `zh-Hans`/`zh-Hant` for Chinese regions) supplies
  `pass.strings` (UTF-8 or UTF-16, with comments and escapes) and localized image overrides; lookups apply to field
  labels, values, `attributedValue`, `logoText`, `description`, `organizationName` and barcode alt text. Untranslated
  text and missing pictures fall back to the top-level package. Images prefer `@3x`, then `@2x`, then the base name.
- **Drawing**: `PkPass/PkPassCardLayout.cs` measures and places the card at 375 CSS pixels wide with SkiaSharp: the
  background colour and picture, branding row (logo, logo text, thumbnail), the field groups in columns (respecting
  `textAlignment`), strip and footer pictures, and a white barcode box. `PkPassRenderer.cs` writes a vector PDF (plus a
  details page for the back fields or NFC), PNG or the image engines' Magick image. HTML, DOCX, HWPX, TXT and Markdown
  go through the HWPX/DOCX document model (`PkPassDocument.cs`): the card picture, front fields as a table, the back
  fields, every barcode's format/message/alt text and the NFC payload; Markdown puts the card picture beside it in
  `<name>_files`.
- **Barcodes**: QR through QRCoder; PDF417 (`PkPassPdf417.cs`, byte compaction, RS over GF(929), ISO/IEC 15438 Annex A
  pattern table), Aztec (`PkPassAztec.cs`, compact and full-range, GF(2^b) Reed-Solomon) and Code 128, Code 39,
  Codabar, EAN-13 and Interleaved 2 of 5 (`PkPassLinearBarcodes.cs`) are encoded by Filee. The first barcode in the
  pass that fits its format is drawn; when none can be drawn (an unsupported format, a payload too large or a
  character outside the symbology) the card shows the barcode's format and message text in the white box instead,
  and the log names the reason. This is a drawing fallback, not a scannable code.
- **Not checked**: the manifest and PKCS#7 signature are not verified (the pass is read for its content, like any
  other document). A file that is not a ZIP package, has no `pass.json` or names no pass style, or unpacks past the
  limits fails with a clear message. Only the card front is drawn as a picture; the back fields and NFC appear in PDF
  page 2 and the document/text outputs. Relative dates and spell-out numbers use English words ("in 3 days",
  "2 hours ago", "forty-two"). Text on the card is drawn left-to-right without complex-script shaping, so Arabic,
  Hebrew and Indic text may not join on the picture or PDF; the text exports keep it.

## PDF → XLSX

`Pdf/PdfTablesConverter.cs` puts the tables of a PDF into a workbook (#267). The tables are the ruled ones PDF → DOCX
finds (`PdfDocumentReader.Tables.cs`, above): drawn with lines, with their merged cells, column widths and row
heights. Text outside the tables is left out, as the XLSX preset's hint says; tables aligned by white space only are
not found.

- **One sheet per table** ("Table 1", "Table 2" …). A table that goes on at the top of the next page with the same
  columns (widths within 5 %), right after one that ended its page, with no text between them, joins it on one
  sheet; a header row repeated on the new page is left out.
- **Numbers and dates** become real values with a number format that shows them as the PDF did: `1,234.50`
  (`#,##0.00`), `(120)` (negative), `$9.99` / `€1,000.00` / `₩` `£` `¥` `₹` (the symbol in the format), `12.5%`
  (`0.0%`), and dates with the year first, `2026-10-23`, `2026/1/5`, `2026. 10. 23.` (Korean style). Everything else
  stays text: a leading zero (codes, phone numbers), more than 15 digits, a decimal comma (`1.234,50`, which can't be
  told from thousands), day- or month-first dates.
- Every cell gets thin borders (the table was drawn with lines), its shading, vertical alignment and bold when all
  its text is bold; text wraps. Merged areas keep their borders on every covered cell.
- A PDF with no such table, or a scan (no text), fails with `error.pdf_no_tables` instead of writing an empty
  workbook. The same tables can be written as ODS, or as CSV (one file per sheet). These edges are direct only: an image
  made into a PDF has no ruled tables, so no picture reaches a spreadsheet through PDF.

## DOCX / HTML → XLSX

`Office/DocumentTablesConverter.cs` puts the tables of a Word document (DOCX and its DOCM / DOTX / DOTM variants), a web
page (HTML) or a saved web page (MHTML) into a workbook (#1016). The tables are the ones the DOCX and HTML readers give
the HWPX and DOCX writers, with their merged cells (`gridSpan` / `vMerge`, `colspan` / `rowspan`); text outside the
tables is left out. The cells are written as in PDF → XLSX (`Office/Sheets/TableSheets.cs`, shared by both).

- **One sheet per table** ("Table 1", "Table 2" …) in reading order, a table inside a cell too (its text isn't repeated
  in the outer cell). Nothing is joined: a Word table running over a page break is one table already. A table without
  any text, such as a web page's layout table around the real one, gets no sheet.
- **Numbers and dates** become real values by the same rules as PDF → XLSX (above).
- Cells keep their own borders (a Word table style's lines, the HTML grid unless `border="0"`), shading, vertical
  alignment and bold. Column widths come from the Word grid or the HTML `<col>` / first-row widths (shares of an A4
  text width); without either, a column is as wide as its longest line, up to 60 characters. Rows fit their text: a
  Word row height is only a minimum. Leading header rows (Word's "repeat as header row", HTML `<thead>` or rows of
  `<th>`) are frozen.
- A file without tables fails with `error.document_no_tables`. The edges are direct only, like PDF → XLSX: a PDF,
  a picture or an e-book that became a DOCX on the way doesn't reach spreadsheets this way, and a document's tables
  don't go on to JSON or XML. For the same reason DOC (which LibreOffice reads into a DOCX first) isn't an input: the
  XLSX preset's note says to convert it to DOCX first.

## PDF → PPTX

`Pdf/PdfSlidesConverter.cs` turns a PDF into a PowerPoint deck, one slide per page. With **Editable slides** (on by
default in the "PPTX (slides)" preset, #1150) each slide can be edited as one made in PowerPoint; turned off, every
page is rendered (PDFium, as for PDF → images) and becomes one picture on its own slide, which looks exactly like the
PDF.

- **Editable slides**: the page's text becomes text boxes and its pictures pictures of their own, laid over the rest of
  the page (lines, shapes, fills, gradients) as one picture.
  - `Pdf/PdfDocumentReader.Slides.cs` reads words → lines → paragraphs as PDF → DOCX does; each paragraph is one
    text box with the PDF's fonts, sizes, colours, bold / italic, links and line pitch. A one-line paragraph does not
    wrap; longer ones wrap in a box a little wider than the PDF's lines. Text at an angle is read level and turned back.
    Text the PDF hides is left out: the OCR layer of a scan, text under an opaque picture or rectangle painted later,
    text clipped away, and layers that are off.
  - Pictures keep their place, size and angle. A picture PdfPig can't decode is cut out of the page rendered without
    its text.
  - `Pdf/PdfSlidePainting.cs` follows the page's painting in order (paths, clips, shadings, image masks, forms,
    transparency, annotations). A picture stays in the background when something is painted over it (a box or a logo
    on a full-page photo), when it is cropped by a clipping path that isn't a rectangle holding all of it, when it shows
    what is under it (a soft or colour-key mask, transparency in the graphics state), or when a picture that stays, or
    text that stays, is painted over it; the page's other pictures still become pictures of their own. A page with more
    than 200 keeps them all. It also tells which text was painted before a picture and under it, which PdfPig numbers
    its letters by (`Letter.TextSequence`).
  - Text that can't come back as a text box stays in the background, and the rest of the page's text becomes text
    boxes: text filled with a pattern or used as a clip, faint text (a watermark), a font without a Unicode map, and
    glyphs without characters in the page's own content stream. A form is erased once for all the pages that draw it,
    so its text that stays on one page stays on every page.
  - `Pdf/PdfSlideEraser.cs` writes the background: the content streams of the pages, and of the forms they draw, lose
    their text-showing operators and their pictures, except those that stay (each one by the stream it is in and its
    place there); in a stream some of whose text stays, the rest is made invisible instead (`3 Tr`), so what stays
    doesn't move; every other byte stays, so the rest renders exactly as before. Both read the streams with
    `Pdf/PdfContentTokens.cs`.
  - A page is a picture slide when a text operator gives PdfPig no letters, when a form's text has glyphs without
    characters, or when its drawing can't be followed (forms nested too deep). It is rendered from the PDF as it is (a
    form it shares with an editable page has lost its text in the erased PDF). A PDF PDFsharp can't take apart gives
    picture slides only.
  - Presets from before the option (settings schema 140) keep their picture slides, except the built-in ones as they ship.
- **Slide size** is the first page's own size (an A4 portrait PDF gives A4 portrait slides, a PDF exported from a
  16:9 deck gives 16:9 slides), within PowerPoint's limits of 1 to 56 inches a side. Every page, also one of another
  size or orientation (pages turned in the PDF are shown turned), is fitted onto the slide without cropping and
  centred on white.
- **Resolution** is the preset's render DPI, at least 150 and at most 600; a page larger than 25 megapixels at that
  resolution (a poster) is rendered at a lower one. The preset's page range picks the pages.
- **Pictures** are JPEG at the preset's quality (90 by default, as the "PPTX (slides)" preset sets it). Pages are
  rendered on white, as PDF viewers show them, so they have no transparency that would need PNG, and JPEG keeps a
  long deck at a size that is easy to send (an A4 text page at 150 dpi is a few hundred KB).
- **Speaker notes** of picture slides hold the page's text, read like PDF → TXT (reading order, the invisible OCR layer of scans
  included), so it can still be searched and copied. Pages without text get no notes; when PdfPig cannot read a PDF
  that PDFium renders, the deck is written without notes.
- The package (`Pdf/PictureDeckWriter.cs`) is written by hand: presentation, one slide master with a blank layout,
  a theme, the slides with their pictures (and text boxes), a notes master and notes slides, and the document properties. The tests
  validate it with the Open XML SDK and read it back with Filee's own PPTX reader.
- The edge is `DirectOnly`: the route planner uses it only for a PDF converted to PPTX. A Word document or an image is
  never turned into picture slides through PDF, and a picture deck is never a step towards ODP, PPSX or another
  format (a test checks that every other pair of formats keeps its route).

Password-protected PDFs fail with the same message as PDF → DOCX.

## Flattening a PDF

"Flatten PDF" (and any PDF → PDF preset with *Flatten annotations and form fields* set) draws the annotations and form
fields a PDF shows into its pages, so they can't be moved or edited any more. `Pdf/PdfFlattener.cs` does it with PDFium,
which comes with Filee.

- **What is drawn**: stamps, signatures, notes and filled-in fields, as they look on screen. Text stays text. A field with
  only a value (a form filled in by a script, with `/NeedAppearances`) is drawn first, so its text isn't lost.
- **What goes**: hidden notes, popups and links. The page keeps no annotations.
- It runs before the other options of the preset (grayscale, page range, compression). Presets that merge files into one PDF
  don't offer it: PDFs are merged as they are.

## Cleaning up a PDF

"Clean up PDF" (#2091, `PdfOptions.CleanUp`) takes out what a PDF holds that isn't drawn on its pages.
`Pdf/PdfCleanUp.cs` does it with PDFsharp, as the first part of the PDF finishing (`PdfFinishing`), so it runs on every
PDF the preset writes, whichever engine made it, and once on a merged PDF. PDF → PDF with nothing else to do opens the
whole document (as *Remove metadata* does), so the form and bookmarks are still there to be cleaned.

- **What goes**: the document information and every XMP packet (`StripMetadata`), attachments (the `EmbeddedFiles` name
  tree, associated files `/AF`, file attachment notes, portfolios), JavaScript and every action (document, page, field
  and annotation actions, `/AA`), links and comments (every annotation that isn't a form field's widget), form values
  (`/V`, `/RV`, `/DV`, `/I`, XFA), page thumbnails, article threads and the apps' private data (`/PieceInfo`). PDFsharp
  writes the file again whole with only the objects still referred to, so earlier saved versions (incremental updates)
  go too, and its own name is blanked (`PdfScrub`).
- **What stays**: the pages, form fields (empty: check boxes and radio buttons off, text and list fields without the
  drawing of their value and `/NeedAppearances` set) and bookmarks and an opening view that jump to a place in the
  document (`/GoTo`); a bookmark's link out of the document goes.
- **The check** (`PdfCleanUp.Leftover`): the saved copy is read again, every object in it, before it replaces the
  output. One `startxref` only, no document information but the time of the save, no XMP packet but the one PDFsharp
  writes on every save, none of the catalog and page entries above, no annotation but widgets, no action but jumps, no attachment, signature or field value. Anything found refuses
  the file (`error.pdf_clean_leftover`, with what was found), and the job writes nothing.
- **Signed PDFs**: cleaning breaks a signature, so the donut asks first (`AskedSignatures`,
  `clean_up_pdf.signed_warning`); yes sets `PdfOptions.RemoveSignatures` for that conversion only (never saved), no
  leaves the signed files out. Watch folders and the command line can't ask: a signed PDF is refused there
  (`error.pdf_clean_signed`).
- **Locked PDFs**: one locked against changes (an owner password; it opens without one) can only be copied page by page,
  without the lock: it is cleaned and the file says so (`notice.pdf_clean_unlocked`). One that needs a password to open
  fails as other PDF conversions do.
- Not covered: hidden layers (optional content), text drawn off the page or in white, the EXIF data inside a photo on a
  page, and what the pages themselves show; that is the Black box's (#2091).

## Rasterizing a PDF

"Rasterize PDF" (#2417, `PdfOptions.Rasterize`) turns every page into one picture and writes the pictures into a new PDF,
so its text can't be selected or copied. `PdfSharpConverter.RasterizeThenConvertAsync` does it with PDFium and PDFsharp.

- **The page** keeps the size it shows: its crop box, turned by `/Rotate`. Annotations and form fields are drawn in.
- **The picture** is drawn at the preset's DPI (150) and kept lossless, or as a JPEG at quality 90 when that is less than
  half the size, as it is for photos and scans.
- **What goes**: the text layer, form fields, links, comments, attachments and signatures; none of them is copied.
- The preset's other options (page range, splitting, sheets, grayscale, compression) run on the new PDF. A text
  watermark or page numbers are written afterwards, as text.
- **Limits**: 14,400 points and 65,535 pixels a side, 256 megapixels a page, and 1 GB of encoded pictures, which PDFsharp
  holds in memory until it saves. The number of pages isn't limited.
- It isn't copy protection: text recognition (OCR) reads the pictures again.

## PDF compression

"Compress PDF" (and any PDF → PDF preset with *Compress* set, also with a page range or split into files) makes a
PDF smaller while it stays a PDF, for e-mail attachments and upload limits. `Pdf/PdfCompressor.cs` does it with
PDFsharp and Magick.NET; nothing has to be installed.

| Level | Pictures scaled down to | JPEG quality |
|---|---|---|
| Smallest (`Screen`) | 72 dpi | 55 |
| Balanced (`Ebook`, the preset's) | 150 dpi | 65 |
| High quality (`Print`) | 300 dpi | 85 |
| Pages as pictures (`Pages`) | each page drawn at 100 dpi | 55 |

- **Pages as pictures**: draws each page into one JPEG with the code of "Rasterize PDF" (`PdfSharpConverter.DrawPages`),
  at the size the page shows. The text can no longer be selected or searched, and links, bookmarks and form fields
  go; the title, author, subject and keywords stay with "Keep metadata". It is for drawings and brochures whose vector
  curves the other levels can't shrink much. Everything below is about the other levels.

- **Pictures**: `Pdf/PdfPictureUses.cs` follows the content streams of the pages, of the forms they draw and of
  annotation appearances (`q`/`Q`/`cm`/`Do`) to find the largest size each picture is drawn at. A picture drawn at more
  than 1.5 × the level's resolution is scaled down to it (as Ghostscript does); a picture whose drawing can't be
  followed is taken as large as the page holds it, so it is never scaled down too far. Photos are saved as JPEG at the
  level's quality, pictures with up to 256 colours (charts, screenshots, logos) losslessly (Flate with PNG
  prediction). A JPEG that keeps its size is encoded again only when that saves at least 10 %. A picture is replaced
  only when the result is smaller.
- **Which pictures**: 8 bits per component, gray, RGB (also ICC-based and calibrated) and CMYK, stored as JPEG (also
  deflated once more), JPEG 2000, Flate (with or without PNG prediction), RunLength or uncompressed, and 8-bit indexed
  (palette) pictures of those. A CMYK photo becomes a CMYK JPEG with an inverted `/Decode` (Adobe's way), unless it
  has its own `/Decode`. An indexed picture is only changed when it is scaled down; then it is stored in its palette's
  colour space like any other picture. CMYK JPEGs, 1-bit pictures and masks, spot colours, JBIG2, CCITT and pictures
  with a colour-key mask stay as they are.
- **Transparency**: a soft mask is scaled with its picture and kept lossless, so transparent parts stay transparent.
- **Duplicates**: a picture stored more than once with the same data (a logo embedded again on every page) is kept once.
- **Numbers in drawings**: `Pdf/PdfContentRounding.cs` rounds the coordinates of paths (`m`, `l`, `c`, `v`, `y`,
  `re`) in the content of the pages and of the forms they draw to 2 decimals of a point (3 at High quality), with one
  more decimal for each tenfold enlargement by `cm` or a form's `/Matrix`. Every other number (`cm` itself, text
  matrices, font sizes, colours) and inline images are copied byte for byte; forms reached only from annotations or
  patterns stay as they are. A form is replaced only when it gets shorter. Design programs write 4 to 6 decimals,
  which is most of a vector drawing's size: a 26-page brochure went from 12.4 MB to 8.9 MB with no pixel changed at
  200 dpi.
- **Everything else**: every stream is deflated at the highest level when that's smaller; page thumbnails and other
  applications' private data (`PieceInfo`, such as Illustrator's editing data) are removed, as are unused objects.
  When the preset doesn't keep metadata, the XMP metadata of pages and pictures goes too. The document's own XMP is
  written afresh from its document information by PDFsharp, as for every PDF it saves.
- **Unchanged**: text, fonts, vector drawings, links, bookmarks and form fields. The whole file is compressed as it
  is; a page range or single pages are first copied into new PDFs, as without compression (which leaves bookmarks and
  form fields behind), and so is a PDF locked only against changes.
- **Never bigger**: when nothing gets smaller (a PDF of text only, one compressed before), the PDF is written as it was
  and the toast (and `filee convert`) says that it couldn't be made smaller. Password-protected PDFs fail with the same
  message as the other PDF conversions.
- **Ghostscript** (optional, *Also try Ghostscript* in the preset): when it is installed, the PDF is also run through
  `pdfwrite` with `-dPDFSETTINGS=/screen`, `/ebook` or `/printer` (the same 72, 150 and 300 dpi) and
  `-dCompatibilityLevel=1.6`, and the smallest of the two results is kept; when Ghostscript fails, the built-in result
  stands. It is off by default: Ghostscript rewrites the whole file (fonts are subset again, structure and form fields
  may change), so it is the user's choice. It also writes object streams, which PDFsharp can't, and its JPEGs are
  somewhat smaller at the Balanced level.
- **Not done**: object streams (PDFsharp writes none), font subsetting or removal of unused glyphs, converting
  colour to gray, flattening transparency or form fields, recompressing JBIG2/CCITT scans.

## Media tools

Everyday presets, on the back faces of the images, PDF, video and audio donuts where they fit ("Video from images" is
in the preset library only). Video and audio need FFmpeg.

- **Compress image / video / audio** re-encode smaller (quality 75, never above a JPEG's own and PNG at zlib level 9;
  H.264 at the Small quality, at most 1080p; AAC at the Small quality). A copy in the same format that isn't smaller is
  replaced by the source, with the same notice as Compress PDF (`OutputRule.OnlyIfSmaller`); under "Save as ZIP" the
  source goes into the ZIP instead.
- **Extract audio** copies AAC or ALAC into M4A without an encode (`MediaOptions.CopyAudioWhenPossible`); other sound
  is encoded to AAC.
- **Same format as the audio** (Convert to, `--to same-audio`; `BuiltInData.SameAsAudio`, #1490) copies a video's sound
  track as it is, never encoded: the track marked default, else the first, without pictures, subtitles or data. The
  format comes from its codec (`MediaEncoding.CopyTargetFor`): AAC and ALAC → M4A, MP3, FLAC, Opus → OPUS, Vorbis → OGG,
  little-endian PCM → WAV (RF64 over 4 GB), anything else (AC-3, E-AC-3, DTS, TrueHD, …) → MKA.
- **Merge videos** copies the clips with the concat demuxer only when all share the codec setup (ffprobe's extradata
  hash), size, pixel format, frame rate, turn and kind of sound; otherwise every clip is fitted into the first clip's
  frame and encoded, a clip without sound silent for its length. Sound tracks FFmpeg can't decode are skipped: each
  clip gives its first track FFmpeg can decode, and the clips are copied only when that track has the same number in
  every clip. **Merge audio** always decodes and joins the sound
  into one M4A, so no encoder padding or gap is left between files. Both are in `Media/MediaJoining.cs`.
  As a special case, a pair of self-contained `.m4s` files, one with only video and one with only audio, is muxed
  together into one MP4 without re-encoding (in either order). Both codecs and the preset's settings must allow copying.
  Other files without pictures dropped with the videos (#1402) are music: in their order, one after another, cut where
  the videos end (fading out over 1 s when still playing), at 60 % under the videos' own sound or as recorded when they
  have none. The pictures are still copied when they can be; only the sound is encoded. With "Loop music"
  (`MediaOptions.LoopMusic`, chosen in the merge order window) songs shorter than the videos are first decoded into one
  FLAC in the work folder (`MediaJoining.PrepareMusic`, also shared with Cut a clip's A2 music playlist, #1432), which
  then repeats with `-stream_loop -1`.
- **Video from images**: each picture is fitted into 1920 × 1080 as a JPEG, then shown for the preset's seconds with
  crossfades (`xfade`) of 1 s, at most half a picture's time, or cuts. At most `MediaOptions.MaxSlides` (300)
  pictures, not counting downloads that failed; the queue refuses more before any is converted. A filter graph too
  long for a command line goes into a `-/filter_complex` file.
- **Frames to video** (#2033): groups dropped numbered images by folder, filename prefix and extension, sorts each
  sequence numerically, and encodes one video per sequence (MP4 by default; MOV, MKV and WebM supported in the preset
  editor) at the chosen frame rate (`MediaOptions.SequenceFrameRate`, 1–120 fps, default 25) via an FFmpeg `ffconcat`
  manifest without copying native frames. Keeps the first frame's size rounded to even dimensions (scaling and padding
  differently sized frames to match), caps each sequence at `MediaOptions.MaxSequenceFrames` (100,000), refuses
  unnumbered or single-frame drops, and attaches a finished-job notice when frame numbers are missing between the first
  and last frame.
- **Picture + audio to video** (#2562): combines exactly one picture and one audio file (in either order) into one MP4
  video (MOV, MKV and WebM also supported in the preset editor) matching the audio's length and named after the audio
  file. Placed on the front of the mixed donut for new installs; non-PNG pictures are first decoded to upright PNG so
  EXIF orientation is honoured, transparency is composited on black, proportions are kept without cropping (even
  dimensions, capped like still-picture videos and by `MediaOptions.MaxHeight`), audio is stream-copied when the
  container and options allow (AAC, MP3 in MP4) or encoded otherwise, and embedded cover art in the audio file is
  ignored by explicit stream mapping (`0:V:0` and `1:a:<ordinal>`).
- **Remove metadata** keeps the format. Images lose EXIF, XMP, IPTC, comments and the ICC profile, and a JPEG keeps
  its own quality. Video and audio are copied without global and per-stream tags, chapters and data tracks; an MKV's
  attachments (subtitle fonts) stay, with their file name and type. PDFs lose their document information and every
  XMP packet (`PdfSharpConverter.StripMetadata`); PDFsharp writes a new one with its own name and the save date, and
  that name (as producer, creator and in a comment) is blanked in place (`PdfScrub`). Pages, links, bookmarks and form
  fields stay.

## Page range words

Besides numbers (`13-55`, `1-3, 8, 12-`), a page range takes three words, the same in every UI language (the box's
tooltip gives them in the user's language) and in any letter case (#2298):

- `odd`, `even`: alone, the odd or even pages of the document; with a span in the same part (`1-10 odd`), of the span.
- `reverse`: last page first. It turns the whole range (`2-8 reverse`, `odd reverse`, or `reverse` alone for every
  page), in outputs that are one document: PDF → PDF (extract, split into parts) and pages per sheet. Outputs named by
  page (pictures, one file per page), OCR, slides and Ghostscript keep the pages in their order.

Any other word makes the range invalid in the *Choose pages* window and on the command line (`--pages`). A shared
preset whose range has a word needs Filee 2.7.0 in the gallery: an older Filee reads the range as every page.

## Pages per sheet (N-up)

"Pages per sheet" (#737, `pdf-nup` group in the palette, `PdfOptions.PagesPerSheet` 2, 4, 6, 8 or 9;
`Pdf/PdfSheets.cs`, PDFsharp only) puts several pages of a PDF on each sheet of a new PDF.

- Each page goes in as a vector form (`XPdfForm`): text stays text, nothing is rasterised. It is placed by its crop
  box and its `/Rotate`, as a viewer shows it, clipped to the crop box, as large as fits in its cell and centred; a
  page that fits larger turned (a landscape page in a portrait cell) is turned a quarter to the left.
- The sheet: A4, Letter, A3 or the size of the first page; portrait, landscape or (auto) whichever fits the first page
  larger. The long side of the sheet takes more pages (4-up 2 × 2, 6-up 2 × 3, 8-up 2 × 4, 9-up 3 × 3).
- Options: order (across then down, or down then across), margin and gap in mm (cut down when too large for the
  sheet), a thin grey border around each page. The page range applies, in its order (`reverse` too).
- **Booklet** (#2298, `PdfSheetOrder.Booklet`): two pages side by side on a landscape sheet, in the order of a folded
  booklet, the outermost sheet first: last and first page on its front, second and last but one on its back. Blank
  pages fill up to a multiple of 4. Pages per sheet and the orientation are fixed (2, landscape). Print on both sides,
  flipped on the short edge. The fold is on the left of the front page; right-to-left booklets are not made.
- Only the page content comes along (as in any N-up): the values of filled form fields, link and comment
  annotations and bookmarks of the source are not on the sheets.

## Fronts and backs from a one-sided scanner

A switch of a merging preset (#2298, `PdfOptions.InterleaveBacks`; `PdfSharpConverter.Merge`): the first file has the
fronts, the second the backs of the turned-over stack, so its last page belongs to the first sheet. The pages take
turns. `JobQueue` refuses anything but two files, and the merger two files with different page counts, telling both
counts. Source bookmarks, blank pages between files and the page labels of the two scans are left out.

## PDF watermark, page numbers, header, footer and password

A preset that writes PDF can finish every PDF it makes (`PdfOptions.Watermark`, `PageNumbers`, `Password`;
`Pdf/PdfFinishing.cs`, PDFsharp only). `JobQueue` runs it (`IPdfFinisher`) on each PDF a file became, whichever engine
wrote it (PDFsharp, rhwp, LibreOffice, Ghostscript …), and once on a merged PDF, so its pages are numbered through.

- **Watermark**: the text in light grey (22 % opacity), bold, along the page's diagonal over the content, at 70 % of
  the diagonal and at most a quarter of the short side high.
- **Page numbers**: "3 / 10", 9 pt dark grey, centred 10 mm above the bottom edge.
- **Header and footer** (#2298, `HeaderLeft` … `FooterRight`): up to 100 characters each at the left, centre and right,
  drawn like the page number, 10 mm from the edges. `{page}`, `{pages}`, `{date}` (today, yyyy-MM-dd) and `{file}`
  (the source's name without its extension; a merged PDF's own name) are filled in. A text too wide for its part of the
  line (all, half or a third of it) is made smaller. Page numbers follow a footer in the centre on the same line.
- All go on the page as it is shown: centred in its crop box (the media box when it has none), the right way up
  for its `/Rotate`. The page is drawn on unturned and its `/Rotate` put back.
- Text is drawn as glyph outlines (`Vector/GlyphOutlines.cs`, HarfBuzz shaping, shared with SVG text in PDFs). Any
  script works with a font the PC has for it (Skia's font fallback, else Arial or the default face), and no font is
  embedded, so the PDF grows by a few kilobytes. The text can't be selected or searched.
- **Password**: opens the PDF (user and owner password are the same), AES-256 (`SetEncryptionToV5`). It is saved with
  the preset in the settings file, but left out of a preset export and of the copy history keeps to convert failed
  files again: a retry takes it from the preset again, and fails (`error.pdf_password_gone`) when the preset no
  longer has one. The editor takes at most 127 UTF-8 bytes, all that AES-256 readers use, and turns the box off while
  PDF/A is ticked, since PDF/A forbids encryption.

## PDF/A

A preset with *PDF/A (archival)* ticked (`DocumentOptions.PdfA`; the built-in "PDF/A" preset, #1367) makes every PDF
it writes a PDF/A-2b, PDF → PDF too. `JobQueue` runs `IPdfArchiver` (Ghostscript) after the finishing, on each PDF a
file became and once on a merged PDF, so the box means the same whichever engine wrote the PDF.

- **Already PDF/A**: LibreOffice (`SelectPdfVersion` 2) and SVG → PDF (Skia) write PDF/A themselves. A PDF whose
  catalog XMP has `pdfaid:part` is kept as it is, unless a watermark or page numbers were added since: then it is
  rewritten like any other.
- **Ghostscript** (`GhostscriptConverter.ConvertToPdfAAsync`): `pdfwrite` with `-dPDFA=2 -dPDFACompatibilityPolicy=1
  -sColorConversionStrategy=RGB`, after a small PostScript prelude (as Ghostscript's `PDFA_def.ps`) that adds the sRGB
  output intent; the profile is Magick.NET's sRGB, written into the prelude as a hex string so safe mode needn't read
  a file. Colours become RGB, fonts are embedded, what PDF/A forbids is left out (policy 1), and a tagged PDF loses its
  tags (part B doesn't need them).
- **Annotations** (`PdfPrintableAnnotations`): Ghostscript reads a copy in which visible annotations print, since PDF/A
  keeps only printing ones. PDF/A also wants an appearance stream on every annotation but links, popups and zero-size
  ones, which Ghostscript doesn't make (#1566): when a printing annotation has none, the prelude ends with
  `/PreserveAnnotTypes` set to Ghostscript's default types without that annotation's type, so annotations of that type
  are drawn into the page with their look and the rest (links included) stay annotations. This goes by type: a
  highlight with an appearance next to one without is drawn into the page too.
- **Without Ghostscript**: a preset whose files are all PDFs is greyed out with the usual engine reason. Other files
  are converted and the PDF is left as it is, with `notice.pdfa_needs_ghostscript` in the result, unless LibreOffice
  made it PDF/A.

## Slides → Markdown (reveal.js)

The slides engine (`Office/Slides/SlidesMarkdownConverter.cs`, id `slides-md`, #1702) writes a PowerPoint file (PPTX,
PPTM, POTX, POTM, PPSX, PPSM; PPT and ODP through LibreOffice first) as Markdown that [reveal.js](https://revealjs.com/markdown/)
shows as a deck and any editor reads as a document. Before it, PPTX → Markdown went through HWPX and Unhwp, which
placed the slides' objects on pages and lost the slides, titles and lists.

- One section per visible slide, `---` between them. A slide with nothing to show (blank, or a chart only) stays an
  empty section, so the slide count matches (an empty first slide gets `<!-- slide 1 -->` so the file never starts with
  `---`).
- The title placeholder leads the slide: `#` on a title slide (`ctrTitle`), `##` otherwise.
- Text in the slide's order: body and content placeholders are bullet lists unless a paragraph has no bullet
  (`buNone`); text boxes are paragraphs unless a paragraph has one. Levels become indented items, automatic numbering
  becomes `1.`, `2.`; runs keep bold, italic and web/mail links. Text that would read as Markdown, a slide break
  (`---`) or a `Note:` marker is escaped.
- Tables become pipe tables (the first row as header, a cell's paragraphs joined by `<br>`, merged cells keeping
  columns aligned).
- Pictures go into `<name>_files` next to the file (one file per picture part, even when reused across slides), like the
  other Markdown outputs; **Leave out pictures** leaves them out.
- The speaker notes follow a `Note:` line, which reveal.js shows in its speaker view.
- Right-to-left and other scripts are written as they are; Markdown has no direction of its own.

Not converted: charts, SmartArt, equations, animations, hidden slides, and footer / date / slide-number placeholders.

## Office Open XML variants

`Office/OoxmlConverter.cs` converts between the variants of a family (Word, Excel, PowerPoint) by copying the
package with the main part's content type rewritten. Going to a macro-free type also removes the VBA project, its
signatures and data, Word's key map customisations and Excel 4.0 macro sheets (with their sheet entries), and every
relationship and content type entry pointing to them. The built-in readers take the variants directly (DOCM → HWPX,
XLSM → CSV, PPSX → DOCX ...).

## E-mail

`Email/EmlConverter.cs` reads .eml files with MimeKitLite (MIT), which decodes quoted-printable and base64, encoded
headers (RFC 2047 / 2231) and charsets including EUC-KR / CP949 and ISO-2022-KR; raw 8-bit header text that is not
UTF-8 is read as CP949, as older Korean mail programs wrote it.

Outlook .msg files are read with MsgReader (MIT, `Email/OutlookMessage.cs`) and rebuilt as a MIME message with
MimeKit: sender, To / Cc / Bcc, subject, sent date, Message-ID, the text and HTML bodies (MsgReader takes the HTML out
of RTF-only messages), attachments, pictures the HTML shows (`cid:`, kept with the body) and attached Outlook items
(as attached .eml messages). That message then goes the EML way below, so MSG → HTML / TXT / ZIP are direct edges
(cost 10; through EML would be 20 and parse twice) and **MSG → EML** writes the rebuilt message. Attachments that only
link to a file elsewhere (`ATTACH_BY_REFERENCE`) are not followed. MsgReader brings OpenMcdf (MPL-2.0, the compound
file reader), RtfPipe (MIT) and UTF.Unknown (MPL-1.1, charset detection for old ANSI messages).

- **EML → HTML**: a standalone page with From / To / Cc / Date / Subject / Attachments and the HTML body (its style
  sheets kept, scripts removed) or the text body; pictures sent inline (`cid:`) become data URIs.
- **EML → TXT**: the same headers and the text body (or the HTML body as text).
- **EML → ZIP**: the attachments (attached messages as .eml) with safe, unique file names.
- **Outlook PST → ZIP / folder** (`Email/PstFile.cs`, #1056, read only): Filee reads Unicode (64-bit) and ANSI (32-bit)
  `.pst` mailbox files directly (NONE, PERMUTE and CYCLIC block encodings) and exports each message as an `.eml` file
  (`<n> - <subject>.eml`) inside its PST folder hierarchy, sharing the same MAPI → MIME builder as MSG. Password-protected
  `.pst` files, `.ost` offline caches and unsupported encryption methods are refused with a clear reason.

### MHTML web archives

A web page saved as "Webpage, Single File" (`.mhtml` from Chrome and Edge, `.mht` from Word and Internet Explorer)
is a MIME message like an e-mail: the page and its pictures, style sheets and frames as parts of a
multipart/related body (RFC 2557). `Email/MhtmlArchive.cs` reads it with the same MimeKit parser and writes the page
as **one HTML file** (`MHTML → HTML`, engine `email`); the HWPX and DOCX writers read archives directly through the
same code (`DocumentReaders`), so MHTML → DOCX / HWPX is one step and → PDF two (rhwp), and TXT, Markdown, EPUB and
the other HTML targets go on from the page.

- **The page** is the root of multipart/related (its `start` parameter, else the first part), else the first
  text/html part. Its charset parameter decodes it; without one (Chrome writes none) or with a wrong "us-ascii" over
  8-bit text, the BOM, `<meta charset>` or UTF-8 decide, as for HTML files. Quoted-printable and base64 are undone
  by MimeKit.
- **References** are matched against the parts' Content-Location, as written or resolved against the page's own
  location or its `<base href>` (Chrome: `https://…`; Word: `file:///C:/…/page_files/image001.png` named relatively
  from the page), and `cid:` against Content-ID (Chrome names its style sheets `cid:css-…@mhtml.blink`). These are
  compared as text only: nothing is downloaded, and no Content-Location is ever opened or written as a file.
- **Pictures** of the archive (`img src`, `srcset`, `<picture>` sources, the `background` attribute and CSS `url()`)
  become data URIs; raster only (PNG, JPEG, GIF, WebP, BMP, AVIF, also when saved as application/octet-stream), not
  SVG. Linked style sheets the archive holds are inlined as `<style>` (with their `@import`s, four levels deep);
  `url()`s that point elsewhere (web fonts, remote backgrounds) become `none`, and `<` in CSS is escaped so a style
  sheet cannot end its element.
- **Safety**: the result goes through the e-mail sanitizer (`EmlConverter.SafeHtml`): scripts, frames, forms,
  `<link>`, `<base>`, `<meta>`, inline SVG / MathML, event handlers and `javascript:` links are removed, the
  `Content-Security-Policy` meta allows only inline styles and data: pictures. Links stay when they are http(s) or
  mailto (made absolute against the page), anchors into the page itself become `#id`.
- **Limits**: archives over 256 MB are refused; a picture over 32 MB (decoded) is left out, as is any picture once
  the page's data URIs reach 192 MB (a picture used many times counts each time); 8 MB of style sheet text per page.

Tests (`tests/Filee.Engines.Tests/MhtmlTests.cs`) write archives in code: a Chrome-style one (quoted-printable page
with the charset only in its meta tag, a `cid:` style sheet, pictures by absolute and relative URL and from CSS, one
saved as octet-stream, and scripts, frames, remote pictures, fonts and style sheets that must go), a Word `.mht`
(windows-1252, `file:///C:/` locations, VML fallbacks), a `cid:`-only page in EUC-KR, a picture on disk named by a
`file:` URI that must not be read, and the routes to HTML, TXT, DOCX, HWPX and PDF.

## Signed files (.p7m)

A `.p7m` (#1010) is a CMS / PKCS #7 SignedData envelope (RFC 5652; CAdES as Italian e-invoices and signed PDFs are
made): the signed file with its signature around it. `Signed/P7mConverter.cs` takes the file out with .NET's
`SignedCms` (System.Security.Cryptography.Pkcs): DER or BER, or the same saved as Base64 or PEM text. An envelope
signed again is opened again, up to 8 deep. Envelopes over 512 MB are refused.

- **The signature is not checked**, and nothing in it is trusted: no certificate chain, no revocation list, no
  time-stamp server, no network. The result is the plain file without the proof the signature gives; the `.p7m` is
  left as it was.
- **The format inside** comes from the envelope's name (`invoice.xml.p7m` → XML), else from the first bytes: PDF and
  pictures (as for files from a browser), XML, HTML, RTF, a MIME message (a signed e-mail, `smime.p7m`), ZIP and the
  Word, Excel, PowerPoint, OpenDocument and EPUB files in one, plain UTF-8 text. Anything else is refused
  (`error.p7m_unknown_content`).
- **The route** goes on from that format. The converter is an `IEnvelopeOpener`: `JobQueue` asks it for the format
  inside before planning, and `RoutePlanner.PlanThrough` puts the step to it first (P7M → PDF → PNG); "same format",
  OCR and the other options apply to the file inside. The converter has an edge from P7M to every format, so the donut
  offers what any file inside could become, and a file inside that can't become the target fails with its own
  format's "no route" (`xml → mp4`).
- **Names**: outputs are named after the file inside (`FormatRegistry.NameWithoutExtension`: `invoice.pdf.p7m` →
  `invoice.pdf`, `invoice.png`).
- **Refused**: a detached signature (`error.p7m_detached`: the signed file is kept elsewhere), an encrypted S/MIME
  envelope (`error.p7m_encrypted`: EnvelopedData, only the recipient's key opens it) and anything that isn't a
  SignedData (`error.p7m_unreadable`).

## Word backup copies (.wbk)

A `.wbk` (#1840) is the backup copy Microsoft Word keeps when "Always create backup copy" is enabled: either an
ordinary DOCX (a ZIP containing `word/document.xml`) or, when the original was a `.doc`, an OLE compound file
(`D0 CF 11 E0 A1 B1 1A E1`) holding a Word 97–2003 document. `Office/WordBackupConverter.cs` (engine id `word-backup`)
implements `IEnvelopeOpener` with edges `wbk → docx` and `wbk → doc`:

- **Format detection**: reads the first 8 bytes. `PK\x03\x04` with `word/document.xml` in the ZIP resolves to `docx`;
  the OLE signature resolves to `doc`. Anything else (including empty files or non-Word ZIPs) is refused with
  `error.wbk_not_word`.
- **The route**: `JobQueue` asks `InnerFormat` before planning and `RoutePlanner.PlanThrough` prepends the copy step
  (`wbk → docx` or `wbk → doc`, written unchanged via a temp file and move) to the normal `docx` or `doc` route. DOCX
  backups work out of the box through all built-in and optional DOCX engines; DOC backups convert through LibreOffice
  (and report the missing `doc` route when LibreOffice is not installed).
- **Names**: `.wbk` is not in `FormatRegistry.Envelopes`, so `Backup of Report.wbk` becomes `Backup of Report.docx` (or
  `.pdf`, etc.).

## Generic backup copies (.bak)

A `.bak` (#1085) is a backup copy whose real extension was replaced or suffixed with `.bak` (`report.pdf.bak`,
`photo.bak`). `Formats/BackupConverter.cs` (engine id `backup`) implements `IEnvelopeOpener` with an edge from `bak` to
every format it can recognise from the file's contents:

- **Format detection**: reads at most 4 KB from the start of the file (and, only for ZIP and OLE containers, a bounded
  look inside):
  - `%PDF-` → `pdf`; PNG, JPEG, GIF87a/89a, BMP (plausible `BITMAPFILEHEADER` / DIB header), TIFF (`II*\0`, `MM\0*`;
    `raw` when the inner extension names a TIFF-based camera RAW such as `photo.cr2.bak`, `IMG.NEF.bak` or
    `photo.dng.bak`, else `tiff`), RIFF subtypes (`WEBP`, `WAVE`, `AVI `) → `webp`, `wav`, `avi`; `{\rtf` → `rtf`;
    `fLaC` → `flac`; `OggS` → `ogg`; ID3v2 or raw MPEG Layer III frame sync → `mp3`; ISO BMFF `ftyp` boxes (`qt  ` →
    `mov`, `M4A ` → `m4a`, AVIF brands → `avif`, HEIC brands → `heic`, Canon CR3 (`crx `) → `raw` when the inner
    extension is `cr3`, else refused, other valid `ftyp` → `mp4`); EBML (`1A 45 DF A3`, `webm` DocType → `webm`, else
    `mkv`); 7z, RAR 4/5 and gzip (`1F 8B 08`) → `7z`, `rar`, `gz`; `AC10` and two digits → `dwg` (AutoCAD's `.bak` is a
    copy of the previous DWG). Content always wins when an inner extension disagrees with the header bytes.
  - ZIP (`PK\x03\x04`, capped at 10 000 entries, else plain `zip`): `mimetype` entry for OpenDocument (`odt`, `ods`,
    `odp`) and EPUB (`epub`), or `word/document.xml` / `xl/workbook.xml` / `xl/workbook.bin` /
    `ppt/presentation.xml` (`docx`, `xlsx`, `xlsb`, `pptx`), otherwise `zip`.
  - OLE (`D0 CF 11 E0 A1 B1 1A E1`, read with `Archives/CompoundFile.cs`): root stream `WordDocument` → `doc`,
    `Workbook` / `Book` → `xls`, `PowerPoint Document` → `ppt`; other OLE containers (`.msg`, encrypted Office) are
    refused.
  - Anything else (SQL Server `TAPE` backups, plain text, truncated or unknown files) is refused with
    `error.bak_unknown_format`.
- **The route**: `JobQueue` asks `InnerFormat` before planning and `RoutePlanner.PlanThrough` prepends the copy step
  (`bak → <detected>`, written unchanged via a temp file and move) to the normal route for that format.
- **Names**: `.bak` is in `FormatRegistry.Envelopes`, so `report.pdf.bak` becomes `report.pdf` (or `report.png`), and
  `photo.bak` becomes `photo.png` (or `photo.jpg`).
- **Watch folders** leave `.bak` files alone, as they do other backups: converting one would put the previous version
  under the same output name. A rule converts them when one of its name patterns names `bak` (`*.bak`).

## Local HLS playlists (.m3u8)

An `.m3u8` (#689) is an HTTP Live Streaming playlist listing small media segments (usually `.ts` or fragmented MP4
segments). Filee works fully offline and never downloads from the internet, so only local, unencrypted playlists whose
segments sit inside the playlist's folder are supported. `Media/HlsPlaylistConverter.cs` (engine id `hls`) implements
`IEnvelopeOpener` with edges `m3u8 → ts` and `m3u8 → mp4`:

- **Format detection and byte-joining**: a playlist without `#EXT-X-MAP` resolves to `ts` (verifying the first segment
  starts with the `0x47` MPEG-TS sync byte, after any optional ID3v2 header); a playlist with `#EXT-X-MAP:URI=…`
  resolves to `mp4` (verifying the init segment and first media fragment start with a valid ISO BMFF box header). The
  segments are concatenated in playlist order via a temporary file beside the output and moved into place when complete:
  TS packets and init-segment + fMP4 fragments are both valid when concatenated as bytes (RFC 8216), so this step needs
  no FFmpeg. `JobQueue` then plans the remaining route (`ts`/`mp4` → MP4, MKV, MP3, …) through FFmpeg.
- **Safety and refusals**: playlists over 8 MB or 100,000 segments (`error.m3u8_too_large`), master playlists with
  `#EXT-X-STREAM-INF` (`error.m3u8_master_playlist`), any URI with a scheme such as `http:`, `https:`, `ftp:` or
  `data:` (`error.m3u8_online`), encrypted playlists with `#EXT-X-KEY` other than `METHOD=NONE` (`error.m3u8_encrypted`),
  `#EXT-X-BYTERANGE` (`error.m3u8_unsupported`), rooted / UNC / drive paths or `..` climbing out of the playlist's
  folder (`error.m3u8_path_outside`), missing segments (`error.m3u8_missing_segment`), empty playlists
  (`error.m3u8_empty`) and mismatched segment bytes (`error.m3u8_bad_segment`) are all refused before anything is
  written, and so are segments that together need more than the free disk space (`error.m3u8_not_enough_space`). A
  query after a segment's name (`seg1.ts?token=…`) is ignored.
- **FFmpeg never gets the playlist**: `MediaInput.For` refuses `.m3u8`, so the Cut a clip window, size estimates and
  anything else that opens a video can't reach FFmpeg's own HLS reader, which has none of these checks; no thumbnail is
  made of a playlist either. "Same format as the audio" reads the first segment.
- **Size limit**: "at most N % of the original" is of the joined segments, not of the playlist file.
- **Names**: `.m3u8` is not in `FormatRegistry.Envelopes`, so `index.m3u8` becomes `index.mp4` (or `.ts`, `.mkv`, etc.).

## Data (JSON, YAML, TOML, XML, CSV, vCard, iCalendar, property lists)

`Data/DataConverter.cs` (engine id `data`) reads every format into one tree (`Data/DataTree.cs`: objects with their
keys in file order, arrays, text, true / false, integers of any size, floats, TOML dates and null) and writes it
again, so structure and types carry over as far as the target can hold them. Output is UTF-8 without BOM with LF
line ends, indented by two spaces (CSV: like the spreadsheet engine, UTF-8 with BOM and CRLF for Excel). There are no
options: the output is always pretty-printed.

| Format | Library | Read | Written / lost |
|---|---|---|---|
| JSON (`.json`) | System.Text.Json | comments and trailing commas allowed (JSONC) | non-ASCII text as it is; NaN / infinities as text ("NaN") |
| HAR (`.har`, read only, #328) | System.Text.Json (`Data/HarData.cs`) | the HTTP Archive a browser's developer tools save: as JSON for JSON, YAML, TOML, XML and JSON Lines; as a table for CSV (and spreadsheets, Markdown, PDF through it), one row per request of `log.entries`: started, method, URL, status, time (ms), size (bytes), type. Pages, timings and headers stay in the JSON. A file without `log.entries` fails as no HAR | — (not written) |
| Property list (`.plist`, read only, #1256) | Filee (`Data/PlistData.cs`) | both kinds. XML plists are read by what their elements say (`dict`, `array`, `string`, `integer`, `real`, `true` / `false`, `date`, `data`); the DOCTYPE naming Apple's DTD is ignored and never fetched. A `<date>` must have the shape Apple writes (`2020-05-17T10:00:00Z`) or one of its shortened forms that plistlib reads (`2020Z`, `2020-05Z`, …), which is written out in full; anything else is refused, so a date can't carry other text into a TOML file. An `<integer>` is decimal or hexadecimal (`0x10`) within Apple's 128 bits. Old-style OpenStep / NeXTSTEP text plists (`{ a = b; }`) aren't read: they are refused as neither binary nor XML. Binary ones (`bplist00`) are read by the layout in Apple's CFBinaryPList: integers of 1 to 16 bytes, floats, dates (seconds from 2001-01-01 UTC, converted), data, ASCII / UTF-16 / UTF-8 text, arrays, sets, dictionaries, UIDs. Values: dict → object (keys in file order), array and set → array, integers of any size exact, NaN and the infinities as in XML plists, a date → a date (a TOML date in TOML, text in the others), data → Base64 text, a UID → `{"CF$UID": n}` as `plutil` writes it; NSKeyedArchiver files come out as their raw `$objects` table. Every offset, length and reference of a binary plist is checked; a value that contains itself, a nesting deeper than 256 levels (also through a value shared by several others) and a file whose shared values would expand to more than 5 million values (a binary plist stores equal values once, so a few hundred bytes could otherwise name billions) are refused with a message, as are a dictionary key that isn't text, a version other than `bplist00` and a file cut short. Converts to JSON, JSON Lines, YAML, TOML, XML and CSV (a list of dictionaries) like any data file, and to **TXT**: the indented `key: value` listing of YAML, UTF-8 with a BOM | — (not written); null exists in binary plists only (TOML leaves it out, as always) |
| Access database (`.mdb`, Jet 4, read only, #1467) | Filee (`Data/JetDatabase.cs`) | Microsoft Access 2000–2003 (Jet 4, 4096-byte pages) read directly in managed code: validates page 0, unscrambles the 128-byte header block (RC4) to refuse encoded or password-protected databases, lists local user tables from `MSysObjects` (skipping system, hidden, linked tables, queries, forms and reports), follows table-definition page chains, inline (type 0) and reference (type 1) usage maps, data pages, single-hop overflow rows and inline / single-page / chained LVAL values. Streams one indented JSON object keyed by table name with an array of row objects per table into a sibling temporary file before moving it into place. Numbers stay JSON numbers (Money and Numeric/Decimal without float rounding), dates become ISO strings (`yyyy-MM-dd` or `yyyy-MM-ddTHH:mm:ss`), GUIDs `{…}`, Text/Memo decode UCS-2 and Jet 4 compressed Unicode, Binary/OLE become Base64 (values over 1 MB become `null`), SQL NULL and unknown types become `null`. Jet 3 (Access 97), ACE, encoded/password-protected and damaged databases are refused | — (not written); YAML / XML / TOML / JSONL follow through JSON |
| Sogou dictionary (`.scel`, read only, #2211) | Filee (`Data/SogouScel.cs`) | the cell dictionaries (细胞词库) of the Sogou Pinyin input method, read by their layout (little-endian, text UTF-16LE): the two header variants (word table at 0x2628, or at 0x26C4 when the fifth byte of the file is `E`), the pinyin table, and the groups of words that share one reading, each with the weight in its extra block. The word count in the header isn't trusted, a trailing `DELTBL` section (words to hide) is not read, and a cut-off group header at the end of the file is ignored. Every length is checked against the bytes left, so a pinyin index the table lacks, a table that gives an index twice, a word or block that runs past the end of the file or a group cut short is refused as damaged (`error.scel_invalid`), as is anything without the magic; more than 10 million words, or more than 256 million characters of text, are refused as too large. A control character in a word becomes a space, and a word of nothing else is dropped. Converts to **TXT** (one word per line, in file order) and to **YAML**, a Rime dictionary: a header (`name:`, `version: "1.0"`, `sort: by_weight`) and a `# no comment` line, so that a word starting with `#` isn't taken for a comment, then one line per word: the word, its pinyin with spaces between the syllables and its weight, separated by tabs. Both are written to a temporary file beside the output and moved into place, so a failure never destroys an existing file; both are direct steps only, so a dictionary doesn't go on from them to other formats. The Rime `name:` is the output file name's letters, digits and underscores (`sogou` if it has none); Rime wants the file named `<name>.dict.yaml`, so rename `words.yaml` to `words.dict.yaml` before deploying it | — (not written) |
| SnapGene DNA (`.dna`, read only, #2259) | Filee (`Data/SnapGeneDna.cs`) | SnapGene binary packet streams: requires the leading `0x09` cookie packet starting with ASCII `SnapGene` and file type `1` (DNA), reads DNA sequence and linear/circular topology from packet `0x00`, feature annotations and qualifiers (stripping HTML tags from text values) from UTF-8 XML packet `0x0A` with `BoundedXml` (`DtdProcessing.Prohibit`), and an optional `<Description>` from notes packet `0x06`; primers (`0x05`) and all other packets are skipped. Every packet length and total size is checked before allocation (100 M bases, 64 MB features XML, 100,000 features, 1,000 segments per feature, 64 KB qualifier values, 256 MB total; larger inputs refuse with `error.document_too_large`). Non-SnapGene files, truncated packets and malformed features XML refuse with `error.dna_invalid`. Out-of-range feature segments are clamped to the sequence or dropped. Converts directly (`DirectOnly`) to **FASTA** (`>name`, 60 bases per line) and **GenBank** (`.gb`, output only: standard `LOCUS`, `FEATURES` with `join()` / `complement()` and 79-column wrapped qualifiers, and `ORIGIN` in lowercase 10-base blocks). Both write to a sibling temporary file and move into place | — (`.dna` not written; `.gb` is output only) |
| JSON Lines (`.jsonl`, `.ndjson`) | System.Text.Json | one value per line, blank lines skipped, read as an array | one compact line per record (the array, or the array inside wrappers, see CSV) |
| YAML (`.yaml`, `.yml`) | YamlDotNet (MIT) | YAML 1.2 core schema: unquoted `true`, `null` / `~`, numbers (`0x`, `0o`, `.inf`, `.nan`) are typed, the rest and anything quoted is text (`yes` / `no` stay text); explicit `!!str` / `!!int` … tags; anchors and aliases resolved (copied), merge keys (`<<`) applied; several documents (`---`) become an array; comments dropped; alias "bombs" (more than 5 million values) and nesting deeper than 256 refused | block style; text that would read back as another type (`"true"`, `"007"`, `""`, YAML 1.1's `yes` / `on`, dates) is quoted; multi-line text as a literal block (`\|`) |
| TOML (`.toml`) | Tomlyn (BSD-2-Clause, TOML 1.1) | dates and times keep their TOML spelling (text in JSON / YAML) | written by Filee: plain keys, then `[tables]` and `[[arrays of tables]]`; **null values are left out** (TOML has none); a root that is not an object goes under `items` (`[[items]]`); integers beyond 64 bits as text |
| XML (`.xml`) | System.Xml | root element = an object with one key; attributes as `@name`, text next to attributes or children as `#text`, repeated elements as an array (**one child is no array**), `<a/>` → null, `<a></a>` → empty text, CDATA as text; all values are text (XML has no types); comments, processing instructions and the DTD dropped, external entities never loaded; the encoding from the declaration (EUC-KR …) | a root that is not one object with one key goes into `<root>`, items of nested arrays into `<item>`; names that are not XML names are escaped (`first name` → `first_x0020_name`, unescaped when read back); `x:name` keeps its namespace when `@xmlns:x` declares it; control characters XML 1.0 can't hold are removed |
| CSV (`.csv`) | Filee (`Office/Sheets/CsvFormat.cs`) | first row = keys, one object per row; plain numbers (not `007`) and `true` / `false` typed, the rest text; delimiter and encoding detected as for spreadsheets | only tables: an array of objects (columns = every key, first seen first; an object inside a row becomes `parent.child` columns, one level only), an object of arrays (columns), an array of arrays (rows) or one flat object (one row); objects that only wrap the array (`{"users": […]}`, `<rows><row/>…</rows>`) are looked through. Anything else stops with a message saying what is not a table |

**`.csv` and `.xml` ownership.** CSV stays a spreadsheet format: the spreadsheets donut, XLSX / ODS routes and
"Merge into PDF" are unchanged. The data engine adds `csv ↔ json / jsonl / yaml / toml / xml` edges, and vCard and
iCalendar each convert to and from CSV. Routes combine: XLSX → CSV → JSON, YAML → CSV → XLSX, vCard → CSV → JSON,
and ICS → CSV → JSON. The spreadsheets donut gets "JSON". `.xml` had no owner before; XML-based formats Filee
converts have their own extensions (`.svg`, `.fb2`, `.dbk`, `.opml` …), so a plain `.xml` file is treated as data
and opens the data donut. An electronic invoice does too, but becomes a page on its way to a document (see below).

**vCard** (`Data/VCard.cs`, own parser): vCard 2.1, 3.0 and 4.0 → CSV with the columns Full name, Given name, Family
name, Organization, Title, Email, Phone, Address, Birthday, Note (one row per contact; several values joined with
`; `, each with its kind in brackets: `010-1234-5678 (mobile); 02-123-4567 (work)`). Folded lines, quoted-printable
with soft line breaks, `CHARSET` parameters, escapes, groups (`item1.EMAIL`), 2.1's bare types (`TEL;CELL`) and 4.0's
quoted type lists and `tel:` URIs are read; a value without `CHARSET` is UTF-8 when valid, else CP949 (address books
of older Korean phones); UTF-16 files with a BOM are read too. Pictures and nested cards (2.1 `AGENT`) are skipped,
a missing full name is made from the name parts (홍길동, "Ada Lovelace"). CSV → vCard reads those columns (also
`Name`, `Company`, `Mobile`, `E-mail` … and Korean / Chinese headers such as 이름, 전화번호, 이메일, 姓名, 电话) and writes
vCard 3.0 in UTF-8, lines folded at 75 bytes; an address goes into the street field.

**iCalendar** (`Data/ICalendar.cs`, own parser): VEVENTs and VTODOs ↔ CSV; one component per row, with these 14 columns
in order: `Type`, `Title`, `Start`, `End`, `All day`, `Time zone`, `Location`, `Description`, `Organizer`,
`Attendees`, `RRULE`, `EXDATE`, `Recurrence ID`, `UID`. Times use ISO 8601, retaining the original offset;
all-day values are dates only, and a DTSTART TZID is kept in its own `Time zone` column. If a TZID cannot be
resolved, the local time stays floating without an offset. A VTIMEZONE in the same calendar without RRULE takes
precedence; RRULE-based zones are resolved through the system time-zone database instead, so historical years are
not guaranteed to match. CSV → ICS writes the normalized columns as VEVENTs or VTODOs. A numeric offset without a
`Time zone` is written in UTC. Each VTIMEZONE is built from the system rule in force at that zone's earliest timed
Start (or End when no Start); offsets in other years, including past years, may therefore be lost. The original
VTIMEZONE definition is not preserved, and only these columns are supported rather than arbitrary calendar data.
VALARM, X-properties, VJOURNAL, VFREEBUSY, binary attachments and other unsupported properties are lost.

**RIS references** (`Data/RisReferences.cs`, own parser, read only, #2386): the lists Zotero, EndNote, Mendeley and
journal sites export → CSV, one row per reference, with these 19 columns: `Type`, `Title`, `Authors`, `Editors`,
`Year`, `Date`, `Publication`, `Volume`, `Issue`, `Pages`, `Publisher`, `Place`, `DOI`, `ISSN / ISBN`, `URL`,
`Language`, `Keywords`, `Abstract`, `Notes`. Where programs use different tags for the same thing (`TI` / `T1`,
`PY` / `Y1`, `JF` / `T2` / `JO`), the first one with a value counts; repeated authors, keywords, notes and links are
joined with `; `. `Type` keeps the RIS code (`JOUR`, `BOOK`, …), dates are written as ISO 8601, and page ranges with an
en dash, since spreadsheets read `3-12` as a date. Values that go on over several lines are joined, and a missing `ER`
line is tolerated. Other tags (accession numbers, attachments, custom fields) are left out.

**BibTeX references** (`Data/BibReferences.cs`, own parser, read only, #2560): `.bib` and `.bibtex` files of LaTeX
users, Zotero, Mendeley, JabRef and publishers → CSV, one row per reference, with the citation key (`Key`) and then
the columns of RIS files. `Type` keeps the entry type (`article`, `book`, …). BibTeX's and BibLaTeX's names for the
same field count alike (`journal` / `journaltitle`, `address` / `location`). `@string` abbreviations, `#` and month
names are written out, and a paper takes the title, editors, publisher, place, date and numbers it lacks from the book
its `crossref` names, but not its link, pages or abstract. A link may also stand in `howpublished` or `note`. Names
become `Last, First`, months and days ISO 8601 (what is no date, such as `May 12--17`, stays as written), and LaTeX
accents, special characters, quotes and dashes plain text without formatting commands; formulas and unknown commands
stay (`Data/LatexText.cs`). `@comment` blocks and lines after `%` are skipped, and a missing brace costs its entry,
not the rest of the file. Fields without a column (file paths, `eprint`, `series`, `edition`) are left out.

**Electronic invoices** (`Data/EInvoice.cs`, own reader, read only, #2555): the XML that companies in the EU send as the
invoice itself (XRechnung, Peppol BIS). A file is one by the name and namespace of its root element: UBL `Invoice` and
`CreditNote`, or UN/CEFACT `CrossIndustryInvoice` (CII); to JSON, YAML and the other data formats it converts like any
XML. The page is a copy for reading; the XML stays the actual invoice.

- **Table** (CSV, and spreadsheets through it): one row per line of the invoice, with these 17 columns: `Invoice`, `Type`,
  `Issue date`, `Seller`, `Seller VAT ID`, `Buyer`, `Line`, `Item number`, `Item`, `Quantity`, `Unit`, `Net price`,
  `Price per`, `VAT %`, `VAT category`, `Net amount`, `Currency`. Allowances and charges on the whole invoice are rows
  too. An invoice without lines gives one row with its total without VAT.
- **Page** (DOCX, HWPX, and PDF, HTML, TXT … through them), in English: seller and buyer, dates and references, items, VAT,
  totals, payment, notes. A value without a place there is listed at the end under its name in the file (up to 1,000);
  embedded files are named, and a signature is mentioned but not checked.
- **Amounts** are written as the file has them; nothing is calculated or checked, so lines that don't add up to the total
  show as they are. Only an allowance gets a minus sign, since the file gives its amount without one. The amounts of a
  credit note are positive, as in the file.
- **Route**: the edges XML → DOCX and XML → HWPX are marked `Invoice`. `JobQueue` asks the data engine (`IInvoiceCheck`)
  whether the file is one and only then plans with them, so other XML keeps its routes.
- **Limits**: a file with a DTD is refused; 256 MB, 1,000 levels, 1,000,000 elements and 20,000 lines
  (`error.document_too_large`).

Invoices inside a PDF (ZUGFeRD, Factur-X) aren't read.

## Color palettes (PAL, GPL, ACT)

The palette engine (`Palettes/PaletteConverter.cs`, id `palette`, #1615) reads a palette into one list of colours and
writes it again. It needs no external program.

| Format | Read | Write |
|---|---|---|
| PAL | the three documented layouts, told apart by signature and size: **RIFF PAL** (Microsoft, `RIFF`…`PAL `, a LOGPALETTE in its `data` chunk), **JASC-PAL** (Paint Shop Pro's text) and a **raw palette** of exactly 768 bytes (256 RGB triplets, as DOS and retro games keep it; when no value is above 63 it is a VGA palette with 6 bits per channel and is scaled to 0–255) | — (which layout a program wants can't be told) |
| GPL | GIMP palette: `Name:`, `Columns:`, `#` comments, `R G B name` lines; names are kept | GIMP palette, 16 columns, names kept (a colour without one is named by its HEX code) |
| ACT | Adobe Color Table: 768 bytes, or 772 with the number of colours used (big-endian) and the transparent index | 772 bytes, the count stated, no transparent index; colours past 256 are left out |
| TXT | — | one `#RRGGBB` per line |
| JSON | — | `{"name", "colors": [{"hex", "r", "g", "b", "name"?}]}` |
| SVG | — | the swatch: one square per colour, rows of 16 (one shorter row for a small palette); PNG, JPG, PDF, … follow from SVG |

A `.pal` in any other layout (some programs wrote their own, with headers of their own) is refused as unsupported
instead of being guessed at. Files over 1 MB are not palettes and are refused too.

## Audacity projects

The Audacity engine (`Media/Audacity/`, id `audacity`, #1767) reads Audacity 3 and 4 projects (`.aup3`, `.aup4`):
SQLite databases, read with Filee's own reader (`Geo/GeoPackage/SqliteFile.cs`), with the layout in Audacity's binary
XML and the audio in `sampleblocks` (16-bit, 24-bit and 32-bit float). It places the clips, applies clip and track
gain, volume envelopes, pan, mute and solo, and mixes the tracks down at the project's rate to a 32-bit float WAV,
which FFmpeg turns into MP3, M4A, FLAC and the rest.

- **Not Audacity's own export:** realtime effects and time tracks aren't applied, and time-stretched or pitch-shifted
  clips are left out. The file's result says so, with how many.
- The mix is mono when every audible track is mono and centred, else stereo. Sums over full scale stay in the float
  WAV; nothing is normalised, so an integer format such as FLAC clips them.
- Unsaved work (the `autosave` table) and committed changes in a `-wal` file beside the project are read; neither file
  is changed.
- **Limits:** 256 tracks, 10,000 clips, 200,000 blocks and envelope points, a 32 MB document, and a mix of at most
  12 hours and the 4 GB a WAV holds (about 3 hours 20 minutes of stereo at 44.1 kHz).
- The old `.aup` format (XML beside a `_data` folder) isn't read.

## MIDI ↔ MusicXML / MXL

The MIDI engine (`Music/MidiConverter.cs`, id `midi`, #382, #2236) reads Standard MIDI Files (`.mid`, `.midi`, SMF
formats 0 and 1, plus RIFF-wrapped `RMID` containers) and writes uncompressed **MusicXML 4.0 partwise** (`.musicxml`);
it also reads **MusicXML** (`.musicxml`) and compressed **MXL** (`.mxl`) and writes **Standard MIDI File format 1**
(`.mid`) without external tools or audio synthesis.

- **Reading**: parses `MThd`/`MTrk` chunks (unknown chunks skipped), 4-byte VLQs, running status, channel note events
  (with note-on velocity 0 as note-off), SysEx skipped by length, and meta events for tempo (`0x51`), time signature
  (`0x58`), key signature (`0x59`), track name (`0x03`) and end of track (`0x2F`). Format 2 (`error.midi_format_unsupported`),
  SMPTE timecode divisions (`error.midi_smpte_unsupported`), non-MIDI inputs (`error.midi_not_midi`), truncated/overflowing
  chunks (`error.midi_damaged`) and files with no notes (`error.midi_empty`) are refused. File size (32 MB), tracks
  (256), events (2,000,000), notes (200,000), measures (20,000) and measures of all parts together (400,000) are
  bounded (`error.midi_too_large`). Bytes after the last track that are too few for a chunk are ignored.
- **From the file**: key and time signatures with their changes (C major and 4/4 when there are none), track names and
  the first tempo; later tempo changes are not written.
- **Notation**: quantizes note onsets and durations to a 16th-note grid (`divisions = 4`; triplets are not inferred).
  Each `(track, channel)` pair with notes becomes a part; MIDI channel 10 (index 9) is written as an unpitched
  percussion part. Parts whose pitch range spans below C3 and above C5 are split across two staves (treble/bass at
  middle C); narrower parts use one treble or bass staff chosen by median pitch. Notes sharing onset and duration form
  chords (`<chord/>`); overlapping notes move to a second voice per staff (further overlaps truncate the earlier note
  at the new onset). Notes crossing barlines or non-standard lengths are split and tied, gaps become rests
  (`<rest measure="yes"/>` for silent measures), and accidentals use sharps in sharp keys / C and flats in flat keys.

- **MusicXML / MXL → MIDI**: `MusicXmlToMidi.cs` reads uncompressed MusicXML with `BoundedXml` and reads MXL only
  through `META-INF/container.xml`, which must name one MusicXML rootfile (duplicate entries, unsafe or escaping ZIP
  paths, missing files, ambiguous MusicXML rootfiles and damaged ZIPs are refused with `error.musicxml_invalid`).
  The XML reader ignores DTDs without fetching external entities, never accesses local paths, and keeps Filee's
  bounded XML limits (256 MB part, 1 GB package, 1000 levels; `error.document_too_large`), with the 2,000,000
  element budget checked while the document is read. MusicXML limits: 256 parts, 20,000 measures per part / 400,000
  in all, 200,000 notes, 64 pitched voice streams, 32 repeat passes and 400,000 measures visited during repeat
  expansion (`error.musicxml_too_large`); no notes is `error.musicxml_empty`.
  Supported semantics: `score-partwise`, parts and measures, divisions changes, positive integer durations and rests,
  integer pitch alterations, `<chord/>`, `<backup>`, `<forward>`, independent voices, multiple parts sharing the score
  origin (identical measure sequences use their order; differing layouts align by the shared `number` attributes,
  including implicit pickup and non-numeric numbers), ties (`<tie type="start|stop">`) merged into one note, tempo from
  `<sound tempo>` or metronome beat-unit/dots, tempo/time/key meta events (key signatures in major/minor modes; other
  modes are omitted with the simplified notice) and `<transpose>` chromatic/octave-change. Written key signatures are
  moved to concert pitch with the part's transpose before the shared MIDI key meta events are written; sounding pitches
  use the same transpose. Positions are exact rational quarter notes converted once to 960 ticks per quarter (round half
  up), so changing divisions and long scores do not accumulate errors from individual note durations; final quantization
  is still per note. Forward/backward repeats, repeat counts and numbered endings expand into one playback order
  shared by all parts (as many passes as the highest ending; a backward repeat without a forward one goes back to where
  the last repeat ended), with the played-measure budget enforced during expansion. Nested or disagreeing repeat
  layouts, layouts in which some measure would never be played, and `<sound dacapo>`, `dalsegno`, `tocoda`, `coda`, `segno`, `fine` jumps are not expanded: the score
  plays linearly once with `notice.musicxml_simplified`. Unpitched notes are skipped (their time position is kept) with
  the same notice; pitched parts still convert. Tempo/time/key events that land on one MIDI tick keep the last event and
  set the simplified notice when they differ; they are not refused as too large. Notes whose quantized events would
  overlap on the same channel and pitch are refused with `error.musicxml_unsupported`. MIDI events are ordered with
  note-offs before note-ons at the same tick. Format 1 has one conductor track and one track per part. Up to 15 pitched
  voice streams get their own channel (channels 0–8 and 10–15); with more streams, voices of one part share that part's
  channel, and more than 15 separate pitched parts are refused with `error.musicxml_unsupported`.
  `score-timewise`, non-controlling measures, composite time signatures with multiple beat groups, part layouts whose
  differing measure numbers cannot be aligned by shared unique numbers, per-staff or octave-doubled transposition and
  microtonal alterations are refused with `error.musicxml_unsupported` instead of silently reordered or approximated.
  Grace/cue notes are skipped and dynamics, articulations, ornaments, fermatas and instrument changes
  (`<midi-instrument>`) are not written into MIDI; one `notice.musicxml_simplified` notes that. Instrument
  programs/banks and MusicXML channel 10 percussion mapping are not implemented. A failed or cancelled conversion
  writes through a temporary file and leaves an existing output untouched.

## CAD drawings (DWG, DXF)

Built in, no AutoCAD or ODA software (`Filee.Engines/Cad`). [ACadSharp](https://github.com/DomCR/ACadSharp) reads
and writes the files; Filee's own renderer draws them with SkiaSharp (one drawing routine for PDF, SVG and images).

- **Reading**: DWG from R14 (AC1014) to the AutoCAD 2018 format (AC1032, still current in AutoCAD 2026); DXF R12 to
  2018, ASCII and binary. DWG R13 and older fail with "version not supported". Korean AutoCAD writes pre-2007 DXF with
  the code page name `ANSI_949`, which ACadSharp 3.8 does not map; Filee rewrites that header in memory so the text
  is decoded as CP949 (`CadFile.OpenDxf`, covered by a test that fails once ACadSharp handles it).
- **Writing** (DWG ↔ DXF, and DWG → DWG / DXF → DXF in another version): **AutoCAD 2018 (AC1032)** by default — the
  current DWG format (AutoCAD 2018 and later, DWG TrueView, BricsCAD, ODA tools); 2018 DXF stores text as UTF-8.
  A preset can choose an older version (#489, `CadOptions.Version`): 2013, 2010, 2007, 2004, 2000, or the source's
  own version (older than 2000 becomes 2000). ACadSharp 3.8 can't write a 2007 DWG: chosen, it is written as 2004,
  which AutoCAD 2007 opens; kept from a 2007 source, as 2010. Before 2007, text is stored in the drawing's code page
  (`$DWGCODEPAGE`), so `CadCodePages` picks the one that holds the most of the drawing's text (its own on a tie;
  Korean for Hangul, Japanese for Kana, Big5 before GBK for Chinese, East Asian pages only for East Asian text) and
  writes any character it can't hold as `\U+XXXX` (one `?` for a character outside the BMP). Names count and are
  escaped too: layers, blocks, text and dimension styles, linetypes, layouts and attribute tags, so a Korean layer in a
  drawing with only English text gets `ANSI_949`. Text inside table cells (2004 and later) isn't escaped. In a DWG, the
  header's code page index is ACadSharp's (`KSC5601` / `GB2312`), the DXF says `ANSI_949`; both read back the same. Korean is written as `ANSI_949`, as AutoCAD names it (ACadSharp
  needs `KCS5601` to encode it, so the DXF header is renamed after writing). Objects the chosen version doesn't
  have are left out with a note: tables and arc dimensions before 2004, multileaders and PDF underlays before 2007,
  meshes before 2010. ACadSharp's DWG writer is younger than its reader
  and its DXF writer, so DXF is the safer format to hand on. Objects ACadSharp does not model (proxy and AEC objects,
  some 3D and underlay data) are not written; degenerate dimensions it cannot measure are left out of DWG output
  instead of failing the file.
- **What is drawn**: model space seen from the top (Z is dropped). If model space has nothing visible, the active
  layout (paper space) is drawn instead (for a PDF, every layout, see below). The page is fitted to the extents of
  what is actually drawn — the header's EXTMIN/EXTMAX are ignored, so drawings far from the origin still fill it.
  - PDF: an ISO A3 sheet (A4 or Letter when the preset asks for it), landscape when the drawing is wider than tall,
    10 mm margins (or the preset's margin). Vector paths, text as text with embedded fonts.
  - PDF of a drawing with paper-space layouts (#172): **one page per layout** with something on it, in tab order,
    each fitted like the one-page PDF to the layout's drawing and viewport frames. Inside each viewport model space
    is drawn at the viewport's scale (height ÷ view height) around its view centre, clipped to the frame, under the
    layout's own drawing (title block, notes). Viewports that are off are skipped. When no layout has anything of its
    own besides viewports (a drawing made in model space, whose Layout1 only holds the viewport AutoCAD added), the
    PDF stays one page of model space. Not followed: twisted views (drawn untwisted), views from another direction
    than the top (drawn from the top), layers frozen per viewport, non-rectangular viewports and the layout's plot
    settings (paper size, plot scale). Images and SVG stay one picture of model space.
  - PDF of a model-space drawing with several sheet frames side by side (#535): when there are no layouts of the drawing's
    own (as above), every frame is a page, top row first and left to right. A frame is a closed, straight,
    axis-aligned four-corner LWPOLYLINE, or a block reference (not an array) whose block's largest such rectangle is
    one, whose size is an ISO A4–A0 or ANSI A–E sheet (either way round) in the drawing's `$INSUNITS` (unitless: tried
    as millimetres and as inches) at 1:1 or a usual drawing scale (metric 1:2 to 1:10000, imperial 1/4" = 1'-0" and
    the like), within 1 %. Frames on hidden layers, invisible ones, and a frame inside another, don't count; fewer than
    two frames, or more than 500, keep one page of model space. So does a drawing that isn't nearly all inside its
    frames (two sheet-sized tables on a floor plan): at most a tenth of what is drawn, or one thing in a small
    drawing, may lie outside, and isn't printed then. Each page is drawn like a viewport at 1:1 onto its frame (plus 0.25 % room for
    the border line), clipped to it, on the preset's paper size. Frames made of separate LINEs aren't found.
  - SVG: the drawing's aspect ratio with a 420 mm (A3) long edge at 96 px/inch, white background, text as `<text>`.
  - Images: the same page rendered at the preset's render resolution (150 dpi → 2480 px on the long edge, at most
    12 000 px / 80 MP), then the preset's image options (resize, grayscale, quality, DPI) as for other images.
- **Entities**: LINE, XLINE/RAY (clipped to the page), LWPOLYLINE and POLYLINE (bulges, constant and tapered widths,
  spline-fit and 3D), CIRCLE, ARC, ELLIPSE (also partial), SPLINE (NURBS from control points, knots and weights, or
  a smooth curve through fit points), TEXT, ATTRIB and MTEXT (justification, rotation, width factor, oblique,
  mirroring; MTEXT word wrap, height/colour/font/width codes, stacked fractions shown as `1/2`, `%%d` `%%c` `%%p`,
  `\U+` and `\M+` escapes), INSERT (base point, scale, rotation, MINSERT arrays, nesting, attributes), DIMENSION and
  TABLE (their anonymous block), LEADER, MULTILEADER (lines, arrows, text or block content), HATCH, SOLID/TRACE,
  3DFACE edges, POINT, MLINE, polyface and polygon meshes (edges).
- **Hatches**: solid fills, gradients as a linear gradient, patterns as their real pattern lines clipped to the
  boundary; a pattern too dense to draw (over 20 000 segments) becomes a light tint of its colour.
- **Colours and lines**: ACI index table and true colour, BYLAYER / BYBLOCK (inside blocks, entities on layer "0"
  follow the insert's layer). White and near-white (ACI 7, which AutoCAD shows white on black) draw black on the white
  page. Line weights are plotted in millimetres ("Default" as a thin 0.18 mm line); line types become dash patterns
  scaled by LTSCALE, the entity's scale and the block scale (shapes and text inside complex line types are omitted).
- **Colours of the output** (preset, CAD drawing card, for PDF, SVG and image targets; #411): *As drawn* (above),
  *Black and white* or *Grayscale*. Black and white draws every line, curve, text, dimension, hatch pattern line,
  point, arrowhead, SOLID/TRACE and wide polyline in black, like a plot with monochrome.ctb. Filled hatches (solid,
  gradient and the tint of a too dense pattern) are not filled black, which would hide whatever lies on a light
  background colour: they become the gray of their brightness (Rec. 601 luma), so a light fill stays light and a black
  one black. Grayscale gives every colour the gray of its brightness; lines and text are scaled to 0–160 so the
  lightest (yellow) still prints as a mid gray. The page stays white. Applied while drawing, so PDF and SVG stay vector.
- **Layers**: off, frozen and non-plotting layers (including Defpoints) are not drawn, like a plot. A frozen layer
  hides a whole block reference; an OFF one only its layer-0 contents.
- **Fonts**: drawings name SHX fonts, which are not available, so text uses the text style's TrueType font when it is
  installed (arial.ttf, malgun.ttf ...) and otherwise a sans-serif face (Noto Sans, Arial, Liberation Sans ...).
  Characters the font lacks fall back per character to a CJK font (Noto Sans KR/CJK, Malgun Gothic, Apple SD Gothic
  Neo, ...). These come from the fonts SkiaSharp finds on the system; without any, SkiaSharp's default typeface is
  used and the geometry is unaffected.
- **Not drawn** (counted per type in the log): 3DSOLID, REGION and BODY (ACIS), IMAGE, OLE objects, PDF/DWF/DGN
  underlays, WIPEOUT (its masking is not applied), SHAPE, TOLERANCE, proxy entities. MTEXT columns, tabs, underline
  and overline are ignored.
- **Limits**: 1 000 000 drawn primitives, block nesting depth 16, 10 000 MINSERT cells, 2 000 000 hatch pattern
  segments in total; beyond that the drawing is cut short with a warning in the log. Damaged or truncated files fail
  with "The file is not a valid DWG/DXF drawing or is damaged: …".

## Gerber PCB layers

Built in (`Filee.Engines/Vector/Gerber`), read only. A Gerber file (RS-274X, Gerber X2 and X3, "The Gerber Layer
Format Specification" published by Ucamco) is one layer of a printed circuit board as KiCad, Eagle, Altium, EasyEDA and
other PCB programs write it for board makers: copper, solder mask, silkscreen, paste, board outline. Extensions:
`.gbr`, `.ger`, and the Protel-style per-layer ones (`.gtl`/`.gbl` copper, `.gto`/`.gbo` silkscreen, `.gts`/`.gbs`
solder mask, `.gtp`/`.gbp` paste, `.gko`/`.gm1` outline). The layer becomes an SVG at its real size, and the
vector engine takes it to PDF (vector), PNG, JPG, … and DXF / DWG (outlines) from there. Category CAD, so it is on the
CAD donut (PDF, PNG, SVG, DXF, DWG) and in the CAD field.

- **Read**: coordinate format (FS: leading or trailing zeros omitted, absolute or incremental) and units (MO,
  G70/G71); standard apertures C, R, O, P with round holes (and the rectangular holes of older files); aperture
  macros (AM) with variables, expressions and every primitive (circle, vector and centre lines, the old lower-left
  line, outline, polygon, moiré, thermal; exposure off erases within the macro, rotation about the macro's origin);
  linear and circular draws (G01/G02/G03, single- and multi-quadrant G74/G75, a full circle when a multi-quadrant arc
  ends where it starts), moves and flashes (D01/D02/D03, also the deprecated modal form and G54/G55 prefixes);
  regions with several contours, arcs and cut-ins (G36/G37); polarity (LPD/LPC); aperture mirroring, rotation and
  scaling (LM/LR/LS, also on draws); aperture blocks (AB, nested) and step and repeat (SR; copies are added in order,
  so a later copy's clear objects erase earlier copies, as tracespace and the specification have it); a negative image
  (IPNEG); and the file function attribute (`%TF.FileFunction…*%`, also KiCad's `G04 #@! TF.FileFunction…` comments).
- **Not read**: other attributes; the deprecated image transforms IR, MI, OF, SF, AS, IJ, KO (the real files met only
  write their neutral values, `OFA0B0`, `SFA1B1`, `MIA0B0`); RS-274-D files without embedded apertures (they fail
  with a reason). Draws with a non-circular aperture sweep its convex outline; arcs with one (not allowed) are drawn
  as wide as its short side. Drill files (Excellon `.drl`) are another format and not read here.
- **Look**: KiCad's default colours on its dark board background (`#001023`), by the layer's role: top copper red,
  bottom copper blue, inner layers green, orange, cyan, pink …, silkscreen pale yellow (top) or pink (bottom), solder
  mask purple (top) or cyan (bottom), paste grey or teal, board outline and unknown layers light grey. The role comes
  from the file function, else from the name (KiCad's `-F_Cu`, `-B.SilkS`, `-Edge_Cuts`, `-In2_Cu` …, then the
  Protel extension). The dark background keeps every role legible (silkscreen and outlines are pale) and is what
  designers see in KiCad and Gerber viewers. 2 mm margin around the drawing.
- **Polarity without masks**: an SVG mask would be rasterised in a PDF by Skia, so clear objects are applied as
  geometry. Each dark object that a later clear object overlaps is replaced by its outline minus what stays clear
  (the clear object minus the dark objects drawn after it, so a hole that is filled again leaves no anti-aliasing
  seam), with Skia's path operations; a coarse grid finds the overlaps. The SVG is transparent where copper is cleared
  and the PDF stays vector. Past 1 000 000 overlaps or 4 000 000 outline points, or if Skia can't resolve an outline,
  clear objects are painted in the background colour instead, which looks the same. Apertures, blocks and
  step-and-repeat copies are defined once and placed with `<use>`.
- **Limits**, checked before the memory is used: files up to 256 MB, 2 000 000 objects, 10 000 000 segments written,
  3 000 000 shapes placed and 50 000 000 segments drawn once every block flash and step-and-repeat copy is counted
  with its contents (copies are one `<use>` each in the SVG, so a panel of a large board passes, while blocks flashed
  inside blocks can't multiply without end: a block's reference depth, not only its lexical nesting, is held to 8);
  100 000 apertures and opened blocks, 10 000 step-and-repeat copies; every size (coordinates, aperture and macro
  parameters, scale, step) within 100 m and the whole drawing within 10 m a side; 500 000 macro primitives over all
  apertures, and per macro 10 000 primitives, 100 000 outline points, 100 moiré rings, expressions up to 4 096
  characters nested 64 deep. Numbers too long for their field fail as damaged, not as an overflow. Finding the clear /
  dark overlaps is itself budgeted (grid entries visited, cancellation checked), falling back to background painting,
  so a file with many objects piled on one spot can't stall the reader. Text that
  holds a NUL byte (a GIMP brush, which also uses `.gbr`), a file without Gerber commands, an undefined aperture or
  macro, a malformed number or command, and a layer that draws nothing fail with an `InvalidDataException` saying so.
  A file that stops early (no `M02`) keeps what was read.
- **Checked against** gerbv 2.10 and tracespace's fixtures: every board layer of tracespace's KiCad and Eagle boards
  and gerbv's example boards (Eagle, OrCAD, Mentor, Protel, KiCad) render like gerbv's, apart from anti-aliasing
  along thin lines; where the shapes differ, the specification and tracespace agree with Filee (single-quadrant arcs, rotated macro circles, `x` in macro expressions,
  LS on draws, polarity inside step and repeat).

## G-code (3D printers, CNC)

`Filee.Engines/Gcode` reads the G-code a slicer (PrusaSlicer, Cura, OrcaSlicer, Bambu Studio, SuperSlicer …) writes for
a 3D printer, or a CAM program for a CNC machine, and draws its toolpath. Extensions: `.gcode`, `.gco` and `.ngc`
(LinuxCNC). Left out: `.nc`, also NetCDF ([#562](https://github.com/KnifeLemon/Filee/issues/562)); `.tap`, also a
cassette image of old home computers; `.g`, also ANTLR grammars and GAP (RepRapFirmware's macros seldom have a toolpath
to draw). G-code is a read-only CAD format (fields: 3D models and CAD).

- **Read**: G0 / G1, G2 / G3 arcs (I J K or R, in the G17 / G18 / G19 plane; helical when the third axis moves), G20 /
  G21, G90 / G91, M82 / M83 (after either, G90 / G91 no longer change the extruder's mode: Klipper's don't, Marlin's do,
  and a slicer that writes M83 never relies on G90 to undo it), G92, G28, modal moves (a line of coordinates goes on with the last move, as CAM programs
  write it), N line numbers, `*` checksums, `;` and `( )` comments. Klipper and RepRapFirmware commands (`SET_…`,
  `EXCLUDE_OBJECT_…`, `if`, expressions in braces) are skipped. Cutter compensation (G41 / G42), tool length (G43)
  and work offsets (G54 …) aren't applied: the programmed path is drawn. A line with any other G code (dwell, G10,
  bed levelling G29, probing G30 / G38.x, G53, canned cycles G81 …) is not a move, whatever coordinates it carries.
- **Printer or CNC**: a file that extrudes (E grows on a move) is a printer's: its extruding moves are drawn wide, every
  other move as thin blue travel. A file that never extrudes is a CNC machine's: G1 / G2 / G3 are cuts, G0 rapids are
  thin red lines. In a print with layer comments (`;LAYER_CHANGE`, `;LAYER:n`), the start G-code before the first
  layer (the purge line at the edge of the bed) and the moves after the last extrusion (parking) are not drawn.
- **Drawing**: at its real size in millimetres, framed on the extrusion or cuts, coloured by height from dark violet
  (low) to orange (high) in 24 bands, drawn from the lowest band up so higher layers cover the travel under them. The
  line is the nozzle's width (`; nozzle_diameter` of PrusaSlicer and OrcaSlicer, else 0.4 mm, × 1.1). The preset's
  **G-code view** (`GcodeOptions.View`) draws it from above or isometric (from the front left, above the bed). SVG is
  written as text; PDF and pictures are drawn with SkiaSharp directly, which is several times faster than reading a
  large SVG back. Segments that a later one covers exactly are left out (a straight wall seen from above).
- **Slicer's preview**: with the view set to it, a picture is the largest preview the slicer saved in the file
  (`; thumbnail begin WxH LENGTH` … `; thumbnail end`, also `thumbnail_JPG` and `thumbnail_QOI`; the format is told by
  the data, since Cura plug-ins write JPG under the PNG header). A file without one gets the toolpath from above, with
  a notice. SVG and PDF always show the toolpath.
- **Limits**: files up to 1 GB; 12 million points after points closer than 0.02 mm are merged (a 300 MB print keeps
  about 6 million); lines are read up to 4096 characters (the rest of a longer comment is skipped); arcs in 5° segments (72 for a full circle)
  segments; a coordinate past 1 km fails as damaged. A thumbnail is read up to 4096 × 4096 pixels and 32 MB of base64,
  its header checked before it is decoded. Binary G-code (`.bgcode`) renamed `.gcode` fails with a message saying so.
  A 35 MB PrusaSlicer file (1.3 million lines) takes about 9 s to PNG with 320 MB of memory.

## 3D models

`Filee.Engines/Models3D` converts GLB, glTF, STL, OBJ, 3MF and PLY into each other, FBX, 3DS and Source engine models
(MDL) into any of them, and studiomdl data (SMD) to and from them, in managed code: every reader
fills one in-memory model (`Model3D`: parts with positions, normals, UVs, vertex colours and triangles; materials
with a base colour and a base colour texture) and every writer takes it, so each pair is one step. glTF and GLB are
read and written with [SharpGLTF](https://github.com/vpenades/SharpGLTF) (MIT); STL, OBJ/MTL, PLY, 3MF and the FBX and
3DS readers are Filee's own code.

**STEP (.step, .stp)** is read by Mayo's command-line program, `mayo-conv`. Filee offers a Mayo download in
**Settings → Engines** on Windows x64, Windows 11 on ARM (using the x64 build), and Linux x64 and ARM64.
To use an existing installation, choose **Use my copy…** there and select `mayo-conv` (`mayo-conv.exe` on Windows,
version 0.10 or later). Mayo meshes the solid and writes a GLB in metres, with the model standing upright and
assembly placements kept. That GLB can be saved directly or converted to STL, glTF, OBJ, 3MF, PLY, SMD, a picture,
or PDF.

On Linux, Mayo needs libGL, libX11, fontconfig and FreeType from the system. Desktop installations normally have
them. On a bare server, install any that are missing (Ubuntu/Debian packages `libgl1`, `libx11-6`,
`libfontconfig1` and `libfreetype6`).

A preset's **Mesh quality** can be Coarse, Normal (default) or Fine. Fine follows curves more closely and produces
more triangles. Before launching Mayo, Filee checks that the file starts with `ISO-10303-21;` followed by
`HEADER` within the first 2,048 bytes. It accepts ASCII whitespace around these markers and refuses a file with
a comment before `HEADER`. Filee also refuses STEP files with external document references. Export these as a
single STEP file. STEP files without surfaces or solids to convert are refused too. A conversion can run for up
to 15 minutes with 4 GB of memory and a 512 MB GLB limit.

- **Units**: STL, OBJ, PLY and 3DS have none; they are read and written as **millimetres**, as slicers and CAD programs
  treat them (3DS's `0x0100` master scale has no unit tag and is skipped). 3MF has a `unit` attribute (micron to metre)
  and is written in millimetres. glTF is metres. So a 20 mm STL cube is 0.02 m in GLB and 20 mm again in STL. FBX has
  `UnitScaleFactor` (centimetres per unit, 1 when missing). The preset option **Unitless files are in** (millimetres by
  default; centimetres, metres or inches; #2303) scales STL, OBJ, PLY and 3DS as they are read, so an inch STL is
  25.4 times larger in 3MF or GLB. Files that say their unit are not touched.
- **Axes** follow Blender's defaults: STL, 3MF, PLY and 3DS are Z up, OBJ and glTF Y up, so a part standing on a printer's
  bed stands upright in a glTF viewer and comes back on its base. FBX says which axis is up (`UpAxis`, `CoordAxis`
  and their signs in GlobalSettings; the front axis follows, as FBX is right-handed), so 3ds Max's Z-up files stand
  up too.
- **Structure**: node hierarchies, 3MF components and build items are flattened: every mesh instance becomes a part in
  world coordinates (one glTF node / OBJ object / 3MF object per part). Polygons are triangulated (ear clipping, so
  concave faces are right). OBJ negative indices, `\` line continuations and 0–255 vertex colours are understood.
- **Vertices**: binary STL is streamed in blocks and vertices are merged by position (a 1,000,000-triangle STL
  converts to GLB in a few seconds with about 150 MB of memory). STL normals are not kept: GLB written from STL has
  none, which glTF viewers must shade flat; STL output gets facet normals from the winding. 3MF output welds vertices
  by position, so meshes split for normals or UVs stay closed for slicers.
- **Colours**: vertex colours are kept as sRGB and converted to linear for glTF `COLOR_0`; material colours are glTF's
  linear base colour, OBJ's `Kd` as it is and 3MF's sRGB `displaycolor`. glTF materials are written metallic-roughness,
  not metallic, roughness 0.8.

What each format keeps:

| Format | Read | Written |
|---|---|---|
| GLB / glTF | default scene (else all root nodes), triangles, strips and fans, `POSITION`, `NORMAL`, `TEXCOORD_n` of the base colour texture, `COLOR_0`, base colour factor and texture (metallic-roughness or specular-glossiness), double-sided; `.gltf` with embedded (data URI) or separate `.bin` and picture files | one node and mesh per part, 16- or 32-bit indices, PNG/JPEG textures (others are converted to PNG); **`.gltf` is one self-contained file** (its buffer is a base64 data URI, about a third larger than GLB) |
| STL | binary (also with a header starting with "solid") and ASCII (one part per `solid`) | binary, one solid |
| OBJ + MTL | `o` / `g` / `usemtl` as parts, `v` (+ r g b), `vt`, `vn`, faces of any size; `mtllib` with `Kd`, `d` / `Tr`, `map_Kd` (options skipped) next to the file | **the `.mtl` and the textures are written next to the `.obj`** (`name.obj`, `name.mtl`, `name_texture.png`, named like the output); vertex colours as `v x y z r g b` |
| 3MF | objects, components (also in other model parts, as Bambu Studio writes them), build transforms, base materials, colour groups (materials extension); `support` / `other` objects skipped | one object per part, base materials from material colours, a colour group from vertex colours |
| FBX (read only) | binary 6.x–7.x (64-bit records from 7.5, zlib-compressed arrays) and ASCII; mesh geometry with polygons of any size, the first normal, UV, colour and material layer (by polygon vertex, control point or polygon, or all the same; direct or indexed); the model hierarchy from the connections with translation, rotation (every Euler order, pre- / post-rotation, pivots and offsets), scaling and geometric transforms; property templates from Definitions; material `DiffuseColor` and `Opacity`; the diffuse texture embedded (Video `Content`) or named next to the file; animation, skins, blend shapes, NURBS, cameras and lights skipped (the rest pose is read) | — (not written) |
| 3DS (read only) | named objects (`0x4000`) and their triangle meshes (`0x4100`: vertices, faces, per-face material groups, texture coordinates and smoothing groups used to split hard-edge normals); materials (`0xAFFF`: name, linear diffuse colour, transparency, two-sided flag and diffuse texture file next to the model, matched case-insensitively without leaving the model's folder); Z up turned to Y up, unitless millimetres; keyframer data (`0xB000`), local matrices (`0x4160`), master scale (`0x0100`), cameras, lights and unknown chunks skipped; non-3DS files (such as Nintendo 3DS ROMs) and damaged chunks refused | — (not written) |
| SMD (studiomdl data) | the triangles of a reference SMD, one part per material (bones and weights not kept) | from an MDL: its bones, bind pose and weights (see below); from the others: a static prop with one root bone |
| MDL (Source engine, read only) | versions 44–49 with the `.vvd` and `.dx90.vtx` (else `.vtx`, `.dx80.vtx`, `.sw.vtx`) beside it (see below) | — (needs Valve's studiomdl) |
| PLY | ASCII, binary little / big endian; vertex position, normal, UV (`s`/`t`, `u`/`v`, `texture_u`/`texture_v`), colours of any type; face lists with per-corner `texcoord` and face colours; `comment TextureFile`; other elements skipped | binary little endian, one mesh; material colours become vertex colours |

Lost on the way (no place in the target): **STL** keeps only the triangles (no colours, UVs, normals or materials);
**PLY** has no materials (their colours become vertex colours, textures are dropped); **OBJ** has no standard vertex
colours (the common `v x y z r g b` extension is written and read; alpha is lost); **3MF** output has no normals, UVs or
textures; and every format drops what Filee's model has no place for: animations, skins, morph targets, cameras,
lights, metallic / roughness / normal / emissive maps, and lines and points. Draco- and meshopt-compressed glTF fail with
a clear message, as do damaged files ("cut short", an index that does not exist, no triangles).

**Files a model refers to** (OBJ's `.mtl` and textures, glTF's separate buffers and pictures, PLY's `TextureFile`,
FBX's and 3DS's texture names) are read only from the model's folder or a folder below it. A path that climbs out (`../`) or
points anywhere else is looked up by its name in the model's folder instead, so a downloaded model cannot pull a
picture from elsewhere on the disk into its output.

**Source engine models** (`.mdl`, #1526, the Games field; `Models3D/SourceModel.cs`): Garry's Mod, Counter-Strike:
Source, Team Fortress 2 and Half-Life 2 models are three files studiomdl writes side by side: the `.mdl` (bones,
textures, texture folders, the skin table, body parts → models → meshes), the `.vvd` (vertices with up to three bone
weights; fixups say which runs make LOD 0) and the `.dx90.vtx` (per mesh, strip groups of triangle lists or strips
indexing the mesh's vertices). All three must have the `.mdl`'s checksum, else the files belong to different builds and
the model is refused; a missing `.vvd` or `.vtx` is named. The model is read in its bind pose with its default body
groups (the first model of each body part), the first skin and LOD 0; animations, flexes, attachments and the physics
mesh (`.phy`) are not read. Source is Z up and measured in inches (25.4 mm), its triangles are clockwise and its UVs
start at the top left, so the model is turned to Filee's Y up, millimetres, counter-clockwise and bottom-left UVs; each
mesh becomes a part named after its model, with one material per texture. Later branches' 8-byte-longer strip groups
(CS:GO) are read when the indices of the usual layout don't fit.
The textures are found as Garry's Mod finds them: in the addon's or game's own layout, the `materials` folder beside the
`models` folder the model is in, `materials/<texture folder>/<texture>.vmt` for each of the model's texture folders
(`$cdmaterials`), letter case aside, then the material's `$basetexture` (also through a `patch` material's `include`) as
a `.vtf`, decoded by the VTF reader into a PNG texture; `$nocull` makes the material double-sided. Only `.vmt` and
`.vtf` files below that `materials` folder are read, never through `..`. A model outside such a layout, or one whose
materials come from the game itself (the HL2 textures), keeps plain materials. OBJ output writes the textures beside the
`.obj`, GLB embeds them.

**Studiomdl data** (`.smd`, #1526, the Games field; `Models3D/SmdFormat.cs`): the text Valve's studiomdl compiles models
from (`nodes`, a `skeleton` at `time 0`, `triangles`: a material line and three vertex lines of parent bone, position,
normal, UV and bone weights), Z up, in inches, counter-clockwise, UVs from the bottom left. An MDL becomes a reference
SMD that studiomdl can compile again: its bones with their bind pose (position and rotation relative to the parent), its
triangles with up to three bone weights per vertex and the textures as materials, read straight from the model so the
skeleton is kept (Filee's own 3D model has no place for it). Any other model becomes a static prop: one `root` bone,
every vertex weighted to it, the material's (or texture's) name as the material line, normals computed where the model
has none. Reading takes the triangles of a reference SMD as a static model; an animation SMD (no triangles) is refused
with "no triangles", a broken line with its number. The "SMD" preset is in the palette, after glTF.

**Decompiling Source engine models** (#1526, `Models3D/SourceDecompiler.cs`, with `SourceModelDetails`,
`SourceAnimation` and `SourcePhysics`): the "QC + SMD" preset (in the palette after "SMD", settings schema 101; only
a `.mdl` takes it) turns a model into a folder named after it with what studiomdl builds it from:

| File | Holds |
|---|---|
| `<model>.qc` | in the order and layout decompiled QCs commonly have: `$modelname`, `$staticprop`, `$bodygroup`s, `$lod`/`$shadowlod` blocks, `$surfaceprop`, `$contents`, `$illumposition` and `$eyeposition` (turned back the quarter turn studiomdl gives them), the other flags (`$opaque`, `$mostlyopaque` …), `$cdmaterials`, `$texturegroup` (the textures that differ between skins), `$attachment`s, `$cbox`, `$bbox`, a `$definebone` per bone, `$hboxset`/`$hbox`es (not when studiomdl made them), `$poseparameter`s, `$sectionframes`, a `$sequence` per sequence (its animations, activity and weight, fade times, fps, `loop`/`snap`/`delta`/… options, motion flags, blend parameters, events), `$includemodel`s (without the `models/` studiomdl adds), `$collisionmodel` or `$collisionjoints` with its settings, `$keyvalues` |
| `<body model>.smd` | one reference SMD per body group model with triangles (blank models are `blank` in the QC) |
| `<body model>_lod<n>.smd` | a model's triangles at LOD *n*, written only when they differ from the LOD before; a model a LOD drops is `removemodel` |
| `<model>_physics.smd` | the convex pieces of the `.phy`, every vertex on its piece's bone (material `phy`) |
| `<model>_anims/<animation>.smd` | every frame of every bone of each animation |

LODs use the LOD 0 vertices with each LOD's own triangles from the `.vtx` (each mesh's vertex numbers count from the
same start in every LOD; checked against the six LODs of a Garry's Mod vehicle). Animations are decoded from the `.mdl`,
or the `.ani` file beside it when they are in animation blocks, section by section: each animated bone has a raw
rotation (Quaternion64 or Quaternion48), run-length encoded rotation tracks, a raw position (three half floats) or
position tracks, scaled by the bone's scales and added to its bind pose (not for delta animations); bones an animation
doesn't touch keep their bind pose, and the linear motion studiomdl took out of the root bones (movements) is added back.
Rotations are Source's Euler angles (rotation about X, then Y, then Z), as in the bones and SMDs. The `.phy`'s solids
are walked through their IVP ledge trees; points are in metres in IVP's axes (Source x = x, y = z, z = −y), turned into
inches. A solid named after a bone (`$collisionjoints`, a ragdoll) is in that bone's space and is moved into the model's
with the bind pose; the joint limits (`ragdollconstraint`) become `$jointconstrain` lines. A `.phy` with another
checksum than the `.mdl` is left out with a comment in the QC. Not written: flexes (`.vta`), eyeballs, IK rules and
chains, bone controllers and procedural bones; a model that has them still compiles from the QC, without them.
Compiling a QC back into an MDL needs Valve's studiomdl, which only the games and their SDKs ship.

Every count in the `.mdl`, `.phy` and `.ani` is capped and every offset checked against the file before it is used or
anything is allocated: frames (100,000 per animation), bone entries per frame, track runs, sequences and their blend
grids (4,096 animations), events, LODs (8), attachments, hitboxes, solids (1,024), ledge tree nodes (65,536, walked
without recursion so a looping tree stops), points per piece (65,536); a damaged file is refused and the half-written
folder removed.

**3D → pictures**: a small software rasteriser (`MeshRenderer`) draws an isometric view from the front right, above,
with one light and flat shading per triangle, vertex colours or the texture interpolated across it, and a z-buffer,
at 2048 px and scaled down to 1024 px for smooth edges, on a transparent background. The preset's image options
(resize, background for JPG, quality) apply as for other pictures.

**Pictures → 3D relief** (`ImageTo3DConverter`, engine `image3d`): every picture ImageMagick reads (PNG, JPG, WebP,
HEIC, camera RAW, …; not EMF/WMF) becomes a relief in any of the six formats, only as a direct conversion (a picture
never reaches a model through another format). The picture is turned upright and scaled down to at most 200 × 200
grid points, one per pixel; its longer side is **100 mm** (from the first pixel's centre to the last one's), the other in
proportion. Each point stands on a **2 mm base** plus **8 mm × its brightness** (Rec. 601 luma) × its opacity, so white
is 10 mm high and black or transparent pixels 2 mm. The mesh is one closed solid (the top grid, the same grid flat
underneath and four walls; every edge is shared by two triangles), so slicers take it as it is, and the picture reads
upright seen from above. GLB, glTF and OBJ get the picture as the material's texture (a PNG at the grid's size), 3MF and
PLY vertex colours, STL none; transparent pixels are light grey (#D9D9D9) and the walls take their edge pixels' colour.
A 200 × 200 grid is about 160,000 triangles, some 8 MB as STL.

Tests (`tests/Filee.Engines.Tests/ModelTests.cs`) build a cube, a sphere and a fan of coloured triangles in code and
convert each through every format pair, checking triangle counts, bounds, signed volume (winding), normals, UVs,
colours and materials where both formats keep them; hand-written STL, OBJ, PLY, 3MF and glTF files cover the reading
details, and a generated 1,000,000-triangle STL the speed. `FbxTests.cs` writes FBX files in code (`FbxBuilder`:
binary 7.4 and 7.5, plain and compressed arrays, ASCII): a cube under a moved parent, turned and scaled, with a
templated material and an embedded or neighbouring texture, Z-up files in metres, rotation orders, concave polygons and
materials by polygon, and every cut or flipped byte of a file, which must read or fail with a clear message.
`ThreeDsTests.cs` builds `.3ds` chunk files in code to test multi-material cubes, transparency, UVs and case-insensitive
neighbouring textures (refusing `..`, rooted and UNC paths), smoothing-group normal splits, Z-up to Y-up conversion,
multiple objects, skipped unknown chunks, preview rendering, and refusal of truncated files, bad indices and Nintendo 3DS
ROM headers. The relief
tests draw pictures in code and check that the mesh is closed, the sizes and heights above, transparency, the 200-point
grid and every output format.

## Geospatial data (GeoJSON, KML / KMZ, GPX, RTZ, Shapefile, CSV, FIT, OSM, GeoPackage)

`Filee.Engines/Geo` converts geospatial **vector** data between GeoJSON, KML, KMZ, GPX, RTZ, Shapefile and CSV in managed
code, with no GDAL and no download. Every reader fills one in-memory model (`GeoModel`: features, each with an optional
geometry and its attributes in file order) and every writer takes it, so each pair is one step; through CSV the data
also reaches the spreadsheet and data engines (Shapefile → XLSX, GeoJSON → JSON, KML → HWPX, …).

- **Always WGS 84.** Whatever the source's coordinate system, results are longitude / latitude in degrees (and a height
  where there is one). A Shapefile in UTM, Web Mercator or Lambert becomes a GeoJSON that opens in the right place.
  Keeping the original system is not an option yet.
- **One file in, one set out.** A Shapefile is read from its `.shp`; the `.dbf` (attributes), `.prj` (coordinate system)
  and `.cpg` (text encoding) are found next to it in any letter case, the `.shx` is not needed. A Shapefile is written
  as `name.shp`, `.shx`, `.dbf`, `.prj` and `.cpg`; the engine returns all of them. The file names always match: when
  the `.shp` name is taken, the next free name is used for the whole set, and a leftover file of the same name (a lone
  `.dbf`) is never written over.
- **Save as ZIP.** A geospatial preset can pack its result into one ZIP (Settings → Presets → *Save the result as a ZIP*,
  or Settings → General to do it for every geospatial result, or `--zip` on the command line): a Shapefile's five files
  travel together, and the ZIP, named by the preset's file name pattern and conflict policy, is the only output. The
  step that writes the files runs in the job's work folder and `JobQueue` packs it afterwards, so the option works for
  any engine and any number of steps.
- **Same format again** (`shp → shp`, `geojson → geojson`) rewrites the file in WGS 84, which is how a projected
  Shapefile is reprojected, and splits mixed geometries (below).

What each format keeps:

| Format | Read | Written |
|---|---|---|
| GeoJSON | FeatureCollection, Feature or a bare geometry; UTF-8, UTF-16 or an old code page; comments and trailing commas; `id` (as the attribute `id`); the 2008 `crs` member for the systems below; attributes as text, numbers, true / false, null (lists and objects become their JSON text); Z | one feature per line, polygons in RFC 7946 winding (outer counter-clockwise), at most ten decimals |
| KML / KMZ | every Placemark wherever it sits (Document, Folders), `name`, `description`, `ExtendedData` (`Data`, `SimpleData`); Point, LineString, LinearRing, Polygon with holes, MultiGeometry (as Multi* when the parts are alike, else a collection), `gx:Track`, `gx:MultiTrack`; altitude; KMZ: `doc.kml`, else the first `.kml` inside | one Document with a Placemark per feature, `name` / `description` from the attributes of that name, all other attributes as `ExtendedData`, `MultiGeometry` for several parts; KMZ is a ZIP with `doc.kml` |
| GPX | 1.0 and 1.1; waypoints (Point), routes (LineString), tracks (LineString, or MultiLineString for several segments); `name`, `cmt`, `desc`, `src`, `sym`, `type`, `number`, `time`; `ele` as the height; `gpx_type` says which of the three a feature was | points as waypoints, lines as one track (several lines are its segments) or, with `gpx_type` = route, as routes; polygon outlines as tracks; only the fields on the left survive |
| RTZ | IEC 61174 ECDIS route exchange XML (1.0, 1.1 and 1.2); the route as a LineString (`gpx_type` = route, `name` from `routeInfo/@routeName`, when there are at least two waypoints) plus one Point per waypoint with `id`, `name`, `radius` and leg `geometryType` (inheriting from `defaultWaypoint`); `schedules` and `extensions` skipped. To CSV, the route line is omitted so waypoints write with `longitude` and `latitude` columns instead of WKT; to GPX, route waypoints stay in `<rte>` without repeating as `<wpt>` | RTZ 1.0 (UTF-8, `http://www.cirm.org/RTZ/1/0`): first route, else first track/line, else points in file order; sequential `id` from 1, `name`, `position` up to 6 decimals, plus `radius` and leg `geometryType` when present in attributes |
| Shapefile | Point, MultiPoint, PolyLine, Polygon and their Z types; rings sorted into polygons and holes by direction and containment; `.dbf` text, numbers, true / false, dates; deleted rows skipped; MultiPatch is refused | one Shapefile per kind of geometry present; Z types when any height is present; WGS 84 `.prj`; `.dbf` in UTF-8 with a `.cpg` |
| CSV | a `wkt` / `geom` / `geometry` / `the_geom` column (WKT or EWKT), or longitude and latitude columns (`lon`, `lng`, `long`, `longitude`, `x`; `lat`, `latitude`, `y`; a decimal comma is fine), and `elevation` / `alt` / `z`; other columns become attributes, typed; rows without a usable location are kept without a geometry | `longitude`, `latitude` (+ `elevation`) when every geometry is a point, else a `wkt` column; then the attributes. A dataset that already has a longitude or latitude attribute gets `wkt` so the file reads back unchanged |
| FIT | Garmin activity files: the positions of the `record` messages (with their time and height) as one LineString, or a Point when there is only one, with the sport as the feature's type | not written |
| OSM | OpenStreetMap XML: tagged nodes (Point), tagged ways (LineString, or Polygon when closed and tagged as an area), `multipolygon` and `boundary` relations (Polygon or MultiPolygon with holes); `osm_type`, `osm_id` and the tags as text | not written |
| GeoPackage | OGC GeoPackage (`.gpkg`, #1007): vector `features` tables (GeoPackage binary WKB: Point, LineString, Polygon with holes, Multi*, GeometryCollection, Z/M/EWKB flags, envelopes 0–4) and `attributes` tables (no geometry); multiple layers combined with a `layer` attribute; non-WGS 84 SRS reprojected via `gpkg_spatial_ref_sys`; raster `tiles` are not read | not written |

**FIT activities.** A Garmin FIT activity (from a watch or bike computer) is read only. Its recorded positions become
one track (a single point when only one position was recorded); a time or a height is kept on the points that have one
and never made up for the others. The feature gets the sport as its `type` attribute and the start as its `time`
attribute: the earliest session start, else the first record time (for a single point, that point's time). Each target
keeps what it can:

- **GPX**: a track (a waypoint for a single position) with `<time>` and `<ele>` on the points that have them, and the
  sport as `<type>`. A track has no start time of its own, but its points keep their times: only when no point has a
  time and the activity has a start does a notice say the start was left out.
- **KML / KMZ**: a Point for a single position. A track is a `gx:Track` when every point has a time and a height;
  otherwise a LineString, with the point times in a `coordTimes` `Data` entry when any point has one. `type` and `time`
  are `ExtendedData`.
- **GeoJSON**: a Point or a LineString, with the point times in a `coordTimes` property when any point has one, beside
  `type` and `time`.
- **Shapefile**: the point times are left out; `type` and `time` are `.dbf` columns. When only some points have a
  height, the heights are dropped with a notice.
- **CSV**: one row per record that has a time, a position or a sensor value, nine columns: `time` (UTC, ISO 8601),
  `longitude` and `latitude` (degrees), `elevation` (m), `heart_rate` (bpm), `cadence` (rpm), `power` (W), `speed`
  (m/s), `distance` (m). An empty cell means the value wasn't recorded or was marked invalid, or the position was out of
  range.

Left out: heart rate sent in its own messages outside the records, developer fields, laps and pauses (the track isn't
split at them), pace, FIT files that aren't activities (courses, settings, monitoring), chained FIT files (several FIT
files joined into one), and files with a bad CRC, which are refused. A file may be up to 64 MiB and 2,000,000
records.

**Privacy.** The outputs carry positions, times and health values such as heart rate exactly as the watch recorded them.
Check what you share.

**OpenStreetMap XML.** A `.osm` file (the openstreetmap.org *Export*, JOSM, Overpass, osmium) is read only, by
`OsmFormat`, which streams the file. Each feature gets `osm_type` (`node`, `way` or `relation`), `osm_id` and every tag
as a text attribute, so the attribute table is as wide as the tags in the file (a Shapefile keeps the first 255 columns,
with `notice.geo_columns_dropped`).

- **Points**: nodes with tags. Untagged nodes are only the corners of ways.
- **Lines and areas**: ways with tags. A closed way is a Polygon when it is tagged `area=yes` or with a key that means an
  area (`building`, `landuse`, `amenity`, `leisure`, `natural`, `man_made`, …, minus line values such as
  `natural=coastline` or `man_made=pipeline`), and some values of other keys (`waterway=riverbank`, `power=substation`,
  `highway=rest_area`, …); `area=no` keeps it a line. Other ways are LineStrings: a closed `highway` is a roundabout.
- **Relations**: `type=multipolygon` and `type=boundary` relations become a Polygon or a MultiPolygon. Their `outer`
  and `inner` ways are joined end to end into rings, and each hole goes into the outer ring around it. Other relations
  (routes, turn restrictions, sites) are left out.
- **Clipped extracts**: a way or relation whose nodes or member ways aren't in the file is left out with
  `notice.osm_incomplete`, since part of a road or a lake would draw the wrong shape.
- Overpass `out geom` files, which carry node positions on the ways' `nd` elements, are read too. Objects JOSM marks as
  deleted (`action="delete"`) and old versions in history files (`visible="false"`) are skipped. The editing data
  (user, version, changeset, timestamp) is left out.

Not read: the binary `.osm.pbf` (refused with a message saying so), compressed `.osm.bz2` / `.osm.gz` until they are
unpacked, and change files (`.osc`). A file may be up to 256 MiB and 8,000,000 tags (`error.osm_too_large`).

**GeoPackage.** A `.gpkg` file (#1007, read only) is read by Filee's own read-only SQLite 3 and GeoPackage WKB reader
(`Geo/GeoPackage/SqliteFile.cs`, `GeoPackageFormat.cs`), with no SQLite or GDAL dependency.

- **Tables and layers.** Every `features` table in `gpkg_contents` is read through `gpkg_geometry_columns` and
  `gpkg_spatial_ref_sys`; `attributes` tables (without geometry) become features with null geometry so CSV and GeoJSON
  keep them. When a file has more than one readable table, each feature gets a `layer` attribute naming its source table
  (unless the table already has a `layer` column). Non-geometry BLOB columns are omitted. A layer that is a view has no
  rows of its own in the file: it is left out with `notice.gpkg_geometries_skipped` and the other layers are converted.
- **Geometries and CRS.** Standard, ISO (Z / M / ZM) and EWKB-flagged WKB are decoded in either byte order with
  envelope types 0–4; `INTEGER PRIMARY KEY` columns resolve to the B-tree rowid. Extended GeoPackage geometries
  (header flag `X=1`) and those with non-finite coordinates are left out and their features keep the attributes, noted
  with `notice.gpkg_geometries_skipped`. Each table's (and geometry's) `srs_id` is converted to WGS 84 through `GeoCrs`
  (EPSG code first, then WKT 1 definition); unsupported systems are refused (`error.geo_unsupported_crs`).
- **Limits and exclusions.** Raster tile tables (`tiles`, `2d-gridded-coverage`) are not read: a tiles-only file is
  refused with `error.gpkg_tiles_only`. Only the main `.gpkg` file is read (any `-wal` sidecar is ignored). Pages are
  read on demand with cycle detection on B-tree and overflow chains, B-tree and WKB depth capped at 32, and bounds on
  file size (2 GB), cell payload (64 MB), record header (64 KB), cells per page (16,384), columns (2,000), text value
  length (1 MiB, cut on a character boundary), rows scanned (5,000,000), values (100,000,000, missing ones included),
  features (1,000,000) and coordinates (20,000,000). Rows that add up to more than the file itself are refused as damaged.

**ECDIS routes (RTZ, IEC 61174).** `RtzFormat` reads RTZ 1.0, 1.1 and 1.2 (`http://www.cirm.org/RTZ/1/0`, `1/1`, `1/2`,
matched on `<route>` in one of those namespaces) and writes RTZ 1.0 (the version ECDIS equipment imports most widely).
On read, a route becomes a route LineString (with `gpx_type` = `route`, `name` from `routeInfo/@routeName` and per-point
names when there are at least two waypoints) plus one Point per waypoint carrying `id`, `name`, `radius` and the leg's
`geometryType` (`Loxodrome` / `Orthodrome`), inheriting defaults from `<defaultWaypoint>`; duplicate waypoint ids are
kept in file order, and `<schedules>` and `<extensions>` (such as eGlobe's route-check block) are skipped. When writing
an RTZ route to CSV, the duplicate route line is omitted so each waypoint becomes a row with `longitude` and `latitude`
columns and its attributes instead of WKT; when writing to GPX, the route becomes a `<rte>` with `<rtept>` entries
without repeating those points as loose `<wpt>` elements (a single-waypoint RTZ still writes a `<wpt>`). On write, the
first route wins; if none, the first track or line; if only points, all points in file order. When that leaves out other
features, heights, times or attributes, or joins the parts of a track, `notice.geo_rtz_one_route` says so. Output is written to a
temporary file beside the destination and moved into place on success. Limits: 64 MiB and 100,000 waypoints
(`error.rtz_too_large`); a track with more points is refused rather than silently thinned. Routes with no waypoints
(`error.geo_empty`), wrong root / namespace (`error.rtz_not_rtz`), DTDs, or out-of-range coordinates are refused.

**Coordinate systems.** Geographic systems (degrees) and the projections most projected data uses, read from a `.prj`
(ESRI or OGC WKT 1), a GeoJSON `crs` name or an EPSG code: Transverse Mercator (UTM, Gauss-Krüger, state plane, via
Krüger's series), Mercator and Web Mercator, Lambert Conformal Conic (1 and 2 parallels), Albers;
metres, feet and US survey feet. They agree with PROJ to well under a millimetre: `GeoCrsTests` checks fifteen systems against reference
positions computed with pyproj. Anything else (Lambert azimuthal, stereographic, oblique Mercator, WKT 2, geocentric,
local) is **refused with its name** (`error.geo_unsupported_crs`) rather than read as degrees. So is a projected system
whose geographic part has a prime meridian other than Greenwich or an angular unit other than degrees (ESRI's NTF Paris
Lambert zones count their longitudes from Paris in grads): the projection's formulas assume neither, and the data would
land about 170 km from where it is. Coordinates outside the Earth with no usable system (`error.geo_unknown_crs`, a CSV or
GeoJSON in metres, a Shapefile without `.prj`) are refused too.

**Datums are not shifted.** WGS 84, NAD83, ETRS89, GDA, JGD, Korea 2000, CGCS2000, RGF93, SIRGAS and every other datum on
the GRS 80 / WGS 84 ellipsoid agree within a metre or two. A datum on another ellipsoid (Bessel, Airy, Clarke,
International: Tokyo / Korean 1985, DHDN, OSGB36, ED50, NAD27, …) is converted as if it were WGS 84, which can be
tens to hundreds of metres off, and the file carries the note `notice.geo_datum_assumed`.

**Shapefile writing.**

- A Shapefile holds one kind of geometry. Mixed data becomes `name_points`, `name_lines` and `name_polygons` (each a
  full set) with the note `notice.geo_shapefile_split`. A collection is split into its members, each a record with the
  attributes repeated; features without geometry go into the first file as null shapes.
- Polygons are written clockwise, holes counter-clockwise, rings closed; Multi* geometries are one record.
- `.dbf` columns: whole numbers as `N`, other numbers as `N` with the decimals they need (15 at most, 24 wide), true /
  false as `L`, everything else as text (`C`, up to 254 bytes; longer text is cut between characters,
  `notice.geo_text_cut`). A column that mixes numbers and text is text. Field names are cut to 10 bytes, made of letters,
  digits and underscores, and made unique (`population_2020`, `population_2021` → `population`, `populati_1`,
  `notice.geo_field_names`). More than 255 columns keep the first 255 (`notice.geo_columns_dropped`). Features without
  attributes get a record-number field `FID`, since a `.dbf` needs one.
- Reading takes the text encoding from the `.cpg`, else the language driver byte of the `.dbf`, else UTF-8 if the text is
  valid UTF-8, else Korean CP949, else Windows-1252. (Chinese GBK and Korean CP949 can't be told apart without a `.cpg`.)
- The files are limited to 2 GB (`error.geo_too_large`); whole files are read into memory, a few at a time.

**Safety.** XML (KML, GPX) is read without DTDs or external entities, so a file can't read other files or expand into
gigabytes. The tree is built from `XmlReader` in `GeoXml.Load` rather than by `XDocument.Load` (whose time is quadratic
in the depth: 48 seconds for 100,000 nested levels), and elements nested more than 256 levels are refused while reading;
MultiGeometry may nest 32 levels. A document is limited to about 67 million characters and 3 million elements (a file
of tiny elements costs about 25 bytes of memory per character: 40 million characters in a 150 KB KMZ took 1.1 GB before
the element limit, and now stops at about 260 MB). A KMZ whose `.kml` is declared larger than 256 MB is refused before it is unpacked, and the unpacked bytes are
counted as they are read (`LimitedStream`), since a ZIP header can understate its size. Counts and indexes in binary
Shapefiles are checked against the record before anything is allocated, the attribute table is read only as far as there
are shapes, rings are sorted into polygons smallest outer ring first with the cancellation token honoured, nesting of
JSON, WKT and WKT definitions is limited, and every failure is a reason the user can act on: a damaged file, a system
Filee can't convert, a CSV with no coordinates (`error.geo_*` in the language files). Nothing is written when a
conversion fails.

Tests: `GeoFormatTests`, `GeoShapefileTests`, `GeoCrsTests`, `GeoHostileInputTests`, `GeoZipTests`, `GeoPackageTests` and
`GeoRobustnessTests` in `tests/Filee.Engines.Tests`. The Shapefiles in `tests/Filee.Engines.Tests/Geo` were written by
GDAL (synthetic data; `Geo/make-test-geo.py` recreates them), so Filee's reader and writer are not only checked against
each other. Everything else is written in the tests: `GeoBuilders.cs` has GeoJSON, KML and GPX text and a Shapefile and
dBASE builder that follows the ESRI specification for the cases GDAL won't write, and the Shapefiles Filee writes are
parsed in the tests from the specification, not read back with the engine. `GeoRobustnessTests` reads every file
truncated at several lengths and with random bytes changed; `GeoHostileInputTests` keeps each input that once crashed the
process, took minutes or used gigabytes.

GeoTIFF rasters can be read into stretched pictures, colour-mapped single-band PNG previews, and split or stacked
losslessly by band (`Magick/GeoTiff.cs`, `Magick/RasterColouring.cs`, `Magick/GeoTiffBands.cs`). Not here yet:
GeoPackage raster tiles, zipped Shapefiles as input, datum shifts, more projections.

## HWPX reader

`Hwp/Hwpx/HwpxReader*.cs` is the inverse of the writer: it reads an HWPX package into the same document model, so
HWPX (and HWP, which rhwp turns into HWPX first) can be written as DOCX, HTML or EPUB without Hancom Office or
LibreOffice. It reads files saved by 한글, by rhwp's `export-hwpx` and by Filee itself:

- elements are matched by local name (any prefix or namespace version); `hp:switch` takes the `hp:case` for
  HwpUnitChar / 2016 paragraphs, else `hp:default`, whose lengths 한글 doubles (as are margins and tab stops
  outside a switch in older files); every `…IDRef` is resolved through `header.xml`;
- sections in spine order with page size (`landscape="NARROWLY"` turns the portrait sheet), margins, gutter,
  columns (also changing mid-section), hidden first header/footer, start page (`startNum`, `hp:newNum`);
- headers and footers (both / odd / even pages) with page numbers and counts; an automatic page number
  (`hp:pageNum`, e.g. "- 1 -" at the bottom centre) becomes a footer or header paragraph;
- paragraph shapes (alignment, indents with 한글's hanging-indent convention, spacing, line spacing kinds, tab stops,
  keep options, page break before) and complete character shapes (fonts per language, size, bold/italic,
  underline, strikeout, colour, shade, highlighter `hp:markpen`, super/subscript, letter spacing);
- outline paragraphs (개요) as headings, numbered with the section's outline numbering when it shows numbers;
  numberings and bullets as lists; tabs, line breaks, non-breaking/fixed-width spaces, soft hyphens; tracked
  deletions are left out;
- hyperlinks (HYPERLINK fields, also across paragraphs; `?name` = bookmark), bookmarks, other fields as their
  text, footnotes and endnotes (without 한글's number), equations as their script text;
- tables with spans, column widths, row heights, header rows, borders and fills (`borderFill`), cell padding,
  vertical alignment, captions and nested tables; a table splits the paragraph that holds it;
- pictures from `BinData` (inline, or floating with `hp:pos` offsets, alignment and wrapping), rectangles,
  ellipses and lines with outline and solid / gradient fill, text boxes (`hp:drawText`), groups.

Not kept (the model has no place for them; skipped and counted by the `Read(path, media, skipped)` overload):
OLE objects, charts, video, form controls, text art (its text is kept), arcs / polygons / curves without text,
master pages, memos, character ratio, relative size and offset, paragraph borders, picture cropping and rotation.
Password-protected (encrypted) HWPX and DRM-wrapped files stop with a clear error.

## E-books

The built-in e-book engine (`src/Filee.Engines/Ebooks`) reads books into the same document model as the HWPX
writer, so every e-book also reaches HWPX, PDF and images. The document model is written back out by
`XhtmlWriter` (EPUB chapters, HTMLZ, single-page HTML), `PlainTextWriter`, `MarkdownWriter` and `Fb2Writer`.

- **EPUB 2 / 3**: container.xml → OPF → spine; each chapter is read by the HTML reader and starts a new page, links
  between chapters become links to bookmarks, pictures come from the package, title / authors / language / cover
  from the metadata. A book (EPUB, HTMLZ, TXTZ) is unpacked with at most 100,000 entries, 1 GB per entry and 2 GB
  in all, checked while unpacking; past that it is refused.
- **EPUB output** is EPUB 3 with an NCX for older readers: `mimetype` first and stored, a navigation document from
  the headings, chapters split at level-1 headings and page breaks, one style sheet, pictures in formats every
  reader shows (others become JPEG / PNG), a cover page for covers the content does not show.
- **MOBI / AZW / AZW3 / PRC** (`Ebooks/Mobi`, written from the MobileRead wiki's format description): PalmDB
  records, MOBI header and EXTH metadata, PalmDOC (LZ77) and HUFF/CDIC compression, MOBI 6 `filepos` links and
  `recindex` pictures, KF8 text rebuilt from the skeleton and fragment indexes with `kindle:pos` / `kindle:embed` /
  `kindle:flow` references resolved, and plain PalmDOC (TEXtREAd) books. **AZW4** (Print Replica) gives back its PDF.
- **FB2**: nested sections become headings, poems / epigraphs / citations / tables are kept, note links become
  footnotes, pictures come from the base64 binaries; the XML declaration's encoding (often windows-1251) is used.
  FB2 output nests sections by heading level.
- **HTMLZ / TXTZ** (calibre's zipped formats) are read and written, with their `metadata.opf`.
- **KEPUB** (Kobo, `Ebooks/Kepub.cs`, written from the format's public descriptions): EPUB → KEPUB copies the book
  and changes only the XHTML documents of the spine. Every sentence becomes `<span class="koboSpan"
  id="kobo.P.S">` (P counts the block elements of the chapter, S the sentences in it; a sentence ends at . ! ? …
  followed by a space, or at the full-width 。！？), every picture gets a span of its own, and the body's content
  is wrapped in `<div id="book-columns"><div id="book-inner">`. Scripts, styles, SVG and MathML are left alone; a
  chapter that isn't well-formed XML (after HTML entities such as `&nbsp;` became character references) is copied
  unchanged. Files are named `name.kepub.epub`, which tells Kobo devices to use their KEPUB reader. Other formats
  reach KEPUB through EPUB (Markdown → EPUB → KEPUB); KEPUB → EPUB removes the markup again, and a KEPUB is read
  like any EPUB.
- **Comics**: CBZ, CBR, CB7, CBT and CBC (a ZIP of CBZ files) are opened with SharpCompress; pages are sorted
  naturally ("page2" before "page10"). → PDF has one page per picture sized like the picture (JPEGs are embedded
  as they are), → EPUB is fixed-layout, → CBZ repacks. PDF → CBZ renders the pages with PDFium at the preset DPI.
  ZIP → CBZ and RAR → CBR copy the archive byte for byte under the comic extension (#1482), only as a route of their
  own (`DirectOnly`); an archive with no picture or a password-protected entry is refused. Filee never writes RAR.
- Books with DRM (Adobe, Apple, Kindle) are refused with a clear message; Filee does not remove DRM. KFX and
  Topaz books are recognised and refused too.

## Calibre

calibre's `ebook-convert` (GPL-3.0) is an optional download for the formats Filee does not read or write itself:
LIT, LRF, CHM, PDB, PML, RB, SNB, TCR and OEB → EPUB, and EPUB → MOBI, AZW3, LIT, LRF, PDB, PML, RB, SNB and TCR.
EPUB is the hub, so for example FB2 → AZW3 is FB2 → EPUB (built in) → AZW3 (calibre). Its edges cost 20, so
built-in routes always win where they exist.

calibre also makes PDFs of EPUB, MOBI, AZW3, AZW, PRC, FB2, HTMLZ, TXTZ and the formats only it reads (one
`ebook-convert` run: A4 with `--paper-size a4`, page numbers with `--pdf-page-numbers`, calibre's margins and font
sizes; the built-in route ignores the preset's PDF options too). For long books it is much faster than the built-in
route, HWPX writer → rhwp (a 640-page novel: about a minute against some 48 minutes, #127), but the built-in route
stays the default so results don't change under users. The PDF edges cost 23: in the default engine order the
built-in route costs 31 (HWPX writer 10 + 8, rhwp 10 + 3) and calibre 23 + 9, so the built-in route wins by one; once
the user moves calibre above the HWPX writer in Settings → *Engines*, calibre costs at most 31 and the built-in route
at least 32. LIT, LRF and the other formats only calibre reads go straight to PDF instead of calibre → EPUB → HWPX
writer → rhwp. When rhwp runs out of time and calibre is installed, the error says to rank calibre higher; Filee
never switches engines by itself.

- The pinned `calibre-64bit-<version>.msi` from download.calibre-ebook.com is unpacked like LibreOffice; the folder
  with `ebook-convert.exe` becomes `engines/calibre`.
- On macOS the pinned calibre needs macOS 14 (`minimumMacOS` in engines.json). Filee runs on macOS 13, where the
  download isn't offered; Settings → *Engines* points to calibre 7.26, the last version for macOS 13, as the user's
  own copy.
- Each run gets its own configuration, cache and temp folders in the job's work directory
  (`CALIBRE_CONFIG_DIRECTORY`, ...), so a calibre the user installed is never read or changed; messages are
  English (`CALIBRE_OVERRIDE_LANG`) and progress comes from its "34% ..." lines.

## WeasyPrint

WeasyPrint (BSD-3-Clause, `Text/WeasyPrintConverter.cs`) is an optional download that makes PDFs of HTML the way a
browser prints it, with Pango and HarfBuzz: headings, tables, bold, links, and Arabic, Hebrew or Indic text shaped and
in the right order. The built-in route (HWPX writer → rhwp) keeps structure only and draws unshaped text (#1403).

- **Download**: Windows only for now, WeasyPrint's own "onedir" build (`weasyprint-windows-onedir.zip`, pinned in
  `engines.json`): `weasyprint.exe` with an `_internal` folder holding Python, Pango, HarfBuzz, Fontconfig, ... The
  folder with `weasyprint.exe` becomes `engines/weasyprint`, with WeasyPrint's `LICENSE` moved into it. It is found only
  as Filee's download or a copy the user picked in Settings → *Engines*, never on the PATH, so the Engines page doesn't
  report one found there either (`EngineEnvironment.NeverFromSystem`). Linux and macOS follow in a separate change once
  WeasyPrint publishes a self-contained build for them; until then they keep the routes below.
- **Routes**: one edge, HTML → PDF, cost 1, used only in routes that start from HTML, Markdown, EML, MSG or MHTML
  (`ConversionEdge.Sources`). So a page goes straight to WeasyPrint, Markdown through Markdig's page (Markdown → HTML
  → PDF, 9 + 10 at the end of the engine order) and an e-mail or a saved web page through its page (19 + 10), all
  cheaper than the built-in route (31) and LibreOffice (37). A Word document, an e-book or a PDF never goes through a
  page to reach it. Without WeasyPrint installed the edge isn't planned and every route stays as it was. → PNG, JPG,
  ... of such a file go through WeasyPrint's PDF and PDFium. A source with text that needs shaping takes it too: the
  edge isn't `Unshaped`.
- **Locked down**: WeasyPrint gets a copy of the page (`WeasyPrintConverter.PreparePage`, the HTML rule of
  `LinkedContent`): pictures inside the document's own folder (or the Markdown file's or e-mail's, for a page made
  from it; `DocumentFiles.cs`) become `data:` URIs, SVG included; every other picture, frame, object, embed, `<base>`,
  `<link>` style sheet, `@import` and CSS `url()` address is taken out, except references to the page's own elements
  (`#id`: an inline SVG's `<use href="#icon">`, a gradient's `xlink:href`, `fill: url(#g)`), which WeasyPrint resolves
  within the page. It then runs with `--allowed-protocols data`,
  so whatever the copy still names (a relative or absolute path, a `file:`, `http:` or `https:` address, an
  attachment link, a CSS `image-set()` string the copy didn't recognise) is refused by WeasyPrint itself: no local
  file outside the document is read and no address is contacted. Removing first and refusing second means a
  reference the HTML rewrite misses still loads nothing, and one WeasyPrint would refuse anyway doesn't leave an error
  per picture in its output. Tests: `WeasyPrintTests` (the page prepared without WeasyPrint, and the PDF with it).
- **Options**: `--presentational-hints` (an e-mail's `width`, `bgcolor`, ...) and `--verbose`, whose "Step 5 -
  Creating layout - Page 12" lines drive the progress bar and the stall watch. Page size and margins come from the
  page's CSS, else A4 (WeasyPrint's default). Pictures embedded in one page are limited to 256 MB in all, like for
  LibreOffice.
- **Time**: WeasyPrint may run as long as it keeps printing lines, but is stopped after 5 minutes without one
  (`error.engine_stalled`) and after 30 minutes in all. Cancelling stops it at once. Two run at the same time.

## HWP ↔ HWPX

rhwp converts between the two 한글 formats without Hancom Office (`export-hwpx` and `convert`). Anything → HWP goes
through the HWPX writer and then rhwp.

For HWP / HWPX → PDF, rhwp renders a copy of the HWPX (an HWP is exported with `export-hwpx` first) when Filee has to
change something for it (`Hwp/RhwpInput.cs`): fonts that are installed, the laid-out size of boxes sized relative to
the column, spaced equation commands, and, in an HWPX exported from an HWP (rhwp's `META-INF/rhwp-hwp5-origin`
marker), the stored line of a cell paragraph that holds only a floating table moved up to the paragraph's top, so the
table is not drawn over the paragraphs below it (#49). Paragraphs without stored lines (Word equations written by the
HWPX writer) get room for their equations: rhwp puts a line's baseline at 85 % of its tallest equation and the
equation's own baseline on it, so a fraction, matrix or sum hangs below the line; that overhang is added as space
after the paragraph (#143).

An HWPX with text that needs shaping (Arabic, Hindi, Thai, ...) goes to LibreOffice with H2Orestart instead, like the
documents above; an HWP is not scanned and stays with rhwp.

rhwp renders text slowly: about 1 s per KB of section XML, some 4 s per page of a novel (rhwp 0.8.7 on an
i7-1185G7, pictures cost little). So each rhwp run's time limit follows the document's text: 2 minutes + 30 minutes
per MB of unpacked `Contents/section*.xml` (an HWP counts three times its file size, its text being deflated), at most
60 minutes, after which a rhwp that hangs is stopped. The progress estimate assumes 15 minutes per MB. Cancelling
stops rhwp at once. A time-out fails with "rhwp couldn't finish this long document in time" (with calibre installed,
it suggests ranking calibre above the HWPX writer for e-books). The other engines keep fixed limits: LibreOffice 3
minutes, Ghostscript 5, Pandoc 2 and calibre 10 (it made the 640-page novel's PDF in a minute); WeasyPrint 5 minutes
without output, 30 in all.

## Archives

Folders can be packed directly as ZIP, 7Z, TAR, TAR.GZ, TAR.BZ2 or TAR.XZ. The Folders donut offers the existing
ZIP preset (one archive per folder) and One ZIP (one archive containing all selected files/folders), alongside ISO.
Other container formats can be added from the palette; single-file GZ/BZ2/XZ are not offered for folders.
Folder contents are stored under the selected folder's name, retaining Unicode names and empty directories.
7Z stages directory inputs through the same link-skipping copy used for renamed items, so nested symbolic links
and junctions cannot add files outside the selected tree. Custom folder donut layouts are preserved on upgrade.

The archive engine (`Archives/ArchiveConverter.cs`, id `archive`) uses Filee's own copy of the 7-Zip console program
(`7z.exe` + `7z.dll`, taken from the official x64 MSI with `msiexec /a` by `build/fetch-engines.ps1 -Only 7zip` and
bundled with the installer), never a 7-Zip installed on the PC. It runs as a separate process (LGPL).

| Format | Read | Write |
|---|---|---|
| ZIP, JAR, WBPZ, SKILL, ZXP, NUPKG, SNUPKG, APKS, XAPK, APKM, AAB | 7-Zip | ZIP in-process (System.IO.Compression): UTF-8 names with the language-encoding flag, times, empty folders |
| Minecraft MCPACK, MCADDON, MCWORLD, MCTEMPLATE; Modrinth MRPACK | 7-Zip (they are ZIPs) | ZIP in-process, with the marker file at the top (see below) |
| 7Z | 7-Zip | 7-Zip |
| TAR | 7-Zip | in-process (System.Formats.Tar, PAX: UTF-8 names, times) |
| TAR.GZ | 7-Zip, in two stages | in-process (PAX TAR + GZipStream) |
| TAR.BZ2, TAR.XZ | 7-Zip, in two stages | TAR in-process, compressed by 7-Zip |
| TAR.7Z, TAR.Z, TAR.ZST (TZST) | 7-Zip, in two stages | — |
| LZ, TAR.LZ (lzip) | Filee: each member rewritten as a .lzma file for 7-Zip's LZMA decoder, stopped at the size its trailer states, CRC checked | — |
| GZ, BZ2, XZ | 7-Zip | 7-Zip; one file only (from another single-file format, or "Compress into one archive" with one file) |
| LZMA, Z, ZST (Zstandard) | 7-Zip | — |
| RAR 4/5, CAB, CPIO, DEB, RPM, DMG, ISO, IMG, LHA/LZH, ARJ | 7-Zip (an RPM's payload is unpacked until the files appear) | — |
| Split archives (.001, .7z.001, .zip.001, .tar.001) | 7-Zip (combining .002, .003 … automatically) | — |
| ALZ (ALZip) | Filee: store, deflate and ALZip's bzip2 variant | — |
| EGG (ALZip) | Filee: store, deflate, bzip2, LZMA (decoded by 7-Zip); several blocks per file | — |
| GMA (Garry's Mod addon) | Filee: versions 1–3, CRCs checked, an `addon.json` written beside the files | Filee, as gmad does (see below) |
| BSP (Source engine map), its packed files | Filee copies the pakfile lump (a ZIP) out, 7-Zip unpacks it | — |
| VPK (Valve pak) | Filee: versions 1 and 2, `_dir.vpk` with its `_000.vpk` … parts, CRCs checked; a PS Vita `.vpk` (a ZIP) by 7-Zip | — |
| MSI (Windows Installer) | Filee reads the package's tables (real names and folders), 7-Zip unpacks its CABs; nothing is run | — |

- **Extract** (target `folder`): the archive is unpacked into a hidden folder next to the result and moved into place
  when complete. When the archive holds exactly one top folder, its content becomes the result folder (`photos.zip`
  with `photos/…` gives `photos/…`, not `photos/photos/…`). Name conflicts follow the preset: `name (2)`, overwrite
  (files are merged into the existing folder; refused before anything moves when that folder, or any folder in it that
  would receive files, is a link or junction) or skip.
- **Archive → archive** unpacks into the job's temp folder and packs everything into the target. `Preset.Archive.Level`
  maps to Store / Fastest / Optimal / SmallestSize in-process and to 7-Zip's `-mx0/1/5/9`.
- **Game packs** (#824, #898, the Games field): Minecraft and Modrinth read a marker file at the top of the ZIP
  (`manifest.json` in a pack, `level.dat` in a world or template, `modrinth.index.json` in a modpack). A pack made from
  an archive or a folder whose only top folder holds the marker gets that folder's content, not the folder
  (`GamePacks.Root`); an add-on (MCADDON, several packs side by side) is packed as it is. The presets (MCPACK …
  MRPACK) are in the palette only.
- **Garry's Mod addons** (`.gma`, #1526, the Games field; `Archives/Gma.cs`, Filee's own reader): the Steam
  Workshop's format, a header (title, a JSON description with the type and tags, author, timestamp), a file list
  (names, sizes, CRC-32s) and the files one after another, ended by a CRC-32 of everything before it. Every name is
  checked before anything is written (an absolute name, a drive or a `..` stops the addon), the entries are capped at
  the archive limit and their sizes must fit inside the addon. Unpacking checks every file's CRC (0, as `gmad -nocrc`
  writes it, is not checked) and writes an `addon.json` with the title, description, type and tags, so the folder packs
  back into the same addon; the required-content list and the author are not kept (Garry's Mod uses neither). Packing
  a folder, a ZIP of one or the files dropped onto "Compress into one archive" reads `addon.json` like gmad: `title`
  (else the folder's name), `type` (else `servercontent`), `tags`, `description` and the `ignore` wildcards. Only
  files on gmad's whitelist go in (`lua/*.lua`, `materials/*.vtf`, `models/*.mdl` …, the ones Garry's Mod mounts;
  `addon.json`, `thumbs.db`, `desktop.ini`, `.git*` and `.DS_Store` never), so a `.psd` or a `readme.txt` beside them
  is left out rather than failing the addon as gmad does without `-warninvalid`; a folder with none of them is
  refused. Names are stored in lower case, sorted, with a CRC each. The type and tags are written as given (lower
  case), not checked against the Workshop's lists. The "GMA" preset is in the palette after the game packs (schema
  96), not on a donut.
- **Valve paks** (`.vpk`, #1526, the Games field; `Archives/Vpk.cs`): the archives Source engine games keep their files
  in (`hl2_textures_dir.vpk`, the content Garry's Mod mounts). The directory file holds a tree of extensions, folders
  and names; each file's content is a few preload bytes stored in the tree plus its data, which follows the tree in the
  directory file (archive index 0x7FFF) or sits in `<name>_nnn.vpk` next to it. The directory file is what unpacks;
  a data part on its own is refused with the name of its directory file, a missing part names the part. Every name is
  checked before anything is written, the tree is capped at 256 MB and the entries at the archive limit, preload bytes
  must lie inside the tree, parts are `_000` to `_999`, and each file's data must lie inside its part; the total is
  checked against the free space first. The MD5 and signature sections of version 2 are not read; every file's CRC-32
  is checked. Nothing writes VPK (Garry's Mod
  loads addons as folders or GMA). A PS Vita package has the same extension but is a ZIP: it goes to 7-Zip.
- **Source engine maps** (`.bsp`, #1526, the Games field; `Archives/Bsp.cs`): the custom textures, models and sounds
  packed into a map (by VBSP, VIDE or bspzip) are a ZIP stored as lump 40, the pakfile. Filee finds it in the lump
  directory (offset, length, version, code; Left 4 Dead 2's version, offset, length order is used when only that one
  points inside the file), copies it to the work folder and 7-Zip unpacks it, so a map extracts or converts to any
  archive like one, with the same checks as any ZIP (names leaving the folder, the entry limit, the free space). The
  lump must lie inside the map, and its copy is bounded by the lump's length. A map without packed files (an empty ZIP), a compressed pakfile lump and a Quake or GoldSrc map
  (no `VBSP`) are refused with a message saying so. The map's geometry is not read.
- **Adobe extension packages** (`.zxp`, #1382, read only like JAR): the panels and plug-ins of After Effects, Premiere
  Pro, Photoshop and the other Creative Cloud apps are signed ZIPs (`mimetype`, the extension's files and
  `META-INF/signatures.xml`). They extract and convert to every archive target with the signature file inside.
  Nothing writes `.zxp`: Adobe's apps install only packages signed with the developer's certificate (ZXPSignCmd).
- **NuGet and Android packages** (#1465, #1464, read only like JAR): NuGet packages and symbol packages (`.nupkg`,
  `.snupkg`: the `.nuspec`, `lib/`, `[Content_Types].xml`, `_rels/`, `package/`), split-APK containers (`.apks` from
  bundletool, `.xapk` from APKPure, `.apkm` from APKMirror: `base.apk`, the `split_config.*.apk` files, a JSON or
  table of contents and any `.obb`) and Android App Bundles (`.aab`: `base/manifest/`, `base/dex/`,
  `BundleConfig.pb`) are ZIPs. They extract and convert to every archive target; the APKs inside stay APK files.
  Nothing writes these: NuGet and the Play Store take only packages their own tools build and sign, and turning a
  bundle or splits into one installable `.apk` needs it signed again, which Filee doesn't do.
- **Windows app packages** (#1521, read only): `.msix`, `.appx`, `.msixbundle` and `.appxbundle` are ZIP-based
  packages. Extract them or convert them to archive formats; packages inside a bundle remain files. The extracted
  contents are not an installer. Encrypted `.emsix` and `.eappx` packages are not supported.
- **Windows Installer packages** (`.msi`, #1960, read only): Filee reads the compound file's database tables to recover
  real file names and folder layout, and unpacks embedded or neighbouring CAB archives through 7-Zip. Nothing is run.
- **Compress into one archive** (`Archive.CombineIntoOne`, the "One ZIP" preset): `JobQueue` hands all dropped files,
  of any type and unconverted, to `IFileCombiner` (implemented by this engine). The archive is named after the first
  file with the output pattern; files with the same name become `name (2).ext`. ZIP, TAR and TAR.GZ need no 7-Zip.
- **Passwords** (#1791): an encrypted archive 7-Zip reads (ZIP, 7Z, RAR, …) throws `ArchivePasswordException`. In a
  job the user started, the app asks for the password (`WindowService.AskArchivePasswordAsync`, one window at a time)
  and tries again, asking again while it is wrong; Cancel fails the file as before, cancelling the job while it asks
  cancels the file. The folder name a failed try took is freed, so the retry unpacks into `name`, not `name (2)`, and
  Skip doesn't skip it. The password that worked is kept on the job (`ConversionJob.ArchivePassword`) and tried first
  on its next archives, then cleared when the job ends: never on the
  preset, in history, a message or the log. 7-Zip reads it from its standard input, not the command line, where other
  programs could see it. Watched folders don't ask. The CLI takes `--password <password>` (`--password -` reads it
  from the input). ALZ and EGG, which Filee reads itself, still refuse encrypted archives.
- **Safety**: every archive is listed first. Encrypted entries or archives stop with "password-protected" unless a password opens them (above); entries
  (or hard links) with `..`, a drive or a leading slash stop the job ("points outside the target folder", nothing is
  written); symbolic links are never unpacked and any link left afterwards is deleted; archives with more than
  1,000,000 entries or more data than the drive has free are refused (a listing without sizes still needs the 64 MB
  reserve); Filee's own readers also stop when data unpacks to more than the entry declares, and check CRCs.
- **Single compressed streams** (GZ, BZ2, XZ, LZMA, Z, ZST, and the first stage of TAR.GZ, TAR.BZ2, TAR.XZ, TAR.Z,
  TAR.ZST) state no size (bzip2) or one their author chose (gzip, modulo 4 GiB), so the listing can't be trusted: 7-Zip writes them
  to its standard output (`x -so`) and Filee writes the file, stopping 7-Zip and deleting what was written once it
  passes the room on the drive less a tenth of the free space ("unpacks to more than …, but only … is free").
- **Mark of the Web** (Windows): unpacked files get the archive's `Zone.Identifier` stream, so a ZIP a browser saved
  still gives SmartScreen prompts and Office's macro block once unpacked. 7-Zip copies it (`-snz`); for files Filee
  writes itself (ALZ, EGG, lzip, single streams) it is copied after unpacking (`Core/Platform/MarkOfTheWeb`). A drive
  without NTFS streams (FAT32, exFAT) gets none, and that never fails the job.
- **Not supported**: encrypted archives, split (multi-volume) ALZ and EGG, solid EGG, EGG entries compressed with
  ESTsoft's own AZO method, LZO / TAR.LZO (lzop; 7-Zip has no reader either), and writing RAR, ALZ or EGG.
- The ALZ and EGG readers are Filee's own code, written from the format descriptions of unalz (zlib licence), the
  `unalz` Rust crate, EggDotNet and unegg (MIT). ALZip's bzip2 has no `BZh` header, starts every block with `DLZ\x01`
  instead of the block magic, CRC and randomised bit, and ends with `DLZ\x02` (`Archives/Bzip2Decoder.cs`).
- Tests (`ArchiveTests.cs`) build ALZ, EGG and lzip files in code (`ArchiveBuilders.cs`, with bzip2 and LZMA streams
  written by 7-Zip) and skip the 7-Zip parts when `engines/7zip` is missing.

## ISO images

A dropped folder opens a small **Folders** donut with **ISO image**. Each selected folder creates a separate ISO,
with its contents at the disc root. The ISO preset is available in Settings > Toolbar for users to add to the
Archives donut; it is not on that donut by default. Supported archives can also be converted to ISO: Filee
safely extracts them into its temporary work folder, then writes their contents into the image.
Password-protected archives fail with a clear message.

CLI: `filee convert "path/to/folder" --to iso` or `filee convert "backup.zip" --to iso`.
LTRData DiscUtils writes ISO 9660 with Joliet (the default) or UDF 2.01 in-process. Choose the filesystem in the ISO
preset, or use `--iso-filesystem udf201` with `--to iso` in the CLI (`--iso-filesystem joliet` selects the default).
No new donut slice is added. Existing presets retain Joliet without a schema migration. Images are data discs,
not bootable clones. Archive reading still uses the existing extraction engine.

The volume label defaults to the input folder name, or the archive name without its extension (including `.tar.gz`).
A dotted folder name keeps its suffix. Names are fitted to the selected filesystem, with `FILEE` as the fallback
when no usable label remains. Each input gets its own label, independently of the output filename.
The ISO preset's **Volume label** field overrides this default; empty uses the input name. The CLI equivalent is
`--iso-label "MY_DISC"`, which overrides the preset for that command without changing the saved preset.
**Ask every time** is off by default. When enabled, the app asks for each input's label before starting the batch,
prefilled with the custom label or the fitted source name. An empty answer uses the source name. Cancelling any
label or save-location dialog starts none of the batch. Answers apply only to that conversion; the saved preset
stays unchanged. Watch folders and the CLI never open this dialog and use the saved label or source name instead.
Custom labels are validated rather than silently changed. Joliet preserves case, spaces, punctuation and BMP Unicode
within its 16-character limit, excluding control characters and `*`, `/`, `:`, `;`, `?` and backslashes. Its primary
ISO 9660 descriptor has a separate uppercase ASCII-compatible label for older readers. UDF accepts up to
30 Latin-1 characters, or 15 UTF-16 units when another character is present; a supplementary character takes two units.
UDF labels cannot contain control characters, malformed Unicode or leading/trailing whitespace.
For example: `filee convert "backup.tar.gz" --to iso --iso-filesystem udf201 --iso-label "My backup"`.
The optional label is saved with presets and can be included in shared presets; older presets need no migration.

UDF supports approximately 234 GiB per file and 8 TiB per partition. The library encodes filenames in OSTA compressed
Unicode (up to 254 bytes before the file identifier prefix); names outside its supported range are refused before replacing the
destination. Source permissions, extended attributes and per-file timestamps are not imported into UDF images.
UDF is revision 2.01 only; there are no revision, compression or boot options.

For Joliet, individual names must fit 62 UTF-16 characters, leaving room for DiscUtils' version suffix; relative disc paths
must fit 240 characters. Control characters, semicolons, backslashes, `*`, `:`, `?` and supplementary Unicode
characters are rejected clearly. Individual files must be smaller than 4 GiB. Drive roots and symbolic links/junctions
are refused for both filesystems. Joliet timestamps are clamped to 1900-2155 in the image;
source timestamps are unchanged. On Windows, a marked input file transfers Mark of the Web to either image type.

File contents are streamed, progress reports bytes written, and cancellation is checked during enumeration and
streaming. A previous destination inside the source is excluded. A new image replaces its destination only after
all expected bytes have been written; failures and cancellation preserve any previous image.

**BIN/CUE → ISO** (`Archives/CueSheet.cs`, #1680): drop a `.cue` sheet with its `.bin` beside it. The `.bin` is always
read from the cue's folder: a relative path is followed only while it stays inside it, and an absolute path (a drive, a
root or a UNC share) or one that climbs out with `..` is never opened or checked; only its file name is looked for in
the cue's folder, which also finds the file when the cue keeps an old absolute path from the ripping PC. A cue that
isn't valid UTF-8 is read in the system's ANSI code page (Windows-1252, Shift-JIS, CP949, ...). Filee accepts a single
data track in `MODE1/2048`, `MODE1/2352`, `MODE2/2352` or `MODE2/2336`, starting at `INDEX 01`, and streams the
2048-byte user data of each sector verbatim into the ISO without re-mastering. Multi-track discs (such as PlayStation 1
images with audio tracks), non-data tracks (`AUDIO`, `CDG`), Mode 2 Form 2 sectors (video or XA audio, submode bit
`0x20`), missing or truncated `.bin` files and tracks whose sector 16 lacks the ISO 9660 `CD001` signature (checked
before anything is copied) are refused. Extracting or repacking a `.cue` chains `cue → iso → …` through the existing ISO
reader. CHD and CSO are not supported.

## LibreOffice

- Each parallel worker gets its own profile under `%APPDATA%\Filee\libreoffice-profiles` (LibreOffice silently
  fails when two conversions share a profile).
- Before every start the profile's `user/registrymodifications.xcu` gets Filee's settings (`LibreOfficeProfile`): no
  macros (`MacroSecurityLevel` 3, `DisableMacrosExecution`, no trusted locations), Word and Excel VBA not executable,
  links never updated (Writer and Calc), and `BlockUntrustedRefererLinks`, which keeps LibreOffice from loading
  anything a document links to: linked pictures, files and addresses, in every application. A document with macros
  converts with the notice that they weren't run (`OfficeMacros`).
- LibreOffice gets a copy without links to content outside the document (`LinkedContent`): external relationships
  (not hyperlinks) of Office Open XML, `xlink:href` outside an OpenDocument package, picture and style sheet addresses
  of HTML other than `data:`, and RTF `INCLUDEPICTURE` fields, whose file the RTF reader loads whatever the profile
  says. A local picture outside the document never ends up in the result, and no share or address is contacted.
  An HTML page's pictures inside its own folder (the rule of `DocumentFiles.cs`) go into the copy as `data:` URIs,
  except SVG, which can link to further files. XML parts are read with the limits of `BoundedXml.cs`. Binary Office
  files (DOC, XLS, PPT) are left to the profile. Later changes to the copy (`DocxNoteMarks`) start from this copy.
  Every copy of a package is written by `PackageRepacker`, which refuses one that unpacks to over 2 GB, or to over
  twice its own size when that is more (`error.document_too_large`).
- HWP/HWPX import comes from the H2Orestart extension, which is written in Java; Filee points LibreOffice at the
  downloaded JRE (`-env:UNO_JAVA_JFW_JREHOME`).
- When LibreOffice can't load an Office Open XML or OpenDocument file ("source file could not be loaded"), Filee
  converts once more from a copy in the job folder with the same parts in a plainly written ZIP (`PackageRepacker`):
  LibreOffice 26.2 refuses some valid containers, e.g. uncompressed entries with data descriptors (Tencent Docs, #141).
- It is the only reader of rarer formats, converted to PDF and to the editable formats of their kind: DOT, Works /
  WPS Writer, WordPerfect, Lotus Word Pro, AbiWord, Apple Pages, StarWriter, ClarisWorks / AppleWorks (`.cwk`),
  MacWrite (`.mcw`), T602 (`.602`) and Pocket Word (`.psw`) (→ DOCX, ODT, FODT, OTT, DOC, RTF, TXT, HTML); WPS
  Spreadsheets (ET), Apple Numbers, StarCalc and flat ODS (`.fods`) (→ XLSX, ODS, OTS, XLS, XLT, CSV, HTML); Apple
  Keynote, WPS Presentation (DPS), StarImpress / StarDraw and flat ODP (`.fodp`) (→ PPTX, ODP, OTP, PPT);
  Publisher, CorelDRAW, Visio, CGM, ODG and flat ODG (`.fodg`) (→ ODG, SVG, PNG, EMF, WMF). The `--convert-to`
  filter follows the application that opens the file (checked against LibreOffice's filter registry): Publisher,
  CorelDRAW and Visio open in Draw, CGM in Impress, and "SDA" files in Draw (.sda) or Impress (.sdd). ClarisWorks
  files can also be spreadsheets or drawings; Filee treats them as text documents, the common case. SVG, PNG, EMF
  and WMF export the first page.
- Written only by LibreOffice: FODT (`OpenDocument Text Flat XML`), the OpenDocument templates OTT / OTS / OTP
  (`writer8_template`, `calc8_template`, `impress8_template`) and XLT (`MS Excel 97 Vorlage/Template`). XLT is read
  by the built-in spreadsheet engine like XLS.
- XLSB opens in Calc like XLS and XLSX (fallback by default, or chosen by "Spreadsheets → PDF through LibreOffice"; also to OTS, XLS, XLT): Calc never writes XLSB.
- SVG opens in Draw only for EMF, WMF and ODG; the vector engine keeps SVG → PDF and images. PDF opens in Draw
  (`draw_pdf_import`) only for SVG and ODG: Draw's SVG export draws every page of a PDF on top of each other, so Filee
  first copies the first page of the preset's page range into a PDF of its own (PDFsharp). EPS and PS reach SVG
  through Ghostscript's PDF; Draw would only show their preview picture.
- Checked with LibreOffice 26.2.6 (`LibreOfficeFormatTests`): FODT, FODS, FODP, FODG, T602 and SVG inputs, the
  template and FODT outputs, XLT read back by the spreadsheet engine, EMF / WMF headers and the one-page PDF → SVG.
  ClarisWorks, MacWrite and Pocket Word are binary formats without sample files in the repository: only their
  filters (`ClarisWorks`, `MacWrite`, `PocketWord File`, all opening in Writer) were checked in the registry.

## Pandoc

`Office/PandocConverter.cs` runs Pandoc for the markup languages Filee doesn't read itself: reStructuredText,
LaTeX, Org (`.org`), AsciiDoc (`.adoc`, `.asciidoc`), Typst (`.typ`), MediaWiki (`.mediawiki`, `.wiki`),
DocBook (`.dbk`, `.docbook`; written as DocBook 5), Jupyter notebooks (`.ipynb`), Textile (`.textile`), man pages
(`.man`) and OPML (`.opml`). Pandoc 3.12 reads and writes all of them.

- Each converts to and from Markdown, HTML, DOCX and ODT and into each other, and to RTF, EPUB and TXT. Through
  Pandoc's JSON AST they are also read by the HWPX writer, so they reach HWPX, HWP and PDF (HWPX writer → rhwp).
  There is no PDF through Pandoc itself (that would need a TeX or Typst engine).
- Edges into a markup language cost 11, one more than into Markdown, so a route with a Pandoc step in the middle
  (an e-mail's HTML → ? → RTF) stays on Markdown.
- Markdown, reStructuredText, Org, AsciiDoc, Typst, MediaWiki, Textile and notebooks → **PPTX** with Pandoc's
  PowerPoint writer (a slide per heading). These edges cost 20: with LibreOffice's cheap PPTX → PDF, Markdown → PPTX
  → PDF would otherwise beat Markdown → HWPX → PDF.
- Extensions that mean other things are not claimed: man pages only as `.man` (`.1` … `.9` are also rotated logs,
  `app.log.1`), DocBook as `.dbk` / `.docbook`, never every `.xml`.
- DocBook, man pages, OPML, Typst, HTML and LaTeX are written with `--standalone` (a root element, a `.TH` header,
  a preamble), the text formats extract pictures into `<name>_files` next to the result (Markdown with *Leave out
  pictures* gets none: a Lua filter drops them).
- Pictures are linked relative to the result (`<name>_files/media/…`; Pandoc runs in the result's folder), so both can
  be moved together. EMF and WMF pictures, common in Word documents, become PNG (ImageMagick draws metafiles on
  Windows only; elsewhere they stay).
- Pandoc runs twice, both times in its `--sandbox` (it reads nothing but the file it is given, so `\input` and
  `.. include::` stay unread): the source → JSON AST, whose pictures Filee checks (only from the source's folder,
  see *HWPX writer*), then the AST → the result, with those pictures handed over by a Lua filter. Pictures on the
  web aren't fetched.
- Markdown is GitHub-flavoured and kept free of HTML, which many Markdown editors show as code (#391). A Lua filter
  lays every table out as a pipe table: a merged cell keeps its text in its first position and leaves the cells it
  covered empty, the paragraphs and list items of a cell are joined with `<br>`, and a table without a header row
  gets its first row as the header. Pictures lose their Word size, which only an `<img>` tag could hold.

## Subtitles

`Subtitles/SubtitleConverter.cs` (engine id `subtitle`) converts text subtitles in managed code, no FFmpeg needed.
Every reader produces one cue model (`SubtitleModel.cs`: start, end and text with line breaks and SRT's own tags
`<i>`, `<b>`, `<u>`, `<font color>`), every writer takes it, so any format converts to any other and to itself (an
SRT or SAMI file in CP949 comes out as UTF-8).

| Format | Read | Written |
|---|---|---|
| SRT | numbers optional, blank lines inside cues and missing between them, `,` or `.` before the milliseconds, `{\an8}` codes dropped | UTF-8 with BOM, CRLF, tags kept |
| SBV (`.sbv`, read only) | YouTube captions: `h:mm:ss.fff,h:mm:ss.fff` timing lines with any number of decimals, plain text, blank lines inside cues and missing between them, SubViewer's `[br]` as a line break, a cue number after a blank line dropped | — |
| ASS / SSA | `Dialogue:` lines in the order of the `Format:` line; `\i \b \u \c`, bold/italic/underline styles, `\N`; drawings (`\p1`) and comments left out, shadow layers merged | ASS v4.00+ for 1920 × 1080, one "Default" style, override codes (SSA is read only) |
| WebVTT | NOTE / STYLE / REGION blocks skipped, cue settings ignored, `<i> <b> <u>`, the colour classes (`<c.yellow>`), entities; voices and timestamps dropped | UTF-8, the basic colour classes, text escaped |
| SAMI (SMI) | hand-made HTML: unquoted attributes, unclosed `<SYNC>` / `<P>`, `&nbsp` with or without `;`; of several languages (KRCC, ENCC, …) the one with the most lines | one class from the text's language (KRCC for Korean), `&nbsp;` where the screen goes blank, UTF-8 with BOM |
| LRC | `[mm:ss.xx]` (several per line), `[ti:]`, `[offset:]`, enhanced word times dropped; a line lasts until the next one | plain text, lines joined, an empty time line where the screen goes blank |
| KRC (`.krc`, read only, #1296) | KuGou Music lyrics: after the `krc1` header, zlib data behind the fixed XOR layer every KuGou file shares (packing, no key or account), unpacked to at most 16 MB of text. One cue per `[start,duration]` line (milliseconds), so it lasts as long as the file says; the word times (`<offset,duration,0>`) are dropped. `[ti:]` and `[offset:]` as in LRC; other tags, and the translations in `[language:]`, are skipped. A file without the header, or whose packed text doesn't unpack, fails with a clear message | — |
| TTML / DFXP | TTML 1 and the 2006 DFXP namespace; times relative to their parents; clock, frames (`ttp:frameRate`), ticks and offset times; spans and referenced styles | TTML 1 with a bottom region and tts: spans |
| MicroDVD (.sub) | `{frame}{frame}text` with the rate of a `{1}{1}25` first line (else 23.976), `\|` between lines, `{y:i}` / `{c:$BBGGRR}`; VobSub `.sub` (pictures, read through their `.idx`) and SubViewer fail with a clear message | 23.976 fps, first line states it, plain text, `{Y:i}` for all-italic cues |
| SCC | CEA-608 caption channel 1: pop-on, paint-on and roll-up captions, row preambles, italics, special and extended characters, doubled control codes, drop-frame time codes | — |
| TXT | — | the spoken text only (#1274): a line per cue with its lines joined, no times or styles, a line the same as the one before left out; UTF-8 with BOM, CRLF. Only straight from a subtitle file, never from a video's subtitle track |

- **Encodings**: a byte order mark (UTF-8, UTF-16) or valid UTF-8 decide first, then a `charset=` / `encoding=` the
  file declares. Otherwise CP949 when the bytes are CP949 pairs, most of them Hangul syllables of KS X 1001 and hardly
  any with a lead byte above C8 (Chinese GBK text uses those for many common characters), then the PC's code page on
  Chinese or Japanese Windows, else the Western one (Windows-1252 on Korean Windows). Everything is written as UTF-8.
- Cues without an end (LRC, the last SAMI line, an unterminated SCC caption) last 4 seconds; empty cues are dropped.
- Not kept: positions and alignment, fonts and sizes, karaoke timing, ASS animations, WebVTT regions and voices.
- Tests (`SubtitleTests.cs`) write every input in code, CP949 and GBK bytes included.

## DjVu

Not supported: DjVuLibre (GPL) has no pinned, redistributable Windows build in an archive the installer can unpack.
The official Windows release is an NSIS installer (`DjVuLibre-3.5.29_DjView-4.12_Setup.exe` on SourceForge), which
would have to be run (a system install) or unpacked with 7-Zip; MSYS2's packages are `.pkg.tar.zst` archives with
five dependency packages. A DjVu engine needs a zip of `ddjvu.exe` / `djvutxt.exe` and their DLLs published for
Filee (with the GPL source offer), then an `engines.json` component and an optional package.

## FFmpeg

`Media/FfmpegConverter.cs` converts every video format to every video format, to animated GIF or APNG, to a still PNG
frame or a folder of every frame, to every audio format (the sound track) and to SRT, ASS and WebVTT (the subtitles);
every audio format to every audio format; and GIF, APNG and PNG to MP4, WEBM and MOV.
Same-format edges exist too, so "MP4 720p" works on MP4 files and "MP3 128k" on MP3 files.
Raw H.265 and H.264 camera streams (`.h265`, `.265`, `.hevc`, `.h264`, `.264`, read only, #301) are Annex B elementary
streams without a container: FFmpeg reports them as format `hevc` / `h264` (`MediaInfo.RawStream`). They are always
encoded, never copied, because their frames carry no timestamps (a copy into MP4 had non-monotonic DTS). A stream
without timing information is read at FFmpeg's default 25 fps, so a camera that recorded at another rate plays faster
or slower; its frames are all kept.
CRI USM (`.usm`, read only, #485), the video of many games' cutscenes, is read by FFmpeg's `usm` demuxer and goes to
every video and audio target like the other read-only containers. Encrypted USM files (common in recent games) can't
be read and fail with FFmpeg's error.
A self-contained `.m4s` (read only, #354), a fragmented MP4 that starts with `ftyp` + `moov` and then holds
`styp` / `sidx` / `moof` / `mdat` fragments (GPAC and some downloaders save them), is read by FFmpeg's mp4 demuxer
and goes to every video and audio target. A DASH media segment, whose top-level boxes reach a `moof` before any
`moov`, plays only with a separate init segment; Filee refuses it before FFmpeg runs, with its own message
(`error.m4s_needs_init`), instead of FFmpeg's demuxer error.
Dahua DVR / NVR recordings (`.dav`, read only, #594) are read by FFmpeg's `dhav` demuxer, which finds them by the
`DHAV` chunks they are made of, and go to every video and audio target. Their H.264 / H.265 video is copied where
the target and preset allow it (`CanCopyVideo`), like any other container's; G.711 sound is encoded for targets that
can't hold it. The chunks carry the camera's wall-clock time, so FFmpeg reports the recording date as the start time;
the output starts at zero.
Every action that hands FFmpeg a file (convert, caption, Live / Motion Photo, Merge videos, the Cut a clip editor, size
estimates) asks `Media/MediaInput.cs` what to give it: the path, or for the two cases below a `concat:` or `subfile`
input. Merge videos' concat list allows those protocols (`-protocol_whitelist`), which its demuxer refuses by default.
Hikvision camera and NVR recordings are MPEG program streams with H.264 / H.265 video and G.711 sound, whatever their
extension; FFmpeg's mpeg demuxer reads them by their content, so they go to every video and audio target as their
format (usually MP4) is read. Exports from iVMS-4200 and the NVR (`.mp4`, sometimes `.264`) start with a 40-byte
`IMKH` header, which makes FFmpeg read the stream map's type 0x91 as G.711 mu-law. The recordings on a camera's SD
card or a NAS (`hiv00000.mp4`, indexed by `index00.bin`) are the same stream without the header: FFmpeg then takes
mu-law sound for MP2 and fails. When a video file starts with a pack header and a stream map in its first 256 KB lists
mu-law sound (`Media/HikvisionStream.cs`, which reads only four bytes of any other file), Filee gives FFmpeg
`concat:<header>|<file>`, a 40-byte `IMKH` header written to the job's work folder (to a `media` folder in Filee's
work folder, `WorkFolders.Root`, for the Cut a clip editor) followed by the recording, which is not copied. Sound
files and pictures aren't looked into. A damaged stream map leaves the file to FFmpeg as it is. Old `4HKH` `.264`
files (Hikvision's own frame format) and recordings made with stream encryption on can't be read and fail with
FFmpeg's error.
Wisenet WAVE / Nx Witness exports (`.nov`, read only) are layout files written by Network Optix's client: named
streams (a NUL-terminated name, then the data) and an index of where each starts, after them with a 20-byte footer
(version 2) or before them (version 1), as `nx_open`'s `layout_file_info.h` (MPL-2.0) describes. Each camera's
recording is a Matroska stream named `<camera id>_<start ms>.mkv`; `Media/NovExport.cs` reads the index and gives
FFmpeg the largest recording through the `subfile` protocol, so nothing is copied, and it goes to every video and audio
target. An export of several cameras, or of one camera with gaps, converts only that largest recording and says so
(`notice.nov_recordings_left_out`). A
password-protected export is encrypted (AES-256, keyed by the password) and refused (`error.nov_password`), as is one
without a recording (`error.nov_no_video`); a damaged index throws `InvalidDataException`, checked against the file's
size before anything is allocated. The `.exe` export is the client's player with the same streams appended: it stays a
Windows program (`.exe` is read for its icon) and is never run.
DVD-Video disc images (`.iso`, refs #1606) and DVD-Video folders (`.ifo` / `VIDEO_TS`, #2173) go to every video and
audio target (never further: no route from a disc to pictures or documents, `DirectOnly`), besides `.iso` unpacking as
an archive. FFmpeg's `dvdvideo` demuxer (libdvdnav and libdvdread) plays a title as a player does: the video, every
audio track and every subtitle track (DVD subtitles are pictures, kept by MKV or read with OCR into SRT / TXT, see *Text recognition (OCR)*) with their languages, the chapters and
the real playing time, reading the VOBs in place without copying them. Left alone it plays title 1, often a warning or
a trailer, so `Media/DvdVideoIso.cs` picks the longest title (or the longest title in title set `nn` when `VTS_nn_0.IFO`
is dropped) from the disc's IFO files (the title table of `VIDEO_TS.IFO`, the program chain of each title in
`VTS_nn_0.IFO`), read from an ISO's ISO 9660 file system (every DVD-Video disc has one beside its UDF one) or straight
from the IFO's folder on disk (case-insensitive on every OS). `MediaInput.For` gives it as a `dvdvideo:<title>:<path>`
marker (`<path>` is the `.iso` or the `VIDEO_TS` folder) that `MediaInput.Arguments` turns into
`-f dvdvideo -title N -i <path>` wherever FFmpeg and ffprobe run. Other titles of a minute or more are left out and the
user is told (`notice.dvd_titles_left_out`). On the command line, a `VIDEO_TS` folder (or a copied disc folder whose only content
is `VIDEO_TS`) given for a video or audio target resolves to its `VIDEO_TS.IFO`; in the app the IFO is dropped, and a
dropped folder stays a folder so folder presets (ISO, ZIP, …) keep working. Selecting several files of one `VIDEO_TS` folder collapses them to a
single IFO (`DvdVideoFolders`) so the disc converts once; archive presets and "Copy to folder" take every file. "Move the
original to the Trash" leaves a DVD folder alone, as its IFO is only the index. Dropped on a video or audio slot in the app, a disc first
opens "Choose the DVD title" (`AskDvdWindow`, `AskedDvd`): the titles from the IFO files (a number typed picks one),
the default title chosen, and the title's tracks read by ffprobe, all ticked (subtitles only for MKV, the one target
that holds DVD subtitles). The choice travels with the preset copy as `MediaOptions.Dvd`: the title goes to `-title`,
`DvdVideoIso.Keep` drops the unticked tracks from what is mapped. Refused: an image or folder without a valid
`VIDEO_TS` title (`error.iso_no_dvd_video`, a non-DVD ISO still extracts), a disc whose video packs carry the PES
scrambling bits, a straight copy of a CSS-protected disc (`error.dvd_scrambled`: Filee doesn't break copy protection,
even where the FFmpeg build could), and an FFmpeg without the demuxer (`error.dvd_needs_dvdvideo`): gyan.dev's full
build (Windows) and BtbN's GPL builds (Linux) have it, Homebrew's FFmpeg does not. Directories and IFO files are read
with their sizes checked and capped at 4 MiB.
A DVD in the drive (#1606) is the root of a mounted optical disc (`DriveInfo`, `DriveType.CDRom`: a DVD drive with a
disc in, a mounted disc image) that holds `VIDEO_TS\VIDEO_TS.IFO`, whatever else lies beside it (`autorun.inf`, icons, a
PC folder; a folder on a hard disk with other files beside `VIDEO_TS` is still not taken for a disc).
`DvdVideoFolders.DiscIfo` turns it into its `VIDEO_TS.IFO`: on the command line like a DVD folder, and in the app when
the drive itself is dropped, where the donut opens as for the IFO and its video and sound slots convert the IFO
(`RadialController.SourcesFor`); `--to iso` or `--to zip` on the command line still takes the whole disc. FFmpeg reads
the disc's `VIDEO_TS` folder as for a copy on disk. The film is named after the disc's volume label (Windows reads it
from the disc; Linux and macOS mount the disc in a folder named after it), not "VIDEO_TS", in the "Choose the DVD title"
window too, and as the disc can't be written, "next to the source" means Downloads in the app and the current folder on
the command line (`DvdVideoFolders.ForDiscs`, `OutputRule.SourceNames` and `SourceFolders`, set per job, never saved);
a custom folder or "Ask every time" is used as set. A drive refuses the scrambled sectors of a CSS disc to a program
that hasn't unlocked it, so on a disc in the drive a read error on the film's first VOB is taken as copy protection
(`error.dvd_scrambled`), the same refusal as for a scrambled copy; on a hard disk a read error is still one.
Bink videos (`.bik`, read only, #751), the cutscene format of many games, are read by FFmpeg's `bink` demuxer and
decoder and go to every video and audio target. FFmpeg has no Bink encoder, so nothing writes `.bik`.
FLIC animations (`.flc` and `.fli`, read only, #940), from Autodesk Animator and Animator Pro and the cutscenes of DOS
games, are read by FFmpeg's `flic` demuxer and decoder (8-bit palette pictures, no sound) and go to GIF, every video
target and PNG frames. FFmpeg has no FLIC encoder, so nothing writes them.
A Video CD's `MPEGAV/AVSEQ01.DAT` (MPEG-1 in a RIFF/CDXA wrapper) counts as MPEG: `.dat` is an extension of that
format, and FFmpeg reads what the file holds, so a `.dat` with no video in it fails instead of making a file.
Satellite receivers save their recordings as `.trp` (#1649), an MPEG transport stream under another name: `.trp` is
an extension of TS, so it goes to every target a `.ts` goes to, with no renaming. TS output is still written as `.ts`.

- The download is the gyan.dev **9.1 "full_build-shared"** Windows build (GPL-3.0, run as a separate program).
  It is smaller than the "essentials" build (100 vs 115 MB download, 272 vs 329 MB on disk, because ffmpeg.exe and
  ffprobe.exe share their libraries) and has a superset of its encoders. It links only Windows system DLLs; GPU
  and Vulkan libraries are loaded only if present. Being over 60 MB, it is offered but not ticked on first run.
- The Cut a clip window's preview plays its sound through `ffplay` when it sits next to Filee's FFmpeg (the gyan.dev
  build has it); without it, the preview plays silently. Nothing else uses ffplay.
- Crop video (#830) cuts the frame with the `crop` filter, to a ratio or to the box `cropdetect` finds inside the black
  bars (`Media/MediaEncoding.Crop.cs`); the video is encoded again in its own format and the sound copied.
- Container and codecs per target (`Media/MediaEncoding.cs`, every encoder checked with `ffmpeg -encoders`):

  | Target | Written as |
  |---|---|
  | MP4, M4V, MOV, MKV, FLV, TS, M2TS, 3GP, 3G2 | H.264 (x264, preset medium, yuv420p) + AAC; MP4/M4V/MOV/3GP/3G2 with the index at the front (`+faststart`) |
  | WEBM | VP9 (constant quality, speed 4, row multithreading) + Opus |
  | AVI | MPEG-4 part 2 tagged XVID + CBR MP3 |
  | WMV | WMV 8 (wmv2) + WMA 2 |
  | MPG | MPEG-2 program stream: MPEG-2 video + MP2 |
  | VOB | DVD-Video: 720×480 at 29.97 fps (NTSC) or 720×576 at 25 fps (PAL, for 25/50 fps sources), letterboxed into 4:3 or 16:9, AC-3 at 48 kHz, DVD mux rate |
  | OGV | Theora + Vorbis |
  | DV | DV25 with the same NTSC/PAL frames as VOB, 48 kHz stereo PCM |
  | MXF | OP1a with long-GOP MPEG-2 + 48 kHz PCM |
  | Y4M | YUV4MPEG2 raw 8-bit 4:2:0 frames (`rawvideo`, `yuv420p`), video only |
  | IVF | VP9 (constant quality, speed 4, row multithreading), video only |
  | NUT | FFV1 lossless video (the source's pixel format where FFV1 supports it; 8-bit 4:2:0 for 32-bit float without alpha, edited clips, animated pictures and a transparent WebM) + 16-bit PCM audio |
  | GIF | two passes: palettegen over the whole clip, then paletteuse; 15/12/10 fps and at most 640/480/320 px wide (High/Balanced/Small); *Playback speed* adds `setpts=PTS/<speed>` before the frame rate |
  | APNG | one pass with the `apng` encoder (24-bit RGB, mixed prediction) and muxer, looping; the same frame rates, widths and playback speed as GIF |
  | MP4, M4V, MKV with *Video codec* HEVC · MOV with HEVC | x265 (preset medium, `hvc1` tag in MP4/M4V/MOV) + AAC |
  | MP4, M4V, MKV, WEBM with *Video codec* AV1 | SVT-AV1 (preset 8), or libaom-av1 (cpu-used 6, row multithreading) with an FFmpeg that lacks SVT-AV1 |
  | MOV with *Video codec* HAP, HAP Alpha or HAP Q | Vidvox HAP (`-c:v hap -format hap` / `hap_alpha` / `hap_q`, `rgba`, frames scaled to multiples of 4) + 16-bit PCM (`pcm_s16le`) |
  | MP3 · M4A/M4B/M4R · AAC · OGG · OPUS · WEBA · MKA · WMA · MP2 · AC3 · E-AC3 · AMR | LAME VBR (V0/V2/V5) or CBR · AAC, or ALAC with *Audio codec* ALAC (M4R: always AAC, see below) · AAC (ADTS) · Vorbis · Opus · Opus · Opus · WMA 2 · MP2 · AC-3 · E-AC-3 · AMR-NB 12.2k (8 kHz mono) |
  | WAV · W64 · AIFF · AU · CAF · VOC · FLAC · WV · TTA | 16-bit PCM (WAV and W64: 8/16/24/32-bit or 32-bit float; WAV switches to RF64 over 4 GB, Sony Wave64 has no limit) · FLAC · WavPack (lossless) · TTA |
  | SRT · ASS · VTT (from video) | the video's first text subtitle track, copied when it already is that format, else converted by FFmpeg |

  **M4R (iPhone ringtone, #1291).** AAC in the M4A container (`-f ipod`, `+faststart`) with the `.m4r` extension, which is what iOS looks for. It is always encoded, never stream-copied, so the cut is exact. The ringtone window is the preset's `RingtoneStart` and `RingtoneLength` (the editor's *Ringtone start* and *Ringtone length*; defaults 0 s and 30 s): `-ss` before the input and `-t` after it, at most 40 s (`MediaOptions.RingtoneWindow`). A length that goes past the end of the sound is cut there, and a start past the end moves back so the ringtone keeps its length and ends where the sound ends. When the ringtone is only a part of the sound, the result carries the note `notice.ringtone_cut`. The built-in *iPhone ringtone* preset is in the palette only (no donut slot). With `MediaOptions.AskRingtonePart` (on in the built-in preset; the editor's *Ask for the part every time*), dropping sounds on the preset opens the Cut a clip window in ringtone mode (`AskedRingtone`, `WindowService.ShowRingtoneWindow`): its Save starts the ordinary M4R conversion with `RingtoneStart` and `RingtoneLength` set to the chosen part (a copy of the preset; the saved one is left alone).

  **Cut a clip on sounds (#1291) and A2 music playlists (#1432).** The clip tool also takes sound files (`ClipTool.CanCut`: video or audio whose clip is one FFmpeg step). A sound's clip keeps its format where FFmpeg writes it, else MP3. `FfmpegConverter.CutSoundClipAsync` runs `MediaEncoding.ClipSoundArguments`: the same graph as a video clip with `video:false` (pieces, volume, speed, fades, music), always encoded, 48 kHz stereo, cover art kept for formats that carry it. `VideoFrames.ProbeAsync` reports a sound as a `VideoSummary` with no picture (`HasPicture` false), and `ClipPreview.PlayAsync` plays it with `onFrame([], 0, 0, seconds)`. On A2, one or more songs (`ClipMusic.Songs`) play back to back under the clip (volume, offset, fade-in/out and *Loop music* apply to the whole list): multiple songs are resampled to 48 kHz stereo and concatenated via `MediaJoining.ConcatMusicNodes`, and when *Loop music* repeats a multi-song list past its end, `MediaEncoding.PlanClipMusic` / `FfmpegConverter.PrepareClipMusicAsync` first writes one lossless FLAC via `MediaJoining.PrepareMusic` and repeats it with `-stream_loop -1`.

  Read only (FFmpeg's decoders): APE (Monkey's Audio), Musepack (MPC), TAK, DSF and DFF (DSD), DTS, Speex (SPX), raw
  GSM 06.10 (GSM) and the formats above. No encoder for them is in the build, or (DTS) only an experimental one.
  Apple Voice Memos recordings (`.qta`, read only, #646) are QuickTime audio: FFmpeg's mov demuxer reads them and
  they go to every audio target, from the first audio track FFmpeg can decode, like any other source
  (iOS 26 memos also carry a spatial APAC track FFmpeg has no decoder for).
  Tracker modules (FastTracker 2 `.xm`, Impulse Tracker `.it`, Scream Tracker 3 `.s3m`; read only, #1376) are songs
  stored as note patterns and samples. FFmpeg renders them through its `libopenmpt` demuxer (or the older
  `libmodplug`), which exists only in builds linked with that library: the gyan.dev full build (its README lists
  libopenmpt) and BtbN's Linux GPL builds for x64 and ARM64 (`scripts.d/50-openmpt.sh`) have it, Homebrew's `ffmpeg`
  on macOS has neither. Filee reads `ffmpeg -demuxers` (cached per executable) and, without either demuxer, stops
  the file with "This FFmpeg can't read tracker modules" instead of FFmpeg's "Invalid data found". Amiga `.mod` files
  are not among them: that extension is the camcorder MOD video above. Settings schema 81 adds the three extensions to
  existing audio donuts.

- **Rewrapping instead of re-encoding.** When the target container takes the source's codecs as they are
  (`MediaEncoding.Remuxable`: H.264/HEVC + AAC, ALAC, AC-3, E-AC-3 or MP3 for MP4/M4V/MOV, also ProRes and PCM for MOV;
  H.264/HEVC/VP9/AV1 with most audio for MKV; VP8/VP9/AV1 + Opus/Vorbis for WebM; H.264/HEVC for TS/M2TS), the streams
  are copied (`-c copy`). An iPhone MOV becomes an MP4 in seconds, frame for frame, with 10-bit HDR (HLG, Dolby Vision's
  HLG base), rotation and colour tags kept; *Always SDR* encodes an HDR video instead. HEVC gets the `hvc1` tag Apple
  players need. Video is copied only in a pixel format players decode (4:2:0, 8 or 10 bits; ProRes as it is) and when no
  scaling down is needed; audio only when no bitrate or other channel count is set. Quality *Small* always re-encodes
  (the user asked for a smaller file); *High* and *Balanced* only set how a stream that has to be encoded is encoded. A
  stream that can't be copied is encoded as below, the other one is still copied.
- Preset options (`MediaOptions`): *Quality* picks CRF 18/23/28 (x264), 22/26/30 (x265), 26/32/40 (SVT-AV1 and
  libaom), 24/32/38 (VP9), quantizer 2/4/7 (MPEG-4, WMV, MPEG-2), Theora 8/6/4 and the audio bitrates (e.g. AAC and
  E-AC-3 256/192/128 kbit/s per stereo pair); *MaxHeight* scales down only, keeps the aspect ratio and even sizes;
  *MaxSizeMb* and *MaxSizePercent* (a size limit in MB or as 1–99% of the source file, #553, #680) cap the bitrate at
  what the video's length allows, re-encoding once more if it missed;
  *AudioBitrateKbps* overrides the audio bitrate (snapped to the MP3/MP2/AC-3 bitrate tables; the editor offers 32 to
  320 kbit/s); *RemoveAudio* drops the sound; *TurnUpright* (*Turn phone videos upright*, #1586; off by default)
  encodes a video saved with a rotation note again, so the picture itself stands upright on TVs and players that ignore
  the note (videos without one are still copied). When the switch is all that forces the encode
  (`MediaEncoding.UprightOptions`), it runs at High unless the preset asks for Small, and with the default codec an HEVC
  video stays HEVC where the target takes it (10-bit and colour tags kept); *AudioChannels* (0 source, 1 mono, 2 stereo)
  applies to every audio target but AMR; *AudioSampleRate* (8 to 48 kHz) and *WavFormat* (bit depth) apply to WAV and
  W64.
- *VideoCodec* (Default, HEVC, AV1, HAP, HAP Alpha, HAP Q) and *AudioCodec* (Default, ALAC) pick another codec where the
  target takes it (`MediaCodecs` in Filee.Core: HEVC for MP4/M4V/MKV/MOV, AV1 for MP4/M4V/MKV/WEBM, HAP / HAP Alpha /
  HAP Q for MOV, ALAC for M4A/M4B); for any other target the usual codec is written. The presets "MP4 HEVC" (on the
  video donut), "MP4 AV1" and "ALAC" use them. With Default, every video the target takes as it is is copied (HEVC into
  MKV too); with HEVC or AV1 only a video already in that codec is (the rules above, with AV1 also into MP4) and any
  other is encoded. HAP always re-encodes, scales frames to multiples of 4 (required by DXT blocks), writes 16-bit PCM
  audio instead of AAC, and ignores quality, bitrate, size limits and hardware acceleration; it needs an FFmpeg built
  with libsnappy (Filee's download has it; on macOS, Homebrew's `ffmpeg-full`). HEVC and AV1 keep 10 bits
  (`yuv420p10le`, Main 10) for 10-bit and HDR sources and write their colour tags (BT.2020, PQ or HLG), 8-bit 4:2:0
  for the rest. The encoders are looked up with `ffmpeg -encoders` once per FFmpeg, so a copy the user picked without
  x265, AV1 or HAP fails with a clear message instead of an FFmpeg error. x265 and SVT-AV1 log only errors
  (`-x265-params log-level=error`, `SVT_LOG=1`).
- **HDR to SDR** (*Video colour*, `MediaOptions.HdrVideo`, `Media/MediaEncoding.Hdr.cs`, #2090). HLG (phones, Dolby
  Vision 8.4's base) and PQ (HDR10) written as 8-bit video, GIF, APNG or WebP look grey and pale. *Automatic*, the
  default for older presets too, converts them wherever the video is encoded in another codec than HEVC or AV1; *Always
  SDR* converts everywhere, so an HDR video is no longer copied; *Keep HDR* writes the colours as before. GIF, APNG and
  WebP always convert: Filee writes them in 8 bits, and most viewers show them as ordinary pictures. Each file is
  decided on its own, so the SDR files of a mixed drop are untouched.
  - After the cut, crop and size (scaling first took half the time), the frames go to linear light, BT.709's colours, a
    fixed brightness curve (`tonemap=hable`, as for a Live Photo) and back to 8 bits with ordered dithering, which keeps
    a dark sky from showing bands. GIF, APNG, WebP and HAP get RGB straight away. The result is encoded and tagged as
    any BT.709 video, on the graphics chip too, but a converted video is decoded and scaled on the processor. The
    conversion takes time: a 38 s 1080p60 iPhone video to MP4 took about two to four times as long as with *Keep HDR*
    in three runs (FFmpeg 6.1, quality Small).
  - Mastering display, light level, HDR10+, Dolby Vision, HDR Vivid and viewing environment data is removed from the
    frames first, by type, so closed captions stay. FFmpeg 9 would copy it into the file, and FFmpeg 6.1's `tonemap`
    reads the light level where 9's doesn't: without it, every PQ video gets the same curve (1,000 nits become white,
    brighter light is cut off) whatever FFmpeg converts it. FFmpeg 6.1 also copies what the source's container says: the
    converted file then still carries the mastering display and light level of an HDR10 file that has them there, and in
    MKV a "DOVI configuration record". The picture and its colour tags are right all the same.
  - The primaries and matrix are taken from the file where zscale reads them, else as BT.2020; a file with only a
    transfer tag converts too. FFmpeg 9's `scale` refuses ICtCp and constant-luminance video, so its first filter calls
    it BT.2020 and zscale gets the real matrix. Colours outside BT.709 are cut off at its edge, not shifted into it.
  - A cut clip is converted part by part, but a clip that is copied (one stretch, without *Exact cut*) stays HDR with
    *Automatic*. Joined clips are each converted for H.264; for HEVC and AV1 with *Automatic* only when they don't all
    have the same HDR, since one file has one set of colour tags. Splitting a video and "Remove metadata" copy the
    streams, so the choice does nothing there. A separate `.m4s` video and sound pair is only ever copied, so *Always
    SDR* refuses an HDR one.
  - Not converted: still pictures and every-frame exports of an HDR video, and the pictures the clip window shows.
    Making a Live Photo and "Mark this frame" convert on their own, as before.
  - It needs FFmpeg's `zscale` filter: Filee's downloads for Windows and Linux, Debian's and Ubuntu's packages,
    Homebrew's `ffmpeg-full`, but not its `ffmpeg`. Without it, the video is written as if *Keep HDR* were set and the
    log says why.
  - Dolby Vision without an HLG or HDR10 picture inside (profile 5, AV1's 10.0) can't be converted: encoding or joining
    one shows a notice that its colours may look wrong. A copy keeps them.
- **Hardware encoding** (*Hardware acceleration* in the video card, `MediaOptions.HardwareEncoding`; off by default and
  for older presets, so nobody's results change without asking). H.264, HEVC and AV1 encodes (not VP9 and the
  MPEG-style codecs, not stream copies, not pictures → video) go to the graphics chip (`Media/HardwareVideo.cs`,
  `Media/HardwareProbe.cs`):

  | System | Tried in this order |
  |---|---|
  | Windows | `*_nvenc` (NVIDIA), `*_qsv` (Intel Quick Sync), `*_amf` (AMD) |
  | macOS | `*_videotoolbox` with constant quality (Apple Silicon), then with a bitrate (Intel Macs reject `-q:v`); none for AV1 (VideoToolbox has no AV1 encoder) |
  | Linux | `*_nvenc`, then `*_vaapi` on `/dev/dri/renderD128` (`-vaapi_device`, frames uploaded with `format=nv12,hwupload`) |

  AV1 encodes only on recent chips: NVIDIA RTX 40 and newer (`av1_nvenc`), Intel Arc and Core Ultra (Meteor Lake) and
  newer (`av1_qsv`), AMD RDNA 3 and newer (`av1_amf`), and VA-API drivers that offer it; on older ones the test
  encode fails and SVT-AV1 encodes as before. FFmpeg lists encoders the computer can't run (NVENC without an NVIDIA
  card), so only the ones `ffmpeg -encoders` lists are tried, each first with a test encode with the real options
  (0.1 s of `testsrc` at 256 × 144 to the null muxer, 15 s limit). The first that succeeds is used; results are kept
  per FFmpeg executable, encoder, rate control and bit depth until Filee restarts, and written to the log
  ("Hardware encoder av1_qsv (Quality, 8-bit) works" / "is not usable: …"). Quality: *High/Balanced/Small* become
  quantizer 19/24/29 for H.264 and 23/27/31 for HEVC (one above x264's and x265's CRF: hardware encoders spend bits
  less wisely) as NVENC `-rc vbr -cq N -b:v 0 -preset p5`, Quick Sync `-global_quality N -preset medium` (ICQ), AMF
  `-rc cqp -qp_p N -qp_i N−2` (`-quality balanced`) and VA-API `-rc_mode CQP -qp N`; VideoToolbox gets `-q:v`
  70/60/50, or on Intel Macs `-b:v` from 0.14/0.09/0.05 bits per pixel per frame (× 0.65 for HEVC). AV1 has other
  scales: NVENC's `-cq` is AV1's 0–63 quantizer and gets 28/34/42 (two above SVT-AV1's CRF 26/32/40); AMF and VA-API
  take the 0–255 quantizer index, four times that (112/136/168: AMF `-qp_p`/`-qp_b` N, `-qp_i` N−8; VA-API
  `-rc_mode CQP -global_quality N`, as `av1_vaapi` has no `-qp`); Quick Sync's ICQ is 1–51 for AV1 too and gets
  HEVC's 23/27/31. 8-bit video is NV12 (H.264 High, HEVC Main, AV1 Main); 10-bit and HDR sources stay P010 (HEVC Main
  10, 10-bit AV1 Main), unless converted to SDR, with their colour tags when the encoder passes a 10-bit test encode,
  otherwise x265 / SVT-AV1 encode them. AV1 gets no `-profile:v` (every encoder picks Main; `av1_nvenc` has no such
  option) and no tag (`av01` in MP4/M4V, as written to MKV and WebM). HEVC keeps the `hvc1` tag in MP4/M4V/MOV. GOP
  length and B-frames are left to each encoder's defaults, as for H.264 and HEVC. When a hardware encode fails anyway (a
  picture too large for the chip, a driver error), the partial output is deleted and the file is encoded again — first
  without the graphics chip's decoder, keeping the encoder, when the chip was decoding it too, and with
  x264/x265/SVT-AV1 if that fails as well; that is logged, not shown as a failure.

  On NVIDIA the **decoding is on the chip too** (`HardwareVideo.GpuFrames`): `-hwaccel cuda -hwaccel_output_format
  cuda` before the input hands NVDEC's pictures straight to NVENC, and `scale_cuda` scales them there, so the CPU
  neither decodes nor copies them (1080p HEVC converts about three times faster, and the cores stay free for
  everything else). A phone's rotation note is turned with `transpose_cuda` and the tag dropped (`-display_rotation
  0`), so no player turns the picture again. Where something in between needs system memory the usual path stays — a
  crop (`crop_cuda` would be needed), 4:2:2 / 4:4:4, anamorphic pictures, HDR to SDR, a 180° note (this FFmpeg has no
  `hflip_cuda` / `vflip_cuda`) — as it does for every other encoder (Quick Sync, AMF, VideoToolbox, VA-API). H.264
  keeps the software decoder too: it decodes fast enough that the round trip through the chip measured a few percent
  slower, so only HEVC (where the software decoder is the slow part) goes through NVDEC.

  On a machine with 16 or more logical processors three videos convert at once instead of two
  (`FfmpegConverter.MaxParallelism`): three is the measured best for software and hardware encodes alike, and it stays
  inside the three concurrent NVENC sessions GeForce drivers have allowed for years.
- DSD (DSF, DFF) decodes at 2.8 MHz or more: lossless and PCM targets get 88.2 kHz, Vorbis and WMA 44.1 kHz, the
  other lossy encoders their nearest supported rate.
- Subtitle extraction takes the first text subtitle track (SubRip, ASS/SSA, WebVTT, MP4 timed text, CEA-608, …).
  A video without subtitles fails with "The video has no subtitle track."; one with only picture subtitles (Blu-ray
  PGS or DVD, a Blu-ray or DVD rip) has one of them read with OCR (see *Text recognition (OCR)*), and one with only DVB
  subtitles says they can't be turned into text. Video → SAMI, LRC, TTML, TXT, … goes through SRT and the subtitle
  engine (ASS and WebVTT extraction cost 11 so SRT is the hub).
- Video to video keeps the subtitle tracks as switchable tracks, with their language tags (#789,
  `MediaEncoding.SubtitleTracks`). MKV keeps every SRT, ASS, WebVTT, PGS, DVD and DVB track as it is (other text
  tracks become SRT) and its attachments (the fonts ASS subtitles are drawn with). MP4, M4V and MOV get the text tracks
  as timed text (`mov_text`), WebM as WebVTT. Picture subtitles (PGS, DVD, DVB) can't go into those three. With
  Tesseract (or Apple Vision on a Mac), the Blu-ray and DVD ones are read as text after the video is encoded
  (`VideoSubtitleOcr.AddAsTextAsync`, on the last 40 % of the progress): the tracks in the preset's OCR language, else
  the first, or every track ticked in "Choose the DVD title", which for these targets ticks those in the OCR language
  to start with and says it takes longer (`dvd.subtitles_as_text`). FFmpeg copies them out in one read, each is read
  into an SRT in its own language, and a remux (`-c copy`) adds them after the text tracks with their languages; the
  result says so (`notice.picture_subtitles_read_as_text`). A track in a language the video already keeps as a text
  track is not read again, and nothing is when the text tracks give the OCR language. With a size limit the video
  with them must still fit, or it is kept without them. **Read Blu-ray and DVD subtitles as text** in the video options
  (`MediaOptions.ReadPictureSubtitles`, on by default and for older presets) turns it off. Without an OCR engine, with
  the option off, or when reading them fails (logged), they are left out with a notice that MKV keeps them, as are DVB
  subtitles. TTML and CEA-608 tracks are left out, and other targets (AVI, FLV, TS,
  …) and clips keep no subtitles. When FFmpeg fails with the subtitle tracks, the video is converted once more without
  them (and without the fonts), the first error is logged and the result gets a notice; a cancellation, a stall or an
  output FFmpeg can't write (a full disk, no permission) is not retried.
- The first video stream (cover pictures excluded) is converted. Video to video keeps every audio track (languages,
  commentary), each copied where the target takes its codec or encoded on its own, with its language tag; FLV and DV
  hold one and keep the first, while Y4M and IVF carry video only (audio is dropped). Video to audio takes the first. Tracks FFmpeg can't decode (no decoder, like the spatial
  APAC track of iPhone recordings, or a codec ffprobe can't name) are skipped, unless the file has no other sound; the
  clip window's waveform, *Remove silence* and clip music take the same track. Files without sound still convert to video. Title, artist
  and other tags and chapters are kept, album art too for MP3, M4A, M4B and FLAC. Raw AAC gets a text
  tag of at most 2,000 bytes (`AacTags`), as Windows can't open a file with a longer one. Portrait phone videos are turned
  upright. Odd sizes are evened out, frame rates that MPEG-2/MXF/MPEG-4 part 2 cannot store are converted, and channels
  WMA or AMR cannot hold are mixed down.
- Progress comes from `-progress` (position ÷ duration from ffprobe); the GIF palette pass reports per-frame stats of
  a discarded copy of its frames. Cancelling kills the process tree, waits (up to 10 seconds) until it has exited and
  deletes the partial output. There is no time limit, but FFmpeg is stopped when it reports nothing for 10 minutes.
  At most two conversions run at a time, three from 16 logical processors on (FFmpeg's encoders use every core
  themselves).
- Video → PNG writes one still frame (a tenth into the video, where the picture has usually faded in); the image
  engines turn it into JPG, WEBP, PDF, …. The GIF edge costs more, so these routes never go through an animated GIF
  of the whole video.
- **Every frame** (*Save every frame of a video* on a PNG or JPG preset, `MediaOptions.SaveEveryFrame`; the presets
  "Extract frames (PNG)" and "Extract frames (JPG)", on no donut): `Media/FrameSequenceWriter.cs` writes
  `frame_000001.png`, `frame_000002.png`, … into one folder, named by the output rule with `_frames` added
  (`clip_frames`, `clip_frames (2)`; skipped, or filled over like an extracted archive, by the conflict rule).
  - Routes: the frame edges (`ConversionEdge.FrameSequence`, video → PNG and video → JPG) are taken only when
    `Preset.SavesFramesOf` the file (the option is set, the target is PNG or JPG and the file is a video), and then as
    the whole route (`RoutePlanner.Plan(from, to, frames: true)`). Without the option video → JPG stays the still frame
    above, which the image engines turn, resize and so on; other files and targets ignore the option.
  - *Every Nth frame* (1–1000) keeps frames 1, N + 1, 2N + 1, … (`select`, `-fps_mode vfr`). Otherwise every decoded
    frame is written once (`-fps_mode passthrough`): a variable frame rate phone video gives as many pictures as it
    has frames, not one per 1/30 s with the slow parts repeated. The pictures are numbered, not named by time.
  - Only the first video stream is read (`-map 0:V:0`). Pixels are made square and portrait videos are turned
    upright, as for the still frame; nothing else of the image options is applied (no resizing, rotating or
    metadata). JPG uses the preset's quality (100 → `-q:v 2`, 90 → 5, 1 → 31). HDR video (PQ, HLG) is not
    tone-mapped, so its frames look flat and grey; 10-bit video becomes 16-bit PNG.
  - Before anything is written the pictures are estimated (duration × frame rate ÷ interval). More than 100,000
    (`MediaOptions.MaxFrames`, about an hour at 30 fps), or more than the free space of the output drive (estimated at
    1.5 bytes a pixel for PNG, 3 for 10-bit video, 0.25 for JPG), fails with a reason in the user's language
    (`ConversionRefusedException`); a file that doesn't say its length or frame rate is not checked. The editor shows
    how many pictures a minute of 30 fps video gives at the chosen interval.
  - The frames go into a hidden folder next to the output and are moved into place when FFmpeg has finished, so a
    cancelled or failed run leaves no half-filled folder.
- **Live / Motion Photos** (*Extract Live/Motion Photo video* on an MP4 or MOV preset, `MediaOptions.ExtractMotionPhoto`;
  the preset "Extract Live Photo video", on no donut): the video saved with a phone photo becomes the output, with its
  sound, instead of a video of the still picture.
  - Routes: the motion edges (`ConversionEdge.MotionPhoto`, JPG, HEIC, AVIF and LIVP → MP4 and MOV,
    `MediaOptions.MotionPhotoSources`) are taken only when `Preset.ExtractsMotionOf` the file, and then as the whole
    route (`RoutePlanner.Plan(from, to, motionPhoto: true)`). A LIVP always gives its video; GIF, PNG, WebP and other
    pictures ignore the option and become a video of the picture as below.
  - Where the video is (`Media/MotionPhoto.cs`, `Media/LivePhotoSource.cs`), always from the photo's own metadata,
    never by searching its bytes for an MP4 signature: Motion Photo 1.0 JPEGs (Pixel, Samsung, …) give the length of
    the appended video in the XMP container directory (`GCamera:MotionPhoto`, the last `Container:Item`, attributes or
    elements); older Google "MicroVideo" JPEGs an offset back from the end (`GCamera:MicroVideoOffset`); HEIC and AVIF
    hold the video in a top-level `mpvd` box. The video must start with `ftyp` and hold a `moov`, else the metadata is
    stale (an editor rewrote the picture) and nothing is guessed; it ends with its last whole box, which leaves
    Samsung's SEF trailer out. An iPhone photo (JPG or HEIC) takes the MOV next to it with the same name, only when
    both carry the same content identifier (tag 17 of Apple's maker note, `com.apple.quicktime.content.identifier`);
    a LIVP (the ZIP iCloud downloads give) takes its one MOV, whose identifier is only checked for the log.
  - The video is copied into the work directory (at most 512 MB; JPEG metadata is read only from the first 8 MB, XMP
    without DTDs; LIVP entries are copied to names of Filee's own, never extracted by their names), converted there
    like any video (copied as it is into MP4/MOV when its codecs fit) and moved into place when finished: a failed or
    cancelled run never touches a file "overwrite" would replace, and the output never replaces the iPhone MOV it was
    read from (IMG_0001.HEIC → `IMG_0001 (2).mov`). A photo without a video fails with "This photo has no video
    Filee can read"; why goes to the log.
  - Not read: vendor formats without this metadata (Huawei's "LIVE_" trailer, for one).
- **Making Live / Motion Photos** (experimental until confirmed on phones; *A video becomes* on a JPG or HEIC preset,
  `MediaOptions.LivePhoto`; the presets "Live Photo (iPhone)" and "Motion Photo (Android)", JPG, on the back of the
  video donut, added in settings schema 31): a short clip of a video becomes a moving photo instead of one still
  frame.
  - Routes: the live edges (`ConversionEdge.LivePhoto`, every video → JPG and HEIC) are taken only when
    `Preset.MakesLivePhotoOf` the file (an iPhone Live Photo as JPG or HEIC, a Motion Photo as JPG,
    `MediaOptions.LivePhotoTargets`), and then as the whole route (`RoutePlanner.Plan(from, to, livePhoto: true)`); "Save
    every frame" is ignored meanwhile. Other files and targets convert as usual.
  - The clip (`Media/LivePhotoWriter.cs`): *Clip start*, *Clip length* (0.5 to 5 s, 3 by default, shorter when the
    video ends sooner; a start past the end is refused) and *Photo at* (seconds into the clip, 1.5 by default, the last
    frame at most). FFmpeg encodes it at 30 fps, upright (the phone's rotation is applied to the pixels), scaled to at
    most 1440 px on the shorter side (or the preset's maximum height), 8-bit 4:2:0 H.264 (HEVC when the preset asks,
    tagged `hvc1`), the sound as AAC (mono or stereo, 44.1 or 48 kHz) unless the preset removes it. HDR (PQ or HLG) is
    tone-mapped to SDR BT.709 with zscale; an FFmpeg without zscale refuses HDR with a message. The photo is the same
    frame at the video's full size, picked by the same 30 fps timing (`select` on the frame number the clip really has,
    counted from its `stsz`), encoded at the preset's image quality.
  - **iPhone Live Photo**: a JPG (or HEIC) and a MOV with the same name and one content identifier (a new upper-case
    UUID), the pair Photos imports as a Live Photo. The photo carries it in Apple's maker note (Exif `MakerNote`,
    "Apple iOS" big-endian, tag 17, ASCII), HEIC through the HEIC writer's Exif item. The MOV (QuickTime, `qt  ` brand)
    gets, as an iPhone writes them: `com.apple.quicktime.content.identifier` in a movie-level `meta` (plain container,
    `mdta` handler, `keys`, `ilst` with a UTF-8 `data` item), and a timed metadata track for the still: track flags 0xF,
    `tref/cdsc` to the video track, a `mhlr/meta` handler, `gmhd`, an alias data reference, a `mebx` sample entry whose
    key 1 is `mdta` + `com.apple.quicktime.still-image-time` typed as a signed 8-bit integer (well-known type 65), one
    9-byte sample (the item, value -1) of one tick at the movie's timescale, placed by an empty edit at the photo's
    time (`AppleLivePhoto.TagMovie`). FFmpeg leaves the movie header at the end, so only that header is rewritten: the
    sample goes into a small `mdat` where it was, and no chunk offset moves. Not written: the other timed metadata of
    an iPhone (live-photo-info, the still's transform, video orientation) and its camera keys, which Photos does not
    need to pair the files.
  - **Android Motion Photo**: one `NAME.MP.jpg` (the name a Pixel gives them): the JPEG, then the clip as MP4 appended,
    ending the file. Its XMP APP1 (after the JFIF APP0 and an Exif APP1) is laid out as a Pixel's:
    `GCamera:MotionPhoto` 1, `MotionPhotoVersion` 1, `MotionPhotoPresentationTimestampUs` (the photo's time in the
    clip), and a `Container:Directory` of the primary JPEG and the video (`video/mp4`, `MotionPhoto`, its length,
    `Padding` 0); the older `GCamera:MicroVideo` properties (the same length as `MicroVideoOffset`) are written too for
    older Google Photos (`MotionPhoto.WriteAsync`). Samsung's own SEF trailer is not written.
  - Expected to work, to be confirmed on devices: Photos on iPhone, iPad and Mac with both files imported together
    (iCloud Photos, AirDrop of both, Image Capture or Photos on a Mac; a single file sent through a messenger loses the
    pairing), Google Photos on Android, iPhone and the web, and galleries that read Google's Motion Photo XMP (Samsung
    Gallery on recent One UI is likely but untested). Not expected: galleries that only know their maker's own format.
  - Everything is written in the work directory and moved into place at the end, first next to its target under a
    hidden name, then renamed over it: a failed or cancelled run never touches an existing file. The pair keeps one
    name: when the MOV's name is taken (another file, or the video being converted, which is never written over) both
    take the next number (`clip (2).jpg` + `clip (2).mov`); a MOV is only written over together with the photo
    "overwrite" replaces; "skip" skips the pair when the photo exists. Filee's own extraction (above) reads both kinds
    back.
- Pictures → MP4/WEBM/MOV go through a full-size PNG from the image engines (HEIC → PNG → MOV): a 5-second still at
  30 fps, one quality step above the preset (identical frames cost almost nothing; x264 `-tune stillimage`). The
  PNG's ICC profile is read (`-flags2 +icc_profiles`), so primaries and transfer are tagged as the photo's (Display
  P3 stays P3); RGB → BT.709 YUV in TV range; transparency is premultiplied onto black. The size is kept (made even)
  unless it exceeds H.264/VP9 level 6.2 (8192 × 4352 pixels, 16384 per side) or the preset's maximum height. The
  image engines' still picture → GIF and → APNG edges cost 12 (`ImageEncoder.Edge`) and PNG → video 11, so a photo
  takes the PNG route (21 < 22) while animated GIF/WebP/MNG, multi-page TIFF and PDF keep the GIF route (20): a moving
  video or a slideshow of the pages. APNG → video costs 11, so an APNG goes straight to video and nothing else detours
  through it.
- **Images → HEIC** (`Heic/HeicWriter.cs`): ImageMagick has no HEVC encoder and FFmpeg no HEIF muxer, so the work is
  split. ImageMagick reads any image it knows and applies the preset (orientation, resize, metadata; transparency is
  flattened onto the background colour, HEIC alpha needs an auxiliary picture Filee does not write) and writes an
  8-bit PNG. FFmpeg pads it to whole 512 × 512 tiles with its own edge pixels (`fillborders`), converts to BT.601
  full-range 4:2:0 like JPEG and cameras, cuts the tiles (`untile`) and has x265 encode each as an IDR picture of
  the Main profile (`-force_key_frames expr:1 -forced-idr 1`, `open-gop=0`; with `keyint=1` x265 would signal the
  "Main Intra" range extensions profile, which the `heic` brand does not allow and Windows decodes wrongly). Pictures
  up to 512 × 512 are one coded picture. Quality 1–100 maps to CRF 50 − 0.4 × quality (90 → 14, 80 → 18).
  `HevcStream` splits the Annex B output and builds the hvcC record; `HeifFile` writes ftyp `heic`/`mif1`, a grid
  item cropping the tiles to the picture size, hidden tile items, `ispe`/`pixi`, the ICC profile as `colr prof` (or
  `nclx` sRGB, BT.601 full range when there is none) and Exif (orientation reset to 1, thumbnail removed) as a `cdsc`
  item. Checked with libheif (Magick.NET), FFmpeg's HEIF demuxer and Windows' HEIF/HEVC extensions; a smooth 2000 ×
  1500 picture is a quarter the size of a JPG at the same PSNR.

## Text recognition (OCR)

"Recognize text" (`PdfOptions.Ocr`, issue #288) in a preset for PDF, DOCX, TXT, Markdown or HWPX reads the text of
scans and pictures with Tesseract (`Ocr/TesseractConverter.cs`), in the language the preset names
(`PdfOptions.OcrLanguage`, a Tesseract code; English by default). The built-in "Searchable PDF" preset turns it on.

Text that mixes languages (issue #1123) has several codes in that one setting, the main language first, joined with
`+` as Tesseract's `-l` takes them (`chi_sim+eng`). `OcrLanguages.Parse` is the only reader: a code not in the list is
left out, repeats count once, and with none left English is read. Settings from before this hold one code and read as
they always did; an older Filee reads a joined value as a code it doesn't know, so English. Each language is its own
download and is fetched before the file is read; a download that fails refuses the file and names that language. Every
language makes Tesseract slower (it tries the others on words the first one reads badly), so the editor's "Other
languages in the text" says to add only what the text has.

- The route planner puts an OCR edge first (`ConversionEdge.Ocr`, `RoutePlanner.Plan(ocr: true)`): picture or PDF →
  searchable PDF, then the cheapest ordinary route from that PDF. A picture Tesseract can't open (HEIC, PSD, …)
  becomes a PNG first. OCR edges are never part of an ordinary route.
- A searchable PDF keeps the page as it looks and puts the recognized words on it as invisible text. PDF pages that
  already have text (visible or an OCR layer) are copied as they are. A scan with a stamp still counts as a scan: a
  picture over at least half the page whose only text is visible and covers under 1% of it (a page number or Bates
  number the scanner software added). Only the others are rendered at 300 dpi
  (PDFium) and recognized page by page: a page is rendered when one of at most four Tesseract runs (fewer on PCs with
  fewer cores) is free, each with one thread (`OMP_THREAD_LIMIT=1`), and its picture is deleted once its PDF exists,
  so a long scan never has more than four pictures in the work folder. A PDF whose
  pages all have text is copied with a note. The new document keeps the pages, bookmarks and document information.
  It drops interactive form fields.
- DOCX, Markdown and HWPX read the OCR layer as the page's text (`PdfDocumentReader.ReadWithOcrLayer`): the words
  become paragraphs, the scan behind them is left out, and Tesseract's placeholder font is dropped. Without OCR an
  OCR layer stays invisible there and the page stays a picture, as before. TXT always reads it.
- PDFs merged into one ("Merge PDF" with OCR) are recognized before they are merged.
- Pictures without a resolution are read at 300 dpi; Tesseract would otherwise assume 70 dpi and make a huge page.
- The language data is copied into the job's folder and passed with `--tessdata-dir`, so a system Tesseract reads
  only Filee's pinned files; `-c tessedit_create_pdf=1` replaces the `pdf` config file that lives in Tesseract's own
  tessdata folder.
- **Blu-ray picture subtitles (`.sup`, issue #1872)**: Filee's own PGS reader (`Subtitles/PgsReader.cs`) decodes the
  timed bitmaps and palettes, prepares each object as dark text on white (`Ocr/SubtitleOcr.cs`), and runs Tesseract in
  batches (or Apple Vision on macOS) in the preset's `PdfOptions.OcrLanguage` to produce SRT or TXT (and through the
  subtitle engine into ASS, WebVTT, SAMI, LRC, TTML and MicroDVD). Unlike PDF/image OCR, `.sup` always needs OCR so its
  edges are ordinary routes and subtitle presets show the OCR language picker directly.
- **DVD subtitles (`.iso` and a DVD folder's `.ifo` → SRT / TXT, refs #1606)**: the subtitle tracks of a DVD title are pictures too (subpictures,
  "VobSub"). `Media/DvdSubtitles.cs` asks ffprobe for the title's DVD subtitle tracks, their languages and the title's
  palette (the `palette:` extradata of the `dvdvideo` demuxer, already in RGB, `-show_data`), then FFmpeg copies every
  track chosen in one read of the title, each into an MPEG program stream (`-c copy -f vob -muxpreload 0 -muxdelay 0`,
  so the time stamps stay the title's). `Subtitles/DvdSubtitleReader.cs` puts the subpicture units back together from
  their PES packets (private stream 1, sub-stream 0x20–0x3F), reads their control sequences (start and stop times, the
  display area, the 4 palette entries and transparencies of the pixel values) and decodes the two interlaced fields of
  2-bit run lengths into RGBA, cut to what isn't transparent; then `SubtitleOcr` reads them like PGS captions. A caption
  without a stop time ends at the next one (5 s at most). The tracks are those ticked in "Choose the DVD title" (a
  subtitle preset opens it too, with the subtitle tracks only), else those in the preset's OCR language, else the first.
  Each track becomes its own file (`Film.eng.srt`, `Film.fre.srt` when there are several) and is read in its own
  language when Tesseract (or Vision) has it (ISO 639-2 `fre` → `fra`), else in the preset's. A title without subtitles,
  or whose pictures hold no text, is refused (`error.dvd_no_subtitles`); a track without text among others is left out.
  Like the video routes, `iso → txt` is `DirectOnly`; `iso → srt` goes on into the other subtitle formats, but only from
  a dropped image (`Sources`), not from a `.cue` that becomes one. A caption preset (Whisper) refuses an `.iso`. A DVD
  folder (`VIDEO_TS.IFO` or `VTS_nn_0.IFO`, #2192) has the same two edges, `ifo → srt` also limited to a dropped IFO,
  and FFmpeg reads its `VIDEO_TS` folder the same way; an `.ifo` is a video, so a caption preset refuses it too.
- **A DVD rip's subtitles (VobSub, `.idx` with its `.sub` → SRT / TXT, refs #2057)**: the `.sub` holds the pictures of
  every language as an MPEG program stream, and the `.idx` is text with the palette, the languages (`id: en, index: 0`,
  sub-stream 0x20 + index) and a line per caption (`timestamp: 00:00:05:171, filepos: 000001800`).
  `Subtitles/VobSubReader.cs` reads the `.idx`, `DvdSubtitleReader` the pictures, without FFmpeg. The times are the
  index's, since the `.sub` keeps the disc's clock (25 to 75 minutes off in some rips); a caption lasts as long as its
  picture says. `delay:` lines add up within their language; `time offset:` is ignored, as players do. An entry that
  points into a picture or past the end is passed over, and a picture without an entry was deleted. Languages are chosen
  and named as for a DVD title (`Film.en.srt`). The `.sub` must lie next to the `.idx` with the same name
  (`error.idx_no_sub`) and is part of it like a Shapefile's `.dbf` (`CompanionFiles`): dropped together they are one
  file, "Overwrite" never writes a MicroDVD `.sub` over the pictures, "Move the original to the Recycle Bin" leaves
  the pair alone, and a watch folder moves both to its originals folder. Another program's `.idx` (Git's, a database's)
  is refused (`error.idx_no_captions`); an `.idx` over 16 MB and a `.sub` over 512 MB aren't read. Custom colours
  (`custom colors: ON`) are ignored.
- **A video's picture subtitles (MKV, TS, M2TS, VOB … → SRT / ASS / WebVTT / TXT)**: FFmpeg's video → SRT step takes
  out a text track as before. A video with no text track but a Blu-ray (PGS) or DVD subtitle track (a Blu-ray or DVD
  rip) has that track read with OCR instead (`Ocr/VideoSubtitleOcr.cs`): the track in the preset's OCR language, else
  the first. FFmpeg copies it out as it is, PGS into a `.sup` (`-c copy -f sup`), a DVD track into an MPEG program
  stream with its palette from the video (the `.idx` header an MKV carries), and `PgsReader` or `DvdSubtitleReader` and
  `SubtitleOcr` read it as a `.sup` or a DVD title's subtitles are read, in the track's own language when the OCR
  engine has it. Apple Vision reads on a Mac when it has the preset's languages, else Tesseract. Without either, the
  video is refused with a way out (`error.picture_subtitles_need_ocr`: install Tesseract); pictures without text give
  `error.picture_subtitles_no_text`. DVB subtitles have no reader in Filee and are still refused. It is slower than
  taking out a text track: the whole video is read once, then every caption is recognized.

### Apple Vision on macOS

On a Mac the same step runs with Apple Vision (`Ocr/VisionConverter.cs`, `VNRecognizeTextRequest` at the accurate
level and the newest revision the Mac has), part of macOS, so nothing is downloaded. It has the same OCR edges as
Tesseract and is registered before it, so the route planner takes it; on Windows and Linux it is unavailable
("Not available on this platform").

- The preset's languages (Tesseract codes) are mapped to Vision's identifiers (`VisionLanguages`) and asked for in their
  order. English is added when it wasn't chosen and goes last unless it is the main language; if Vision refuses the
  combination it reads with one language fewer, down to the main language alone. Which languages Vision reads comes
  from the Mac itself (`supportedRecognitionLanguagesAndReturnError:`, more with newer macOS versions); a language it
  doesn't read (Hindi, Nepali, Greek, …) goes to Tesseract when that is installed, together with the preset's other
  languages, and is refused otherwise with "Apple Vision can't read this language. Install Tesseract …" and its name.
  The preset editor shows no download size for the languages Vision reads, unless such a language among the chosen ones
  sends them all to Tesseract, and its hint names Apple Vision.
- PDFs go page by page exactly like Tesseract's (`TesseractConverter.RecognizePdfAsync`, at most two pages at a time).
  Blu-ray `.sup` and DVD subtitles share the same `SubtitleOcr` pipeline as Tesseract, recognizing each prepared caption bitmap
  through `VNRecognizeTextRequest`.
  A JPEG picture goes into the PDF as it is, other pictures (and a JPEG that EXIF turns) as an upright PNG; every page
  of a TIFF becomes a page. The page size comes from the picture's resolution, 300 dpi when it has none.
- Each page is the picture with the recognized words as invisible text (`OcrPdfWriter`, render mode 3): one font
  size per line (its height), the baseline at the line's bottom, each word stretched (`Tz`) to where the next one
  starts with its space, so search, selection and copying follow the picture. Vision gives a box per word
  (`boundingBoxForRange:error:`); without one the words are spread over the line by their length.
- The text is set in a TrueType font with only empty glyphs, built in code (`GlyphlessFont`): every UTF-16 unit is
  one character code (`Identity-H`), shown as glyph 1, and the `ToUnicode` map gives it back unchanged, so any
  script works without a font in the file. `PdfDocumentReader` and `PagesWithText` read the layer like Tesseract's.
- Vision is called through the Objective-C runtime (`Ocr/AppleVision.cs`), without a bridging library. A `CGRect`
  result needs `objc_msgSend_stret` on Intel Macs; objects made with `alloc`/`init` are released, the rest go with an
  autorelease pool per page. A cancelled job cancels the running request.
- Tests: `VisionLanguageTests`, `OcrTextLayerTests` and `VisionConverterTests` (a stand-in recognizer) run everywhere;
  `AppleVisionTests` read real pictures on macOS (CI's Apple silicon and Intel jobs).

## Whisper

Filee transcribes speech in video and audio files into SRT subtitle files using OpenAI Whisper (`whisper.cpp`).
A preset converting to TXT with *Generate subtitles* on gets the text alone (#1274): Whisper's SRT goes through the
subtitle engine's TXT writer (see *Subtitles*).
Transcription runs entirely locally and offline on your computer; no audio or data is sent to external servers.

- **Platform**: Windows (x64) downloads `whisper-cli.exe` and its model. Linux and macOS have no download (#1629): put a
  `whisper-cli` you installed or built (whisper.cpp; Homebrew: `brew install whisper-cpp`) and a `ggml-*.bin` model in one
  folder and select it with *Use my copy…* in Settings → *Engines*. Until then the engine reports
  `engine.reason.not_installed`. Tested on Linux (Linux Mint 22.3); macOS is not tested yet.
- **Download size**: ~157 MB total (~9 MB for `whisper-cli.exe` and ~148 MB for the default `ggml-base.bin` model; ~160 MB on disk).
  Downloads are pinned by SHA-256 in `engines.json`. Users can also place larger Whisper models (such as `ggml-small.bin`,
  `ggml-medium.bin` or `ggml-large-v3-turbo.bin`) into the engine directory or point to a custom installation in
  Settings → *Engines*. Filee transcribes with the largest model file it finds in those folders (a bigger model hears
  more, and is slower); English-only models (`*.en.bin`) are used only when no multilingual one is there.
- **Extra arguments**: Settings → *Engines* → Whisper has an *Extra arguments* field (`WhisperExtraArguments` in settings,
  also used by the command line) for flags Filee doesn't set, such as `--vad -vm "C:\models\silero.bin" -sns`. They are added
  after Filee's own and split like a shell (spaces separate, double quotes group, a backslash is literal). `-m`, `-f`, `-of` (with their values)
  and the `-o…` output formats are ignored with a warning in the log, as Filee reads the SRT it names. So is a word that belongs
  to no flag (whisper.cpp would take it as one more sound file): a path with spaces needs double quotes. A typed `-l` wins over
  the preset's language, because whisper.cpp uses the last one.
- **FFmpeg requirement**: Whisper operates on 16 kHz mono 16-bit WAV audio. Extracting audio from arbitrary video and audio
  formats requires FFmpeg. FFmpeg must be installed (via Settings → *Engines*, bundled, or found on `PATH`).
- **Languages**: Whisper supports auto-detection (`auto`) as well as specific language codes (`-l <code>`, e.g. `hi` for
  Hindi, `en` for English, `es` for Spanish, `fr` for French, `ja` for Japanese, `zh` for Chinese).

## Document & Book Translator (Offline AI)

Filee translates documents, books, and text files locally using a local Ollama instance over loopback (`http://127.0.0.1:11434` by default). Translation runs entirely on the user's computer: no text or document data is ever uploaded or sent to third-party web services.

- **Offline privacy**: Adheres strictly to Filee's offline promise: "Filee converts files on your own computer and never uploads them." Translation exclusively uses local Ollama over loopback (`127.0.0.1:11434` unless `OLLAMA_HOST` moves it, see below). Cloud-forwarded models (`*-cloud` or models reporting remote endpoints) are refused with a security block to ensure privacy. No external web services or network calls outside loopback are ever made.
- **Address (`OLLAMA_HOST`)**: Filee reads Ollama's own `OLLAMA_HOST` variable, so an Ollama started on another port is
  found too. The forms Ollama accepts work: `:8080`, `127.0.0.1:8080`, `localhost:8080`, `[::1]:8080` and
  `http://127.0.0.1:8080` (no port and no scheme means port 11434). Filee follows the variable only when it names this
  computer: `localhost`, a loopback address (`127.x.x.x`, `::1`), or `0.0.0.0` / `::` / an empty host, which mean Ollama
  listens everywhere, so Filee connects through loopback on that port. Any other host (a LAN address, a server name) is
  ignored and Filee uses `http://127.0.0.1:11434`, with a warning in the log. The reason is privacy: the translator sends
  the whole text of the document to Ollama, and a remote host would carry it off the computer. When Filee starts the
  Ollama server itself (**Manage Ollama** → **Start Ollama Server**) while such a host is set, it starts it on
  `127.0.0.1:11434` so both sides meet. The variable is read once when Filee starts.
- **Status check**: To show whether the translator is available, Filee asks Ollama for its model list. Only the first check, which
  the caller waits for, gives up after 250 ms; later checks run in the background and allow 1 s to connect and 2 s in
  total, so a busy or just-starting Ollama isn't reported as missing. A conversion checks again (2 s) before it starts.
- **Answer timeout (#2222)**: Filee waits up to 2 minutes for the server's answer to each request (one chunk of text), for Ollama and for an OpenAI-compatible server alike. A slow model on a long file can need more: set **Wait for each answer up to** (1 to 60 minutes) in the **AI server** window. A request that runs out of time fails with a message that names the limit.
- **Where it lives**:
  - Available as the **Translate** preset in Settings → *Presets*, where the target language (e.g. English, Spanish, Hindi, French, German, Chinese, Japanese, etc.) is configured as the single source of truth.
  - Sits cleanly on the back face (`BackPresetIds`) of document and text profiles for fresh installs, keeping front faces clean and untouched (#806 compliance).
  - Manageable from the Engines page via **Manage Ollama**, providing status, local model selection, pulling offline models, and starting/stopping the local Ollama server.
- **Supported formats and layout preservation**:
  - **Documents & E-books**: DOCX, HWPX, EPUB, KEPUB, FB2, HTMLZ, TXTZ, MD, TXT, and HTML are translated in place, preserving document structure, headings, bold/italic runs, tables, lists, images, and notes.
  - **Kindle e-books**: MOBI, AZW, AZW3, and PRC formats are translated via EPUB, and can then be routed to any supported target format.
  - **PDF target**: When a document is translated with PDF as the target format, the route planner translates the document model first and then routes the translated document through Filee's standard document-to-PDF export pipeline.

## Image Quality Models (Offline AI Upscaler)

Filee upscales and restores images locally using an offline AI super-resolution engine based on Vulkan/NCNN (`upscayl-bin` / `upscayl-ncnn`) and curated open-source neural network models (`upscayl/custom-models`). All processing runs 100% offline on your computer; no image data is ever uploaded or sent to external servers.

- **Offline privacy & local execution**: Like all Filee features, image upscaling processes every pixel locally on your machine via direct Vulkan GPU acceleration. No network connection is used during upscaling. Requires a Vulkan-compatible graphics device.
- **Models catalog**: Curated selection of high-quality image models for photos, digital art, illustration, and restoration:
  - Fast & lightweight models (integrated and entry-level GPUs): `4xLSDIRCompactC3`, `RealESRGAN_General_x4_v3`, `RealESRGAN_General_WDN_x4_v3`, `realesr-animevideov3-x4` (anime and cartoons).
  - **Your own models**: "Add model…" in the Upscale window and the preset editor adds an NCNN model you have (a `.param` file and the `.bin` of the same name beside it) and asks once whether it upscales 2×, 3× or 4×. Its name must be letters, digits, dots, dashes and underscores, and can't be a built-in model's. Filee copies it into `upscale-models/_custom/`, records its SHA-256, and checks it before every run: a changed file is refused. A preset naming a custom model that isn't added on this computer is greyed out.
  - Detailed & high-fidelity models (recommended for dedicated GPUs): `4x_NMKD-Siax_200k`, `4x_NMKD-Superscale-SP_178000_G`, `4xLSDIR`, `4xLSDIRplusC`, `4xNomos8kSC`, `4xHFA2k`.
- **Where it lives**:
  - **Palette**: The **Upscale** preset opens the interactive Upscale dialog to select models, scale factors (2× to 4×), tile size, preview output resolution, and upscale directly.
  - **Settings → Presets**: The "Upscale Image" tool preset can be configured with preferred default models, scale factors, and tile sizes.
  - **Settings → Engines**: "Upscayl (AI image upscaler)" engine package provides the local `upscayl-bin` binary, with models downloaded on demand with live progress and uninstall support in the Upscale dialog.
- **Tile size**: Leaving tile size on **Automatic** lets `upscayl-bin` pick on its own (no `-t` flag); choosing a smaller tile size (512 down to 32 px) passes `-t` so large images use less GPU memory at the cost of speed. If the GPU runs out of memory during upscaling, Filee reports a graphics-memory error and suggests a smaller tile size or a lighter model instead of showing the upscaler's raw crash output.
- **Supported formats**: PNG, JPG, WEBP, ICO, AVIF, BMP, and TIFF.
