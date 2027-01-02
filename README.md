<p align="center">
  <a href="https://filee.sh"><img src="docs/media/banner-en.jpg" alt="Filee: Drag. Drop. Converted." width="100%"></a>
</p>

<p align="center">
  <b>A free, open-source file converter you use by dragging.</b><br>
  Hold a key (<kbd>Ctrl</kbd>, <kbd>Option</kbd> on macOS), drag files and drop them on a format in the donut that opens at your cursor.
</p>

<p align="center">
  <a href="https://filee.sh"><b>Website</b></a> ·
  <a href="https://github.com/KnifeLemon/Filee/releases/latest"><b>Download</b></a> ·
  <a href="https://www.linkedin.com/company/filee-sh/"><b>LinkedIn</b></a> ·
  <a href="https://www.instagram.com/filee.sh/"><b>Instagram</b></a> ·
  <a href="https://www.youtube.com/@filee-sh"><b>YouTube</b></a> ·
  <a href="#install">Install</a> ·
  <a href="#command-line">Command line</a> ·
  <a href="#development">Development</a>
</p>

<p align="center">
  <a href="https://github.com/KnifeLemon/Filee/actions/workflows/ci.yml"><img src="https://github.com/KnifeLemon/Filee/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/KnifeLemon/Filee/releases/latest"><img src="https://img.shields.io/github/v/release/KnifeLemon/Filee?color=7F77DD&label=release" alt="Latest release"></a>
  <a href="https://github.com/KnifeLemon/Filee/releases"><img src="https://img.shields.io/github/downloads/KnifeLemon/Filee/total?color=1D9E75" alt="Downloads"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-3C3489" alt="Windows 10 | 11">
  <img src="https://img.shields.io/badge/Linux-x64%20%7C%20ARM64-3C3489" alt="Linux x64 | ARM64">
  <img src="https://img.shields.io/badge/macOS-preview-534AB7" alt="macOS preview">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-6A62C9" alt="MIT license"></a>
</p>

<p align="center">
  <a href="https://trendshift.io/repositories/276987"><img src="https://trendshift.io/api/badge/trendshift/repositories/276987/weekly?language=C%23&v=2" alt="Filee: #1 C# repository of the week on Trendshift" width="250" height="55"></a>
  <a href="https://trendshift.io/repositories/276987"><img src="https://trendshift.io/api/badge/trendshift/repositories/276987/daily?language=C%23&v=2" alt="Filee: #1 C# repository of the day on Trendshift" width="250" height="55"></a>
  <a href="https://hellogithub.com/repository/KnifeLemon/Filee" target="_blank"><img src="https://abroad.hellogithub.com/v1/widgets/recommend.svg?rid=0847caedd5bd4077a70b90f83afdf83c&claim_uid=jAlIvVMhn0kcEsU" alt="Featured｜HelloGitHub" width="250" height="54" /></a>
</p>

<p align="center">
  <b>English</b> ·
  <a href="docs/readme/README.es.md">Español</a> ·
  <a href="docs/readme/README.ja.md">日本語</a> ·
  <a href="docs/readme/README.ko.md">한국어</a> ·
  <a href="docs/readme/README.zh-CN.md">简体中文</a> ·
  <a href="docs/readme/README.zh-TW.md">繁體中文</a> ·
  <a href="docs/readme/README.pl.md">Polski</a> ·
  <a href="docs/readme/README.hi.md">हिन्दी</a> ·
  <a href="docs/readme/README.ru.md">Русский</a> ·
  <a href="docs/readme/README.ar.md">العربية</a> ·
  <a href="docs/readme/README.fa.md">فارسی</a> ·
  <a href="docs/readme/README.pt-BR.md">Português (Brasil)</a> ·
  <a href="docs/readme/README.pt-PT.md">Português (Portugal)</a> ·
  <a href="docs/readme/README.fr.md">Français</a> ·
  <a href="docs/readme/README.th.md">ไทย</a> ·
  <a href="docs/readme/README.tr.md">Türkçe</a> ·
  <a href="docs/readme/README.id.md">Bahasa Indonesia</a> ·
  <a href="docs/readme/README.it.md">Italiano</a> ·
  <a href="docs/readme/README.bn-BD.md">বাংলা</a>
</p>

<table>
  <tr>
    <td width="33%" valign="top">
      <b>Right at your cursor</b><br>
      No app window to open.
      The formats appear where you already are, only the ones that make sense for the files you drag.
    </td>
    <td width="33%" valign="top">
      <b>319 formats, no other software</b><br>
      Images, PDF, Word, Excel, PowerPoint, HWP, e-books, archives, fonts, CAD, 3D models and geospatial data work without Office, Hancom Office or LibreOffice.
    </td>
    <td width="33%" valign="top">
      <b>Stays on your computer</b><br>
      Nothing is uploaded.
      Filee works offline and saves the result next to the original.
    </td>
  </tr>
</table>

## See it in action

<p align="center">
  <a href="https://filee.sh"><img src="docs/media/demo-en.webp" alt="Dragging trip.jpg with Ctrl held: a donut of formats opens at the cursor, the file is dropped on PNG, a progress ring completes and trip.png appears" width="820"></a><br>
  <sub>Watch the 27-second video and try the interactive demo on <a href="https://filee.sh">filee.sh</a></sub>
</p>

## Install

Download from [Releases](https://github.com/KnifeLemon/Filee/releases/latest).

<a href="https://apps.microsoft.com/detail/XPDCN05L89WS0C?referrer=appbadge&cid=github&mode=full"><img src="https://get.microsoft.com/images/en-us%20dark.svg" alt="Microsoft Store" width="200"></a>

Or with WinGet:

```powershell
winget install KnifeLemon.Filee
```

- **Windows 10/11**: run `Filee-<version>-win-Setup.exe`, or unzip the `win-Portable.zip` and run `Filee.exe`.
  - On a Windows on ARM PC (Settings → System → About says "ARM-based processor"), take `win-arm64-Setup.exe` or `win-arm64-Portable.zip` instead: it runs natively, not under x64 emulation.
  - Setup is Filee's own installer, in Filee's languages, and needs nothing else on the PC.
  - It can add the Explorer menu, start at sign-in, the `filee` command and optional engines.
  - Silent installs take Inno Setup's switches (`/VERYSILENT /SUPPRESSMSGBOXES`).
- **macOS 13+** (preview): unpack the `osx-arm64` or `osx-x64` package and run `./install.sh`.
  - Or open the `.dmg` and drag Filee to Applications (the `filee` command comes with `install.sh`).
  - The build isn't notarized yet, so allow the first start in System Settings → Privacy & Security → **Open Anyway**.
- **Linux x64/ARM64** (Ubuntu 22.04+): unpack the package and run `./install.sh` (no root, needs Python 3).
  - Drag gestures need X11.
    On Wayland, use the drop zone and the file manager's right-click menu.

Portable releases keep their data beside the app; see [portable mode](docs/PORTABLE.md).

Rolling Filee out at work? [For IT admins](docs/FOR-IT-ADMINS.md) shows how to turn the AI features off for every PC with Group Policy, and how to install the optional engines without internet.

Filee shows new releases in its menu and updates itself (Windows Setup installs, `install.sh` installs on Linux and macOS, and portable copies on Windows and Linux), keeping your settings and engines.
After an update, a few slides show what's new.

**Windows: Filee doesn't start (no window, no error)?**
This happens on Windows 10 that hasn't been updated for a long time, on a PC whose processor supports Hardware-enforced Stack Protection (CET).
Windows turns that protection on but lacks a part that .NET needs, so Filee and Setup stop right away.

- **Recommended:** install the available Windows updates (the latest cumulative update).
- **If updating isn't possible:** turning the protection off for Filee alone usually works.
  Run this in PowerShell as administrator:

```powershell
Set-ProcessMitigation -Name Filee.exe -Disable UserShadowStack
Set-ProcessMitigation -Name filee-cli.exe -Disable UserShadowStack
```

Do the same with Setup's file name (e.g. `Filee-<version>-win-Setup.exe`), or use the portable ZIP, which needs only these two lines.
To undo it, remove the entries in Windows Security → App & browser control → Exploit protection settings → Program settings.

## Features

- **A donut at the cursor**: hold a key, drag files and drop them on a format.
  Only formats that fit the files appear.
- **Straight from the browser**: drag a picture, a link to a file or a download out of Chrome, Edge, Firefox or Safari the same way.
  - Filee saves it to your Downloads folder (or keeps only the converted file) and converts it.
  - Links are downloaded without your browser's sign-in.
- **One toolbar per file type**, arranged by drag and drop, with presets for:
  - quality, size, DPI
  - PDF pages and compression
  - video and audio
  - output folder and file names
- The built-in **GIF** preset for video targets 12 fps and caps the width at 480 px while keeping the aspect ratio.
  The preset editor lets you change *Playback speed*. Frame rate and resolution are set automatically.
  See [FFmpeg encoding settings](docs/ENGINES.md#ffmpeg).
- **A preset gallery**: *Settings → Presets → Preset gallery* installs presets other people shared on [filee.sh/presets](https://filee.sh/presets), next to yours.
  *Export for the gallery…* shares your own.
- **Your own actions**: make a *Run a program* preset in *Settings → Donut toolbar* to run a program or script you chose on the dropped files or folders (once per file, or once with all files).
  Choose its full path, arguments with placeholders (`{input}`, `{inputs}`, `{name}`, `{ext}`, `{dir}`, `{output}`, `{outputDir}`), accepted formats (including `folder`) and output extension.
  Nothing goes through a shell; Filee shows the full command and asks for approval once before an imported or edited preset runs, and never runs such presets in watch folders.
  See [Run a program](docs/ENGINES.md#run-a-program).
- **Two sides to every donut**: press <kbd>Tab</kbd> or turn the mouse wheel while it is open to flip it over to less common formats and tools.
- **Crop before converting**: the Crop slice opens pictures one by one.
  Drag the frame, pick a ratio or a circle, and only that part is saved.
- **Develop camera RAW**: white balance, exposure, shadows and more, with the photo before and after side by side.
- **Clean** covers e-mail addresses, phone and card numbers on a picture and removes its metadata. The text is read on your computer.
- **Sign PDF** puts a drawn, typed or photographed signature on a copy of a PDF (a picture, not a digital signature with a certificate).
- **Clean up PDF** removes the author, comments, attachments and scripts from a PDF; **Rasterize PDF** turns its pages into pictures.
- **Shift dates** corrects the dates of photos taken with a camera set to the wrong time.
- **Cover art** adds, replaces or removes the cover picture of MP3, M4A and FLAC songs without touching their tags, lyrics, chapters or sound.
- **Many files at once**, in parallel.
  Routes with several steps (HWP → HWPX → DOCX) are found automatically.
- **Watch folders** convert every file that lands in them.
- **Recent conversions** on Home, each with a thumbnail: open the result, or open it with another app.
- **A file list on Home**: turn on *Collect dropped files in a list* in General settings, and files dropped on Home (including those dragged from a browser) wait in a list instead of opening the donut.
  Drag the cards or use Alt+↑ / Alt+↓ to set the order, Delete to remove one, and *Choose action* to open the donut for the list in that order.
  The list empties when that conversion completes.
- **Other ways in**: the right-click menu, a keyboard shortcut, the drop zone and the [`filee` command](#command-line).
- Light and dark themes with your own accent colour and donut opacity, in English, Español, 日本語, 한국어, 简体中文, 繁體中文, Polski, हिन्दी, Русский, العربية (right to left), Português (Brasil), Français, नेपाली, ไทย, Türkçe, Português (Portugal), Deutsch, Italiano, Bahasa Indonesia, Tiếng Việt, বাংলা, فارسی (right to left), Монгол and Українська.

## Screenshots

<table>
  <tr>
    <td width="50%"><img src="docs/media/page-toolbar-en.png" alt="Donut toolbar editor with profiles and presets"></td>
    <td width="50%"><img src="docs/media/page-home-en.png" alt="Home screen with the drop zone and recent conversions"></td>
  </tr>
  <tr>
    <td align="center"><sub>Arrange the donut by drag and drop, one profile per file type</sub></td>
    <td align="center"><sub>Home: drop zone and recent conversions</sub></td>
  </tr>
</table>

## Formats

| From | To |
|---|---|
| **Images**: JPG, PNG, WEBP, AVIF, TIFF, BMP, GIF, APNG, ICO, ICNS, JPEG XL, JPEG 2000, PSD/PSB, TGA, PPM, HEIC, QOI, DDS, PCX, MNG, CUR, DPX, …;<br>camera RAW (CR2, CR3, NEF, ARW, DNG, …), DICOM, OpenEXR, HDR, FITS, SRTM elevation tiles (HGT), CALS raster (CAL, CALS), JPEG XR (Windows), iPhone Live Photo (LIVP), Insta360 INSP, Windows program icons (EXE, DLL), Valve Texture VTF (Source engine, Garry's Mod), Blizzard Texture BLP (Warcraft III, World of Warcraft), IFF ILBM / PBM (Deluxe Paint: LBM, ILBM, IFF), Aseprite sprites (ASEPRITE), Krita (KRA) and OpenRaster (ORA) layered art, animated cursor (ANI) read;<br>GIMP XCF and Paint.NET PDN (layers kept between XCF, PDN and PSD) | any of these (HEIC⁵), GIMP XCF, Paint.NET PDN, VTF, PDF, SVG (traced), resized, grayscale;<br>numbered image sequences → MP4, MOV, MKV, WEBM⁵;<br>one picture + one audio file → MP4, MOV, MKV, WEBM⁵;<br>Live/Motion Photos (iPhone, Android) → their video (MP4, MOV⁵), and a video → Live Photo (iPhone) or Motion Photo (Android)⁵, experimental |
| **Vector**: SVG, SVGZ, EMF, WMF, AI/AIT<br>EPS, PS¹<br>CDR, VSD, CGM, ODG, FODG²<br>Obsidian Canvas (JSON Canvas), Excalidraw drawings (`.excalidraw`), draw.io diagrams (`.drawio`, `.dio`), XMind mind maps (`.xmind`), MOL chemical structures (V2000), embroidery designs (52 machine formats including Tajima DST, Janome JEF, Brother PES, Melco EXP, Pfaff VP3, Husqvarna Viking HUS, Brother PEC, Singer XXX and Janome SEW) | PDF (vector), PNG and other images,<br>SVG ↔ SVGZ, SVG → DXF/DWG, PDF → EPS/PS¹, SVG → EMF, WMF, ODG²;<br>Obsidian Canvas → its text as Markdown;<br>embroidery designs: any of the 52 machine formats to any other, with nine popular targets in the Embroidery folder |
| **PDF** | DOCX, XLSX (tables), HWPX, TXT, PNG, JPG, TIFF, CBZ, PPTX (editable slides: text boxes and pictures, or a picture of each page), SVG², PDF/A¹, grayscale¹;<br>merge (in an order you choose first), split (by pages, every N pages, into equal parts or one file per range), page ranges (also odd, even and reverse), flatten, sign, compress (smaller PDFs) |
| **Documents**: DOCX, DOCM, DOTX, EML, Outlook MSG, Outlook PST, XPS, OXPS;<br>OFD (Chinese e-invoices, official documents), Word backup (WBK: DOCX built in, DOC²), generic backup (BAK, detected from its first bytes) read<br>DOC, ODT, FODT, OTT, RTF, WPS, WPD, Pages, ClarisWorks, MacWrite, T602, …² | PDF, DOCX, HWPX, EPUB, TXT, HTML;<br>DOCX, HTML tables → XLSX, ODS, CSV;<br>MSG → EML; PST → ZIP or folder of EMLs<br>ODT, FODT, OTT² |
| **Spreadsheets**: XLSX, XLSM, XLS, XLSB, XLT, ODS, CSV, TSV;<br>OMV (jamovi) read<br>OTS, FODS, Numbers, ET² | PDF, XLSX, ODS, CSV, TSV, JSON, HWPX, HTML<br>XLT, OTS² |
| **Presentations**: PPTX, PPTM, POTX, POTM, PPSX, PPSM<br>PPT, ODP, OTP, FODP, Keynote² | PDF, PNG, JPG, DOCX, HWPX, Markdown (a section per slide, for reveal.js)<br>OTP² |
| **HWP**: HWP, HWPX | PDF, PNG, DOCX, HWPX ↔ HWP, TXT, Markdown, HTML |
| **Text**: TXT, LOG (also CrossOver .cxlog), script source (PY, PAC, BAT, COMMAND, JSP; read, never run), Arduino and Processing sketches (INO, PDE), Tekla Structures reports (XSR), Markdown, HTML;<br>MHTML (saved web pages) read<br>reStructuredText, LaTeX, Org, AsciiDoc, Typst, MediaWiki, DocBook, Jupyter, Textile, man, OPML³ | UTF-8 TXT, PDF, DOCX, HWPX, EPUB<br>each other, PPTX slides³ |
| **E-books**: EPUB, KEPUB, MOBI, AZW3, AZW, AZW4, FB2, CBZ, CBR, CB7, HTMLZ, TXTZ<br>LIT, LRF, CHM, PDB, …⁴ | PDF, EPUB, KEPUB (Kobo), DOCX, TXT, HTML, HWPX<br>MOBI, AZW3⁴ |
| **Video**⁵: MP4, MOV, MKV, WEBM, AVI, WMV, FLV, MPEG, Video CD (DAT), TS, M2TS, 3GP, OGV, VOB, MXF, Y4M, IVF, NUT, …;<br>local HLS playlists (M3U8, unencrypted TS/fMP4 segments in the same folder), Wisenet WAVE / Nx Witness exports (NOV), DVD-Video disc images, folders and discs in the drive (ISO, IFO / VIDEO_TS, the drive itself: choose the title, audio and subtitle tracks) read | MP4 (H.264, HEVC, AV1), WEBM, MOV (H.264, HEVC, HAP), MKV, AVI, MXF, Y4M, IVF, NUT, GIF, APNG, WEBP, MP3, M4A, the sound track as it is, 720p, split into parts;<br>subtitle tracks kept (MKV, MP4, MOV, WebM; Blu-ray and DVD picture subtitles read as text into MP4, MOV and WebM, with OCR);<br>subtitles (SRT, ASS, WebVTT) |
| **Audio**⁵: MP3, M4A, AAC, WAV, FLAC, OGG, OPUS, WMA, AIFF, AMR, GSM, APE, WavPack, TTA, DSD (DSF, DFF), DTS, AC3, E-AC3, …;<br>tracker modules (XM, IT, S3M) read;<br>Standard MIDI files (MID, MIDI), MusicXML (MUSICXML, compressed MXL) read (built in);<br>Audacity projects (AUP4, AUP3) read and mixed down (built in) | MP3, M4A (AAC, ALAC), M4R (iPhone ringtone), WAV, FLAC, OGG, OPUS, AAC, WavPack, TTA, W64, AC3, E-AC3;<br>MIDI → MusicXML sheet music (built in);<br>MusicXML / MXL → MIDI (built in) |
| **Subtitles**: SRT, YouTube captions (SBV), ASS/SSA, WebVTT, SAMI (SMI), LRC, KRC, TTML, MicroDVD, SCC;<br>Blu-ray picture subtitles (SUP), a DVD rip's (VobSub: IDX with its SUB) and a DVD image's or folder's (ISO, IFO / VIDEO_TS) read (with OCR) | each other as UTF-8 (Korean CP949 files read correctly);<br>SUP and DVD (IDX, ISO, IFO) subtitles, and a video's Blu-ray or DVD subtitles (MKV, TS …), → SRT, ASS, WebVTT and the other text formats (with OCR) |
| **Archives**: ZIP, ANSYS Workbench (WBPZ), AI agent skills (SKILL), 7Z, RAR, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, TAR.ZST, GZ, ZST, ISO, CAB, DMG, ALZ, EGG, Garry's Mod addon (GMA), Valve pak (VPK), files packed into a Source map (BSP), …;<br>JAR, NuGet (NUPKG), Android packages (APKS, XAPK, APKM, AAB), Adobe extensions (ZXP), Windows app packages (MSIX, APPX), Windows Installer packages (MSI), BIN/CUE (one data track) read | extract, ZIP, 7Z, TAR, TAR.GZ, GMA;<br>any files → one ZIP; folders → ZIP, ISO (Joliet or UDF 2.01), GMA; BIN/CUE → ISO;<br>a ZIP of pictures → CBZ, a RAR → CBR, as they are |
| **CAD**: DWG, DXF<br>DWFx (Autodesk sheets, to PDF and pictures) read;<br>Gerber PCB layers (GBR, GTL, GBL, GTO, …) read;<br>G-code of 3D printers and CNC machines (GCODE, GCO, NGC) read | PDF, SVG, PNG, DWG ↔ DXF;<br>G-code → toolpath (from above or isometric) or the slicer's preview |
| **Fonts**: TTF, OTF, WOFF, WOFF2, EOT;<br>TTC, FON (Windows bitmap fonts) read | each other;<br>FON → one font per size |
| **Data**: JSON, JSON Lines, YAML, TOML, XML<br>Access database (Jet 4 `.mdb`) read<br>Sogou Pinyin dictionaries (`.scel`) read<br>vCard, iCalendar<br>RIS and BibTeX references (`.ris`, `.bib`) read<br>Electronic invoices (XRechnung, Peppol: UBL, CII `.xml`) read<br>Color palettes: GIMP (GPL), Adobe Color Table (ACT);<br>PAL (raw, JASC, RIFF) read<br>NEXUS, FASTA, PHYLIP (sequence alignments)<br>SnapGene DNA (`.dna`) read<br>Final Cut Pro X timelines (FCPXML 1.6–1.11) read | each other, CSV and XLSX (tables);<br>MDB → JSON (one object keyed by table name);<br>Sogou dictionaries → word list (TXT), Rime dictionary (YAML);<br>vCard, iCalendar ↔ CSV;<br>RIS and BibTeX references → CSV and XLSX (tables);<br>electronic invoices → CSV and XLSX (their lines), PDF, DOCX, HTML, TXT (a page to read);<br>palettes → GPL, ACT, HEX list (TXT, JSON), swatch picture (PNG, SVG, PDF, …);<br>NEXUS, FASTA, PHYLIP ↔ each other;<br>SnapGene DNA → FASTA, GenBank (`.gb`);<br>FCPXML → Final Cut Pro 7 XML (.xml for Premiere Pro / DaVinci Resolve) |
| **3D models**: GLB, glTF, STL, OBJ (+ MTL), 3MF, PLY, studiomdl data (SMD);<br>FBX, 3DS, STEP (.step, .stp, with Mayo), Source engine model (MDL, with its VTF textures) read | each other, PNG preview;<br>MDL → QC + SMDs (decompiled, with physics and animations) |
| **Geospatial vectors**: Shapefile, GeoJSON, KML, KMZ, GPX, RTZ (ECDIS)<br>CSV with coordinates; Garmin FIT, OpenStreetMap (.osm), GeoPackage (.gpkg) read | each other and CSV / XLSX / JSON;<br>projected data (UTM, Web Mercator, Lambert, Albers) comes out as WGS 84 longitude / latitude |

Unmarked formats work out of the box, without Office, Hancom Office or LibreOffice.
Marked ones need an optional engine, downloaded only when needed: ¹ Ghostscript, ² LibreOffice, ³ Pandoc, ⁴ calibre, ⁵ FFmpeg ([details](docs/ENGINES.md)).

## Command line

The `filee` command uses the same engines and presets as the app (Setup or `install.sh` adds it).

```
filee convert photo.heic --to jpg
filee convert *.png --to webp --quality 80 -o converted
filee convert D:\project --recursive --preset merge-pdf --sort name -o out
filee watch D:\Inbox --to pdf --move-originals
```

A folder converted with `--recursive --preset merge-pdf --sort name` becomes one PDF in Explorer's order with one paper size and a bookmark per source file (both optional in the PDF preset).
A *Run a program* preset also works through `filee convert --preset <name>` once you have approved it in the app; `filee watch` refuses it.

Every command and option: [filee.sh/cli](https://filee.sh/cli/) or `filee help`.

Community project, not made by the Filee authors: [Remold](https://github.com/lBRAHIM8323/Remold), a VS Code extension that runs
the `filee` command from the editor.

## Development

Build with the .NET 10 SDK on Windows, macOS or Linux:

```bash
git clone https://github.com/KnifeLemon/Filee.git
cd Filee
pwsh build/fetch-engines.ps1 -Only rhwp,pandoc   # optional engines
dotnet run --project src/Filee.App
dotnet test
```

[Architecture](docs/ARCHITECTURE.md) · [Engines](docs/ENGINES.md) · [Adding a converter](docs/ADDING-A-CONVERTER.md) · [Adding a language](docs/ADDING-A-LANGUAGE.md) · [Contributing](CONTRIBUTING.md)

Pull requests are welcome.
If Filee saves you some clicks, a ⭐ helps other people find it.

## Code signing policy

Filee is developed and published by **Myeonggu Kim** ([KnifeLemon](https://github.com/KnifeLemon)).

- Windows releases are signed with a [Certum](https://www.certum.eu/) open source code signing certificate issued to Myeonggu Kim ("Open Source Developer MYEONGGU KIM").
  - Releases before it, up to 2.0.0, are not signed.
  - SmartScreen can still warn about a new release until it has been downloaded enough ("More info" → "Run anyway").
- macOS packages are ad-hoc signed and not notarized.
- Only files built by this repository's GitHub Actions release workflow are signed, and every release is signed and approved by hand.
  - Libraries and programs their makers signed (.NET, SkiaSharp, ImageMagick, the Microsoft C++ runtime …) keep their own signatures; bundled ones that come unsigned (rhwp, 7-Zip and most libraries) are signed with Filee's certificate, as part of Filee.

### Privacy policy

Filee converts files on your own computer and never uploads them.
It collects no usage data and sends no telemetry.
It connects to the internet only:

- to ask GitHub (`api.github.com`) whether a newer release exists, shortly after start and then every few hours.
  Turn this off in Settings → About ("Check for updates automatically").
- to download an update when you press Update, from GitHub or, on Windows when GitHub doesn't answer, the same file
  from Filee's download server (`dl.filee.sh`).
- to download the conversion engines you choose to install, from the official locations pinned in [`engines.json`](src/Filee.Engines/Infrastructure/engines.json), and the text recognition (OCR) languages a preset uses, pinned in [`ocr-languages.json`](src/Filee.Engines/Infrastructure/ocr-languages.json).
- to load the preset gallery from filee.sh (or GitHub when filee.sh can't be reached), while its window is open.
- to download a link you drag onto Filee from a browser.
- when you click a link, which opens your web browser.

## Sponsor

Filee is free and stays free.
If you'd like to support it, pick whichever way suits you ([Fairy](https://fairy.hada.io/@filee) takes Korean cards and easy-pay).

**Your name or logo here.**
Monthly backers are listed here by name, and sponsors get their logo here and on Filee's About page.
One-time supporters can ask to be listed too.

<!-- sponsors: src/Filee.App/Assets/Sponsors/sponsors.json -->

<p align="center">
  <a href="https://filee.sh/sponsors/#onemira"><picture><source media="(prefers-color-scheme: dark)" srcset="src/Filee.App/Assets/Sponsors/onemira-dark.png"><img src="src/Filee.App/Assets/Sponsors/onemira.png" alt="OneMira" width="200"></picture></a><br>
  <sub>Device provided</sub>
</p>

<p align="center">
  <a href="https://github.com/sponsors/KnifeLemon"><img src="https://img.shields.io/badge/GitHub%20Sponsors-EA4AAA?style=for-the-badge&logo=githubsponsors&logoColor=white" alt="GitHub Sponsors"></a>
  <a href="https://patreon.com/KnifeLemon"><img src="https://img.shields.io/badge/Patreon-000000?style=for-the-badge&logo=patreon&logoColor=white" alt="Patreon"></a>
  <a href="https://ko-fi.com/knifelemon"><img src="https://img.shields.io/badge/Ko--fi-FF6433?style=for-the-badge&logo=kofi&logoColor=white" alt="Ko-fi"></a>
  <a href="https://paypal.me/knifelemon"><img src="https://img.shields.io/badge/PayPal-002991?style=for-the-badge&logo=paypal&logoColor=white" alt="PayPal"></a>
  <a href="https://fairy.hada.io/@filee"><img src="https://img.shields.io/badge/Fairy-2E9E6B?style=for-the-badge" alt="Fairy"></a>
</p>

## License

MIT, © 2026 Myeonggu Kim (KnifeLemon) and Filee contributors.
Bundled third-party components keep their own licenses, listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

<p align="center">
  <a href="https://star-history.com/#KnifeLemon/Filee&Date"><img src="https://api.star-history.com/svg?repos=KnifeLemon/Filee&type=Date" alt="Star history" width="600"></a>
</p>
