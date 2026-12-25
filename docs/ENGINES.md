# Conversion engines

Filee chooses engines automatically. Settings → *Engines* shows their status, lets you change the priority
(higher wins when two engines can do the same conversion), and install or remove the optional engines.

| Engine | How it gets there | Handles |
|---|---|---|
| ImageMagick (Magick.NET) | built in (library) | JPG, PNG, WEBP, TIFF, BMP, GIF, ICO, AVIF, JPEG XL, JPEG 2000, PSD/PSB, TGA, PPM, MNG, QOI, DDS, PCX, CUR, XPM, XBM, WBMP, PAM, PFM, SGI, Sun Raster, MIFF, DPX ↔ each other, and **APNG** (Filee's own reader and writer); HEIC (written with FFmpeg), camera RAW (LibRaw), DICOM (uncompressed ones by Filee's own reader), **FITS** (Filee's own reader; TIFF at the file's own depth by Filee's own writer), **SRTM elevation tiles (`.hgt`)** (Filee's own reader; signed 16-bit GeoTIFF by Filee's own writer), **CALS raster (`.cal`, `.cals`)** (Filee's own Type 1 reader wrapping CCITT Group 4 into TIFF), Photo CD, OpenEXR, Radiance HDR, EMF/WMF (drawn by Filee's [metafile renderer](#emf--wmf-renderer)), the photo of an iPhone LIVP, the merged picture of a Krita KRA or an OpenRaster ORA, a **Paint.NET PDN** (Filee's own reader and writer: layers merged as Paint.NET shows them, or kept between PDN and PSD/PSB), a **GIMP XCF** (Filee's own reader and writer: layers merged as GIMP shows them, or kept between XCF, PDN and PSD/PSB), a **Valve Texture VTF** (Filee's own reader and writer, for the Source engine and Garry's Mod), a **Blizzard Texture BLP** (Filee's own reader, for Warcraft III and World of Warcraft), **IFF ILBM / PBM** (`.lbm`, `.ilbm`, `.iff`; Filee's own reader, for Deluxe Paint on Amiga and MS-DOS), **Aseprite sprites (`.aseprite`)** (Filee's own reader: RGBA, grayscale or indexed pixels; layers and groups with their blend modes and opacity; cels clipped to the canvas; frame durations kept for GIF and other animated formats), the icon of a Windows program or library (EXE, DLL) and a Windows **animated cursor** (ANI, Filee's own reader) read |
| Windows Imaging Component | part of Windows (Windows only) | **JPEG XR** (JXR, WDP, HDP; HDR screenshots of Windows) → the images ImageMagick writes, and PDF, ICNS, HEIC and SVG through PNG; HDR tone-mapped to SDR |
| Vector graphics | built in (Svg.Skia, SkiaSharp, ACadSharp) | **SVG/SVGZ → PDF (vector) and images**, **EMF / WMF → PDF (vector)** ([metafile renderer](#emf--wmf-renderer)), SVG ↔ SVGZ, **SVG → DXF** (→ DWG with the CAD engine), **raster images → SVG (tracing)**, PDF-compatible AI/AIT → PDF, **HP-GL / HP-GL/2 plot files (PLT) → SVG**, PDF and images (pen moves, packed PE polylines, arcs and filled polygons; text labels are not drawn), **Tajima DST, Janome JEF and Brother PES embroidery → SVG** (stitches shaded like thread and DST sequins as discs, or plain lines above 5,000 stitches, a sequin counting as 8, and for DXF / DWG; DST has no thread colours, so a palette colour per thread, JEF and PES in their threads' Janome and Brother chart colours; → PNG, JPG, PDF from there) **and into each other** (Filee's own writers: each thread in the nearest chart colour, a JEF centred in its hoop; DST loses the colours, and its sequins aren't written to JEF or PES), **Obsidian boards (JSON Canvas `.canvas`) → SVG** (→ PDF, PNG, … from there) **and Markdown** (→ DOCX, HTML, TXT, … from there), **Excalidraw drawings (`.excalidraw`) → SVG** (→ PDF, PNG, … from there), **draw.io diagrams (`.drawio`, `.dio`) → SVG** (the first page with something on it; → PNG, JPG, DXF, … from there) **and multi-page PDF**, **MOL chemical structures (V2000 `.mol`) → PNG, SVG** (→ PDF, JPG, … from there), **Gerber PCB layers → SVG** (RS-274X / X2, see [below](#gerber-pcb-layers); → PDF, PNG, DXF from there) |
| ICNS | built in | images → ICNS (16–1024 px), ICNS → images |
| XPS reader | built in (SkiaSharp) | **XPS and OpenXPS → PDF** (vector, text kept as text; → images through PDFium), see [below](#xps-reader) |
| PDFsharp | built in (library) | images → PDF (CMYK pictures stay CMYK; CALS raster embeds its CCITT Group 4 stream directly), merge, split, page ranges, page organising, lossless rotate and crop-box edits, pages per sheet (N-up), spreadsheet print-studio assembly, **compression** (smaller PDFs, see below), **gray PDFs** ([Grayscale PDFs](#grayscale-pdfs)), PDFs without their metadata |
| PDFium | built in (library) | PDF → images (multi-page TIFF/GIF supported); CMYK pages → CMYK JPG/TIFF through Ghostscript when it is installed |
| **HWP text** | built in | **HWP/HWPX → TXT, Markdown, HTML** with the [HWP](#hwp-reader) and [HWPX readers](#hwpx-reader) (pictures in a `<name>_files` folder next to the Markdown, embedded in the HTML); **RTF, Word (DOCX + DOCM/DOTX/DOTM, DOC + DOT, WPS Office WPS) and ODT → TXT** a line per paragraph, as a word processor saves plain text, **and → Markdown** (equations as TeX math) (see [HWP text, Markdown and HTML](#hwp-text-markdown-and-html)) |
| Text & Markdown (Markdig) | built in (library) | **Markdown → HTML, TXT**; **TXT, LOG, CXLOG, PY, PAC, BAT, CMD, COMMAND, LUA, CSS, PS1, SQL, AHK, INI, RSC, C, H, CPP, CC, CXX, HPP, HH, HXX, CS, DART, HQL, DBML, JAVA, INO, PDE, JSP, JSX, TSX, VBS, PATCH, DIFF → UTF-8 TXT**, preserving source text without running scripts (and → PDF through the Filee renderer, → DOCX through the DOCX writer) |
| **Markup languages** | built in | **Jupyter notebooks (IPYNB), OPML, Textile, MediaWiki, reStructuredText, Org, DocBook 5 → Markdown, HTML, TXT and each other**; every document the built-in readers read → each of them; each → DOCX, ODT, HWPX, PDF through the document writers (see [Lightweight markup languages](#lightweight-markup-languages)); **FreeMind / Freeplane (MM), XMind and MindManager (MMAP) mind maps → Markdown, HTML, TXT, OPML** as outlines (see [Mind maps](#mind-maps)) |
| Spreadsheets | built in | **XLSX, XLSB, XLS, XLSB, ODS (+ OTS, FODS), CSV, TSV, OMV (jamovi, read only) → XLSX, XLS, XLT, ODS, CSV, TSV** (one CSV / TSV per sheet; OTS and FODS out through the next engine) |
| **Spreadsheet printing** | built in | **XLSX (+ XLSM/XLTX), XLSB, XLS (+ XLT), ODS (+ OTS, FODS) → PDF** printed the way Excel prints them: page setup, print areas and titles, scaling and fit to pages, page breaks, headers and footers (see [Spreadsheet printing](#spreadsheet-printing)) |
| Office Open XML | built in | **DOCM / DOTX / DOTM ↔ DOCX, XLSM / XLTX ↔ XLSX, PPTM / POTX / POTM / PPSX / PPSM ↔ PPTX** (macros removed for macro-free types) |
| **OpenDocument templates and flat files** | built in | **ODT ↔ OTT ↔ FODT, ODS ↔ OTS ↔ FODS, ODP ↔ OTP ↔ FODP, ODG ↔ OTG ↔ FODG, SXW → ODT, SXC → ODS, SXI → ODP, SXD → ODG** ([StarOffice files](#staroffice-and-openofficeorg-1x-files)) without reading the document into a model, so nothing is lost (see [OpenDocument templates and flat files](#opendocument-templates-and-flat-files)); after the ODT writer and the spreadsheet engine, every document → OTT / FODT and every workbook → OTS / FODS |
| Fonts | built in | **TTF, OTF, WOFF, WOFF2, EOT ↔ each other**; **FON (NE monochrome FNT v2/v3, supported single-byte charsets) and TTC / OTC collections → TTF, OTF, WOFF, WOFF2, EOT only**; CFF (PostScript) outlines become TrueType for TTF and EOT |
| **HWPX writer** | built in | **HWP, DOCX (+ DOCM/DOTX/DOTM), DOC (+ DOT, WPS Office WPS), ODT (+ OTT, FODT), XLSX (+ XLSM/XLTX), XLS, XLSB, ODS (+ OTS, FODS), CSV, TSV, PPTX (+ PPTM/POTX/POTM/PPSX/PPSM), PPT, ODP (+ OTP, FODP), PDF, OFD, UYAP (UDF), HTML, MHTML, EPUB, MOBI/AZW3, FB2, CHM, PDB, PML, TCR, RB, SNB, OEB, HWPX, TXT, Markdown, RTF, mind maps (MM, XMind, MMAP) → HWPX**; reStructuredText, LaTeX → HWPX with Pandoc |
| **DOCX writer** | built in | **DOC (+ DOT, WPS Office WPS), ODT (+ OTT, FODT), HWPX, HWP, PDF, OFD, UYAP (UDF), HTML, MHTML, EPUB, MOBI/AZW3, FB2 (and the older e-books), Markdown, TXT, RTF, XLSX, XLS, XLSB, ODS (+ OTS, FODS), CSV, PPTX (+ variants), PPT, ODP (+ OTP, FODP), mind maps (MM, XMind, MMAP) → DOCX** |
| **RTF writer** | built in | **DOCX (+ variants), DOC (+ DOT, WPS), ODT, HWPX, HWP, PDF, OFD, UYAP (UDF), HTML, MHTML, EPUB, MOBI/AZW3, FB2 (and the older e-books), Markdown, TXT, XLSX, XLS, ODS, CSV, PPTX (+ variants), PPT, ODP (+ OTP, FODP), mind maps (MM, XMind, MMAP) → RTF** (Rich Text Format, see [RTF writer](#rtf-writer)) |
| **UYAP writer** | built in | **DOCX (+ variants), DOC (+ DOT, WPS), ODT (+ OTT, FODT), RTF, HWPX, HWP, PDF, OFD, HTML, MHTML, EPUB, MOBI/AZW3, FB2 (and the older e-books), Markdown, TXT, XLSX, XLS, ODS, CSV, PPTX (+ variants), PPT, ODP (+ OTP, FODP), mind maps (MM, XMind, MMAP) → UDF** (the UYAP Document Editor's file, see [UYAP writer](#uyap-writer)) |
| **ODT writer** | built in | **DOCX (+ variants), DOC (+ DOT, WPS), HWPX, HWP, PDF, OFD, UYAP (UDF), HTML, MHTML, EPUB, MOBI/AZW3, FB2 (and the older e-books), Markdown, TXT, RTF, XLSX, XLS, ODS (+ OTS, FODS), CSV, PPTX (+ variants), PPT, ODP (+ OTP, FODP), mind maps (MM, XMind, MMAP) → ODT** (OpenDocument text, LibreOffice Writer) |
| **PPTX writer** | built in | **Markdown, DOCX (+ variants), DOC (+ DOT, WPS), ODT (+ OTT, FODT), HWPX, HWP, OFD, HTML, MHTML, EPUB, MOBI/AZW3, FB2 (and the older e-books), TXT, RTF, XLSX, XLS, ODS (+ OTS, FODS), CSV → PPTX slides** (a slide per heading, Pandoc's rules; Pandoc's markup languages too when Pandoc is installed); **PPT → PPTX** as the [PPT reader](#ppt-reader) translates it; **ODP, OTP, FODP, SXI → PPTX, PPSX, POTX (+ PPTM, PPSM, POTM)** slide for slide, with masters, layouts, charts and notes (see [Decks as PPTX](#decks-as-pptx)); a deck with animations, videos or form controls keeps LibreOffice's route where it is installed |
| **ODP writer** | built in | **PPTX (+ PPTM/POTX/POTM/PPSX), PPT → ODP, OTP, FODP** with masters, shapes, pictures, tables, lists, speaker notes and hidden slides; **Markdown, DOCX (+ variants), DOC (+ DOT, WPS), ODT (+ OTT, FODT), HWPX, HWP, OFD, HTML, MHTML, EPUB, MOBI/AZW3, FB2 (and the older e-books), TXT, RTF, XLSX, XLS, ODS, CSV → ODP slides** laid out as the PPTX writer lays them out (see [ODP writer](#odp-writer)); a deck with what the slide model leaves out (charts without a picture, effects, 3D) keeps LibreOffice's route |
| PDF text | built in (PdfPig) | **PDF → TXT, Markdown** (reading order, also two columns; Markdown keeps headings, emphasis, links and the pictures; no OCR) |
| PDF slides | built in (PdfPig, PDFium) | **PDF → PPTX**: each page rebuilt as an editable slide (text boxes with the PDF's fonts, pictures, shapes, ruled tables); or, as a preset option, a picture of each page with its text in the speaker notes |
| PDF tables | built in (PdfPig) | **PDF → XLSX, ODS, CSV** (#267): each table drawn with lines on its own sheet, numbers and dates as real values, merged cells and column widths kept |
| **PostScript writer** | built in | **PDF → PS (LanguageLevel 3), EPS** (one per page) without Ghostscript: vectors, text with its embedded fonts, pictures, shadings, patterns; pages with transparency as pictures (see [PDF → PostScript and EPS](#pdf--postscript-and-eps)) |
| Document tables | built in | **DOCX (+ DOCM/DOTX/DOTM), DOC (+ DOT/WPS), ODT (+ OTT, FODT), RTF, HWP, HWPX, HTML, MHTML, UYAP (UDF) → XLSX, ODS, CSV** (#1016, #1588): each table on its own sheet, numbers and dates as real values, merged cells, borders, fill, alignment and column widths kept |
| E-mail | built in (MimeKit, MsgReader) | **EML, Outlook MSG → HTML** (headers + body, inline pictures), **TXT**, **ZIP** (the attachments); **MSG → EML**; **Outlook PST → ZIP / folder** (one EML per message, in its PST folders); **MHTML → HTML** (the saved page in one file, pictures inlined; on to PDF, DOCX, HWPX, TXT, Markdown, EPUB from there) |
| Signed files | built in (System.Security.Cryptography.Pkcs) | **P7M → the signed file inside** (CMS / PKCS #7, CAdES: Italian e-invoices `*.xml.p7m`, signed PDFs `*.pdf.p7m`), then on from its format (P7M → PDF → JPG); the signature isn't checked |
| Data | built in (System.Text.Json, YamlDotNet, Tomlyn, System.Xml) | **JSON, JSON Lines, YAML, TOML, XML, CSV ↔ each other** (CSV for tables); **vCard, iCalendar ↔ CSV**; **RIS references (.ris) → CSV**; **property lists (.plist, XML and binary) → each of them and TXT**; **Access Jet 4 databases (.mdb) → JSON**; **Sogou Pinyin dictionaries (.scel) → TXT, Rime YAML**; **NEXUS, FASTA, PHYLIP sequence alignments ↔ each other**; **SnapGene DNA (.dna) → FASTA, GenBank (.gb)**; FreeMASTER oscilloscope TXT → CSV; spreadsheets, contacts and events reach JSON / YAML / TOML / XML through CSV |
| Final Cut Pro XML | built in | **Final Cut Pro X timelines (`.fcpxml`, 1.6–1.11) → Final Cut Pro 7 XML (`.xml`, `<xmeml version="4">`)** for Adobe Premiere Pro and DaVinci Resolve: sequence frame rate and timecode, spine clips, gaps, connected clips on higher video / extra audio tracks, synchronized clips (`sync-clip`) with their video and separate sound trimmed to the sync clip's window, disabled clips, stereo audio tracks linked to picture; clips with only their picture or only their sound on (`srcEnable`), the picked clip of an audition; transitions become cuts, speed changes stay normal speed, and the first project sequence is converted. Titles, generators and multicam (`mc-clip`) are left out, with a notice; clips connected to a title or a multicam clip are kept |
| **E-books** | built in | **EPUB, MOBI/AZW/AZW3/PRC, FB2, HTMLZ, TXTZ, CHM, PDB, PML, TCR, RB, SNB, OEB → EPUB, AZW3, MOBI, PDB, PML, TCR, RB, SNB, HWPX (→ PDF), TXT, HTML, Markdown, FB2, HTMLZ, TXTZ**; HTML, Markdown, TXT, DOCX → EPUB/AZW3/MOBI/PDB/PML/TCR/RB/SNB/FB2/HTMLZ/TXTZ; HTML → TXT; comics CBZ/CBR/CB7/CBT/CBC → PDF, EPUB, CBZ; PDF → CBZ; ZIP → CBZ, RAR → CBR (copied as they are); AZW4 → PDF; **EPUB ↔ KEPUB** (Kobo) |
| **Drawings** | built in | **Visio VSDX, ODG, OTG, FODG → PDF, SVG, PNG** with the slide renderer (a page per drawing page; see [Drawings](#drawings-visio-odg)); **XPS, OpenXPS → PDF, SVG, PNG** with Filee's own XPS reader ([XPS reader](#xps-and-openxps-reader)); **OFD → PDF, SVG, PNG**, every page as the file places it ([OFD pages](#ofd-pages-pdf-and-pictures)); **Excel chart templates (CRTX) → PDF, SVG, PNG** with the [chart drawer](#charts); **interactive whiteboards (IWB) and SMART Notebook → PDF, SVG, PNG, ODP, PPTX (+ PPSX, POTX, PPTM, PPSM, POTM)** ([Interactive whiteboards](#interactive-whiteboards-iwb-smart-notebook)); **mind maps (FreeMind / Freeplane MM, XMind, MindManager MMAP) → PDF, SVG, PNG** drawn as maps, a page per sheet ([Mind maps](#mind-maps)); **SVG, EMF, WMF, VSDX, PDF, slide decks, whiteboards and mind maps → ODG, OTG, FODG** ([ODG output](#odg-output)); **SVG, VSDX, ODG, whiteboards and mind maps → EMF, WMF**, and **EMF ↔ WMF**, with Filee's own metafile writers ([EMF / WMF output](#emf--wmf-output)); a binary `.vsd` and a drawing with what the readers don't draw yet (charts, OLE objects, 3D) keep LibreOffice's route |
| **DjVu** | built in | **DjVu (.djvu, .djv; one page, bundled or indirect; standalone IW44 pictures .iw4, .iw44) → PDF** (the layers kept: background JPEG, 1-bit JBIG2 / G4 masks, one shared JBIG2 dictionary per DjVu dictionary; the hidden text searchable; links, bookmarks, initial zoom and metadata) and **PNG, JPG, TIFF** pictures of the pages (#346; see [DjVu](#djvu)) |
| HLS playlists | built in | **M3U8 → TS or MP4** (local, unencrypted HLS playlists whose MPEG-TS or fragmented MP4 segments sit in the same folder), joined by byte-concatenation without FFmpeg, then converted on through FFmpeg's video/audio routes |
| CAD (ACadSharp + built-in renderer) | built in (library) | **DWG ↔ DXF**; DWG/DXF → **PDF** (vector), **SVG**, PNG, JPG, WEBP, TIFF, BMP, GIF, ICO, AVIF |
| G-code | built in | **G-code (3D printers, CNC machines) → PDF** (vector), **SVG**, PNG, JPG, WEBP, TIFF, …: the toolpath from above or isometric, or the preview the slicer saved in the file |
| **Subtitles** | built in | **SRT, ASS/SSA, WebVTT, SAMI (SMI), LRC, KuGou KRC, TTML, MicroDVD, SCC → SRT, ASS, WebVTT, SAMI, LRC, TTML, MicroDVD, TXT**, always UTF-8 (Korean CP949 / EUC-KR files read correctly); **Blu-ray picture subtitles (`.sup`)** read by Filee's own PGS reader, and **the subtitles of a DVD image or folder (`.iso`, `.ifo`)** by its DVD subpicture reader, text recognized with Tesseract or Apple Vision (see *Text recognition (OCR)*) |
| Color palettes | built in | **PAL (RIFF, JASC-PAL or a raw 768-byte palette), GIMP GPL, Adobe ACT → GPL, ACT**, a list of HEX codes (**TXT, JSON**) or a **swatch (SVG**; → PNG, JPG, PDF from there), see [below](#color-palettes-pal-gpl-act) |
| **MIDI** | built in | **Standard MIDI files (`.mid`, `.midi`, format 0 and 1, or RIFF RMID) → MusicXML 4.0 partwise (`.musicxml`)**, see [below](#midi--musicxml) |
| **Audacity projects** | built in | **Audacity 3 and 4 projects (`.aup3`, `.aup4`) → 32-bit float WAV**, then FFmpeg to the other audio formats, see [below](#audacity-projects) |
| 3D models (SharpGLTF for glTF) | built in (library) | **GLB, glTF, STL, OBJ (+ MTL), 3MF, PLY ↔ each other**; FBX, 3DS → each of them; → PNG, JPG, … (an isometric preview) |
| Pictures to 3D relief | built in | **PNG, JPG, WEBP, … (every picture ImageMagick reads) → GLB, glTF, STL, OBJ, 3MF, PLY**: a relief, brighter areas higher |
| **Geospatial vector data** | built in | **GeoJSON, KML, KMZ, GPX, RTZ, Shapefile ↔ each other and CSV** (longitude / latitude or WKT); Garmin FIT (activities), OpenStreetMap XML (`.osm`) and OGC GeoPackage vector tables (`.gpkg`), all read only, → each of them and CSV; projected Shapefiles and GeoPackages (UTM, Web Mercator, Lambert, Albers) are converted to WGS 84; through CSV to XLSX, JSON, … (see below) |
| **Filee renderer** | built in | **HWPX, HWP, Word documents (DOCX and DOC), ODT (+ OTT, FODT), RTF, TXT, Markdown, HTML, e-books, CSV / TSV, UYAP (UDF), the markup languages Filee reads itself (and Pandoc's formats) → PDF** with Filee's own layout engine; **PPTX, PPTM, POTX, POTM, PPSX, PPT ([PPT reader](#ppt-reader)), ODP, OTP, FODP ([ODP / ODG reader](#odp--odg-reader)) → PDF, PNG, JPG** with its slide renderer; files with what it doesn't draw yet go to LibreOffice when it is installed, else it draws them all the same and the result says what was left out (see [Filee renderer: PDF output](#filee-renderer-pdf-output) and [slides](#filee-renderer-slides)) |
| Archives | built in (SharpCompress, DiscUtils, .NET and Filee's own readers and writers) | **in-process**: ZIP (including ANSYS Workbench WBPZ and Adobe ZXP, and Windows app packages MSIX / APPX), Minecraft and Modrinth packs, Garry's Mod addons (GMA), Valve paks (VPK), the files packed into Source maps (BSP), 7Z (solid ones too), RAR, TAR (+ GZ/BZ2/XZ/Z/7Z/LZ/ZST), GZ, BZ2, XZ, LZMA, Z, ZST, lzip, CPIO, DEB, RPM, ISO (UDF discs too), IMG, DMG and SquashFS (Snap, AppImage) disk images, split (.001), ALZ, EGG, CAB, LHA, ARJ (see [Archives](#archives)) **→ folder, ZIP, 7Z, TAR, TAR.GZ, TAR.BZ2, TAR.XZ, BZ2, XZ, the packs, GMA** (in-process); "Compress into one archive" for any files |
| LibreOffice | **optional download** (~370 MB, 1.1 GB on disk) | older and rare formats: Word 6.0 / 95 and Works documents, PowerPoint 95 and older PPT, binary Visio (`.vsd`), and ODP / ODG with what Filee doesn't draw yet (charts, OLE objects, 3D) → PDF; Word documents, ODT, presentations and workbooks with what the Filee renderer or the sheet printer doesn't draw yet → PDF; PPT, RTF and OpenDocument to each other, output as DOCX/ODT/ODS, and ODP for what the [ODP writer](#odp-writer) doesn't take (Keynote, decks with charts, effects or 3D), PPTX for OpenDocument presentations with what the [PPTX writer](#decks-as-pptx) leaves out (animations, videos, form controls); read-only formats (see below) → PDF and their kind's editable formats; SVG → EMF/WMF and → ODG for what the [drawing engine](#odg-output) checks off, and EMF+ only files |
| Pandoc | **optional download** (~42 MB, 240 MB on disk) | Markdown ↔ DOCX/ODT, DOCX/ODT/HTML/RTF → Markdown, HTML ↔ DOCX/ODT, markup languages (LaTeX, AsciiDoc, Typst, man; and RTF / EPUB from the built-in ones) ↔ Markdown/HTML/DOCX/ODT and each other (and → RTF, EPUB, TXT); their AST feeds the built-in PPTX writer (Pandoc's own slides only where Filee assumes a Pandoc that isn't installed) |
| Ghostscript | **optional download** (~20 MB, 31 MB on disk) | EPS/PS → PDF, PostScript-based AI/AIT → PDF (images through PDF and PDFium), EPS/PS → PNG; PDF → EPS/PS only when moved above the built-in PostScript writer; smaller PDFs when a preset asks for it; PDF/A-2b for what the built-in PDF/A writer refuses; renders CMYK PDF/AI pages for CMYK JPG/TIFF |
| Tesseract | **optional download** (~50 MB, 160 MB on disk; each language 0.4–10 MB when first used) | **text recognition (OCR)**: scans and pictures → searchable PDF, and their text into DOCX, TXT, Markdown and HWPX ("Recognize text" in the preset, see below); **Blu-ray (`.sup`) and DVD (`.iso`, `.ifo`) picture subtitles, and a video's (MKV, TS …), → SRT, ASS, WebVTT, … and TXT** |
| Windows text recognition | part of Windows 10 and 11 (Windows only) | **text with word boxes for Clean** (Windows.Media.Ocr, the languages of the user's profile, no download; pictures only; see *Clean tool* in ARCHITECTURE.md) |
| Apple Vision | part of macOS (Mac only) | **text recognition (OCR) on a Mac**, the same step as Tesseract without a download (scans, pictures, Blu-ray `.sup` and DVD subtitles); Tesseract reads the languages Vision doesn't (see "Apple Vision on macOS") |
| FFmpeg | **optional download** (~100 MB, 272 MB on disk) | **all video and audio**: video ↔ video (H.264, HEVC, AV1), video → animated GIF / APNG / WebP, a still frame or every frame, audio and subtitle extraction, audio ↔ audio (also APE, WavPack, TTA, DSD, DTS, ALAC, …), GIF, APNG and photos → MP4/WEBM/MOV, Live / Motion Photos → their video, a clip of a video → an iPhone Live Photo or Android Motion Photo (experimental), images → HEIC, clips or audio files joined into one, pictures → a slideshow MP4, numbered image sequences → video (MP4/MOV/MKV/WebM), a video split into parts every so often or into equal parts (copied, not encoded), copies without metadata (see "Media tools") |
| Calibre | **optional download** (~297 MB on Windows, 660 MB on disk) | rare e-book formats: LIT, LRF → EPUB (CHM, PDB, PML, RB, SNB, TCR, OEB too, below the built-in readers); EPUB → LIT, LRF (MOBI, AZW3, PDB, PML, RB, SNB, TCR too, below the built-in writers); LIT, LRF → PDF |
| Mayo | **optional download** (Windows x64 and Windows 11 on ARM: ~46 MB download, ~115 MB on disk. Linux x64 and ARM64: ~47–50 MB download, ~140 MB on disk.) | **STEP (.step, .stp) → GLB**. The built-in 3D engine converts that GLB to other meshes and pictures, with a picture route to PDF. |
| WeasyPrint | **optional download** (Windows only for now; ~32 MB, 65 MB on disk) | **HTML, Markdown, EML, MSG, MHTML → PDF** laid out as a browser prints them (headings, tables, bold, Arabic and Indic shaping), instead of the built-in route; nothing changes without it (see below) |
| Whisper | **optional download** on Windows (~157 MB with model, ~160 MB on disk); on Linux and macOS your own `whisper-cli` and model | **Speech-to-text transcription**: video and audio → SRT subtitles or plain TXT in ~100 languages using OpenAI Whisper (whisper.cpp); runs locally and offline; needs FFmpeg |
| ExifTool | **optional download** (~11 MB on Windows, ~8 MB elsewhere; 30 MB on disk) | **the Metadata tool**: reads every metadata field of pictures, PDFs, video and sound, and writes changes into a copy in the file's own format without re-encoding it (JPG, PNG, TIFF, WEBP, HEIC, AVIF, JPEG XL, GIF, PSD, camera RAW, PDF, MP4, MOV, M4A, 3GP, …; not MP3, FLAC, WAV, MKV, AVI or BMP, which it shows read-only). Without it the Metadata tool shows the common fields of pictures and PDFs and offers it **Shift dates** reads and writes the dates of photos through it too (100 files to a read, a run that fails read again a file at a time; EXIF, XMP and IPTC dates and their zones, years 1 to 9999; never GPS dates, maker notes or videos; the dates on disk only with *Replace the original*; see ARCHITECTURE.md, *Shift dates tool*); without it that window offers it the same way. |
| **Metadata** | built in | **Remove location** and **Remove everything** of the Metadata tool for **JPG, PNG, APNG, WEBP, GIF, HEIC and AVIF**, with or without ExifTool, the picture's bytes unchanged (see [Removing the location or all metadata](#removing-the-location-or-all-metadata)); without ExifTool also the **common fields** of these, TIFF and PDF, which it changes in **JPG, PNG, APNG, WEBP and PDF** (see [The common fields without ExifTool](#the-common-fields-without-exiftool)) |

DOCX, DOC, ODT, XLSX, XLSB, XLS, ODS, PPTX, PPT and ODP → PDF need neither Microsoft Office nor LibreOffice: they are read
in-process (and VSDX and ODG drawings → PDF, SVG and PNG, see [Drawings](#drawings-visio-odg)).
Documents and slides are laid out by the [Filee renderer](#filee-renderer-pdf-output); spreadsheets are printed by Filee's own print engine
(Excel's page logic, see [Spreadsheet printing](#spreadsheet-printing)). Anything the built-in readers understand
(including PDF) is written as DOCX by the DOCX writer, as ODT by the ODT writer and as PPTX slides by the PPTX writer
(PDF has its own slides, see [PDF → PPTX](#pdf--pptx)).
LibreOffice's and Pandoc's costs are set so the built-in route always wins where one exists.

The Filee renderer and the spreadsheet print engine shape text with HarfBuzz, so Arabic, Hebrew, Indic or Thai text needs
no other engine either.

All built-in document readers are registered in one place, `Hwp/Hwpx/DocumentReaders.cs` (format id → reader, and
which formats need Pandoc). The HWPX, DOCX and ODT writers take their input formats from it: adding a reader there is
one line and makes every writer (the PPTX writer too, which leaves out PDF and the presentations themselves) and
every route through them accept the format.

Every engine is built in or downloaded into Filee's own folder, so a conversion behaves
the same on every PC. An external engine is looked for in this order:

1. a copy the user picked in Settings → *Engines*;
2. Filee's own copy (downloaded);
3. a copy already on the computer: on `PATH`, in Homebrew's and the usual Unix folders, or where the LibreOffice,
   calibre, Ghostscript and Tesseract installers put it. Not for WeasyPrint (see *WeasyPrint*) or Mayo: only
   Filee's copy or the copy the user picks is used, never one installed on the PC. On Windows, FFmpeg, Tesseract and
   Whisper are also looked for last in the native environments (`ucrt64`, `clang64`, `mingw64`, with `clangarm64` first
   on ARM64) of an MSYS2 installed with its installer, found from its Windows uninstall record. An MSYS2 unpacked from
   the self-extracting archive leaves no uninstall record, so put its environment's `bin` folder on `PATH` or pick the
   program with *Use my copy…* in Settings → *Engines*. MSYS2's `whisper.cpp` package ships no model, so Whisper still
   needs a `ggml-*.bin` model before it is usable.

Settings → *Engines* shows every engine that works as "Ready" (green, or amber while its card recommends an update),
with where it comes from underneath ("Filee's download", "On this computer", "Your copy", with the folder and version),
and a note when a copy is older than the one Filee is tested with. Filee's download is offered over a copy on the
computer only when that copy is older, or when its version can't be read (it may not start at all, or tell no version,
as an FFmpeg nightly named by date or Upscayl), once its version check has come back. When Filee's download is installed
and a copy that runs is also on the computer, the card says so and offers to use that copy instead, which removes
Filee's download (`EngineInstaller.StatusOf` reports it as `EngineCopy.OtherFolder`). Only where Filee's download is
that one program: on Windows, Whisper's (with its model), Ghostscript's and Upscayl's (with a C++ runtime) have parts the copy on the computer doesn't, so none is offered there. The copy is
started again just before Filee's download is removed, and Filee's download is kept if it no longer starts. A copy whose
folder or programs lead (through links at any level) to a folder with Filee's installed marker is Filee's own download
reached by another path, not another copy; a wrapper script that runs Filee's download can't be told apart.

Where Filee has no download of an engine (FFmpeg, Ghostscript and Tesseract on macOS, LibreOffice, Ghostscript and
Tesseract on Linux),
step 3 is how it is found. Microsoft Office
and Hancom Office are never used, even when installed. Running from source, the repository's `engines/` folder
(filled by `build/fetch-engines.ps1`) is used.

## Limits: too large or too complex

The built-in readers and writers refuse a hostile or absurd file with one of two keys, so the message says why:

- `error.document_too_large` for its **size**: bytes a part, a stream or the package unpacks to, the inflate ratio,
  files in a package, pages and slides, pixels, sheets, cells and rows by count, characters of text
  (`DocumentLimits.TooLarge`, `BoundedXml`, `UnpackLimit`, the e-book unpackers).
- `error.document_too_complex` for its **structure**: nesting of any kind (XML elements, tables, groups, storages,
  inheritance), paragraphs, objects, shapes, points, records, XML elements by count, drawing operations, the
  layout's time and stuck pages (`DocumentLimits.Exceeded`).

Column numbers and spans past the grid (16,384 columns, `DocumentLimits.MaxTableColumns`; a sheet's 1,048,576 rows)
are **cut at its edge, not refused**: a span ends there, a cell naming a column past it goes to the last column of a
document table, and what still lies past the edge is left out, as in the spreadsheet readers. One such number costs a
damaged file nothing to write, and Excel and Calc open a file that is too wide or too long for them the same way
(loading what fits). What a big grid costs is bounded by the cell counts instead (`HwpxWriter.MaxTableCells`, the
ODS repeat limit, the RTF reader's cells), which refuse with `error.document_too_large`. Damaged files that break the
format's rules fail with `InvalidDataException` either way.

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
- LibreOffice and calibre (Windows) come as MSIs and are unpacked with an administrative install
  (`msiexec /a`): files only, no registry entries, no admin rights. LibreOffice's help, gallery and most dictionaries are removed afterwards
  (~500 MB). msiexec gets the real paths of the package, the target and its log: the Windows Installer service won't
  follow a junction a user made (error 1620 or 1622, #527), as when `AppData\Local` was moved to another drive.
- Mayo comes as a ZIP on Windows and an AppImage on Linux. The AppImage is never run: Filee's own
  SquashFS reader unpacks it (`appimage` kind), and its `usr` folder is installed, with `bin/mayo-conv`, the bundled libraries
  and their notices. So FUSE isn't needed.
- Ghostscript comes from conda-forge (Artifex publishes only an NSIS installer): a `.conda` package is a zip with a
  zstd tarball, of which only `Library/bin` is unpacked (SharpCompress; `fetch-engines.ps1` uses Windows' `tar.exe`).
  Its fonts and resources are compiled into `gsdll64.dll`. The Microsoft C++ runtime it was built against
  (`vcruntime` component) is copied next to `gswin64c.exe`, so it runs on PCs without the VC++ Redistributable.
- Tesseract is UB Mannheim's Windows build (the one Tesseract's documentation points to), published only as an NSIS
  installer. It is never run: Filee's own NSIS reader writes the files its script puts in `$INSTDIR` (`nsis` kind, see
  [NSIS installers](#nsis-installers)), and the training programs, manuals,
  installer files and bundled language data are removed (`TrimTesseract`, ~80 MB). The languages come from
  `tessdata_fast` 4.1.0, pinned like the engines in `Infrastructure/ocr-languages.json` (`traineddata` kind, one
  folder per language under `engines/ocr-languages`), and are downloaded the first time a preset uses one.
- ExifTool is Phil Harvey's Windows build (a Perl bundled with it), whose `exiftool(-k).exe` is renamed `exiftool.exe`:
  the "-k" makes it wait for a key before it exits. On macOS and Linux it is the Perl distribution
  (`Image-ExifTool-*.tar.gz`), run by the Perl both come with.

- **AppImages** (`EngineInstaller.UnpackAppImageAsync`, for programs whose makers publish Linux builds only so) are not run
  and need no FUSE:
  `Archives/AppImage.cs` finds the SquashFS image where the ELF program in front of it ends and writes the `usr` folder
  with Filee's own reader ([Disk images](#disk-images)). Files keep their Unix permissions (never set-user-ID, always
  readable and writable by the user), links are made last and only when they stay inside the folder (a target with `..`
  after a name is left out, since that name may be a link itself); on Windows a link becomes a copy. A full disk or a
  damaged image is an error, and the copy in use stays. No engine uses it yet.

### NSIS installers

`Archives/NsisReader.cs` reads NSIS installers (Tesseract's Windows build) without running them. It is Filee's own,
written from the format description. Its users: the engine installer (`EngineInstaller.UnpackNsisAsync`, with
`NsisScope.InstallDir`: only what goes into `$INSTDIR`) and the archive engine, which unpacks setup programs (#1369,
below; `NsisScope.Everything` also writes `$PLUGINSDIR\…`, as 7-Zip does).

- The first header is looked for at every 512-byte boundary; its flags and the CRC-32 (from offset 512 to the end of
  the data, unless flag 4 turns it off) are checked.
- Solid installers (one stream) and non-solid ones (a block per file); the compression is told from the data: LZMA
  (with or without the x86 BCJ filter byte), NSIS's bzip2 framing (`Bzip2Decoder.DecompressNsis`: no stream header,
  no block CRCs or randomised bit), raw deflate, and stored blocks.
- The header block's entries are read in order, without taking jumps (as 7-Zip does): SetOutPath, File and, in NSIS
  3, WriteUninstaller (the uninstaller data is written as it is). Strings are NSIS 3 Unicode, NSIS 3 ANSI or NSIS 2
  ANSI (read as Latin-1), with variables, `$OUTDIR`, shell folders and language strings. A leading `$INSTDIR\` is
  dropped; a plug-in DLL extracted again with the same data is one file, the same name with other data `name_1`.
- Not read: NSIS 1.x scripts, Jim Park's Unicode 2.46 build, ANSI code pages, empty folders (CreateDirectory), NSIS
  2's uninstaller.
- Hostile input: the header block is refused over 64 MB before anything is read and its buffer grows only as data
  arrives; every count, offset and block size is checked against what it points into; overlapping solid offsets,
  4 GB sizes and LZMA dictionaries over `LzmaDecoder.MaxDictionary` are refused. Decoded bytes (skipped ones too)
  count against the bomb ratio, written bytes go through `UnpackBudget`, names through `CheckListing` and
  `ResolveEntryPath`; a `$OUTDIR` that keeps doubling is refused as a name too long. Errors are
  `InvalidDataException`s with the usual `ArchiveSafety` reasons.
- Compared with 7-Zip 26.05 on the pinned Tesseract 5.4.0.20240606 installer (solid LZMA, NSIS 3 Unicode): the same
  139 files and 249,571,062 bytes, every SHA-256 equal, and the same times where the script gives one. It takes 20.5 s against 7-Zip's 5.0 s,
  nearly all in the shared LZMA decoder.
- Tests: `NsisReaderTests` (installers built in code by `NsisBuilder`: every compression, solid and not, the string
  formats, the hostile cases, an `InstallAsync` of a fake Tesseract package, and the real installer
  when `build/.cache` or `FILEE_TESSERACT_INSTALLER` has it, compared with 7-Zip's output), `NsisFuzzTests`.
- `build/fetch-engines.ps1 -Only 7zip,tesseract` still unpacks Tesseract with 7-Zip for development: the script can't
  call Filee's reader without building Filee first.

### Microsoft C++ runtime (Windows)

Programs built with Visual C++ import `MSVCP140.dll` / `VCRUNTIME140.dll`, which a fresh Windows does not have (they
come with the Visual C++ Redistributable). Windows looks for a program's DLLs in its own folder first, so Filee puts
the runtime next to every program that needs it and does not ship it (`Infrastructure/AppLocalRuntime.cs`):

| Binary | Runtime |
|---|---|
| Ghostscript (download) | `vcruntime` component copied next to `gswin64c.exe` (`EngineInstaller`, `fetch-engines.ps1`) |
| LibreOffice (download) | its own copy, which the administrative install leaves in `System64`, copied into `program/` (`EngineInstaller`, `fetch-engines.ps1`; `LibreOfficeConverter` also repairs a copy installed by an earlier Filee) |
| calibre (download) | ships its own next to its programs (`app/bin`) |
| Mayo (download) | ships its own Microsoft Visual C++ runtime DLLs next to mayo-conv.exe |
| WeasyPrint (download) | ships its own (the MinGW / UCRT runtime and `VCRUNTIME140.dll` of its Python) in `_internal` |
| FFmpeg (GyanD), Tesseract (UB Mannheim, MinGW), Pandoc, PDFium, SkiaSharp / HarfBuzz, Magick.Native, the Explorer menu DLL, .NET | import neither (static runtime or MinGW / GHC builds) |

Nothing loaded into `Filee.exe` or `filee-cli.exe` imports the runtime (Unhwp's `unhwp.dll` did, until the built-in
[HWP text](#hwp-text-markdown-and-html) export replaced it), so none is copied next to them.

No package contains a program that needs the runtime; `EngineInstaller` copies it with each download.
When a DLL is still missing, Windows does not start the program and reports `0xC0000135` (STATUS_DLL_NOT_FOUND;
`0xC0000139` for an outdated one) as its exit code: `ProcessRunner` and `FfmpegRunner` turn that into
`error.runtime_missing` ("A Microsoft Visual C++ runtime file this engine needs is missing or outdated …", with the
program and the code in brackets) instead of the raw exit code. To check binaries after an engine update, list the DLLs each `.exe` / `.dll` imports (its PE import
table, e.g. `dumpbin /dependents`) and look for `MSVCP140*.dll`, `VCRUNTIME140*.dll` or `CONCRT140.dll`.

To bump a version, change `url`, `sha256` and `size` in engines.json together, run
`pwsh build/fetch-engines.ps1`, test, and update `THIRD-PARTY-NOTICES.md`. Then run `pwsh build/mirror-engines.ps1` so Filee's mirror has the
new file: when a pinned URL stops working, the app and `fetch-engines.ps1` take the file from
`https://dl.filee.sh/engines/<sha256>/<file name>` (Cloudflare R2, bucket `filee-downloads`) and check the same SHA-256.
LibreOffice is pinned to its permanent archive, `downloadarchive.documentfoundation.org/libreoffice/old/<build>/`, where
`<build>` is the full build number (26.2.6.3): `download.documentfoundation.org/libreoffice/stable/` drops a version as
soon as the next one comes out, and a URL there stops working in released copies of Filee (#1474). The file in the
archive is the same one, so its `sha256` and `size` stay; check them against the archive's `.sha256` file.

## Linux builds for older glibc

Linux packages run on Ubuntu 22.04 (glibc 2.35). SharpHook's native libraries are packaged as they come
from NuGet: SharpHook 8.0.0 built its X11 back ends against glibc 2.38, 8.0.1 needs glibc 2.34 at most again.

`build/check-elf-glibc.py` lists the newest GLIBC version every ELF file in the package needs and fails above 2.35,
and the packages are unpacked and started on Ubuntu 22.04 (`build/smoke-portable.ps1`: the CLI, document and archive
conversions, loading the X11 input hook back end; `build/smoke-launch-app.py`: the app under Xvfb). If a SharpHook update fails
these checks, keep the previous version until upstream builds for an older glibc again, or build the binary from its
pinned source in CI (PR #113 did this for SharpHook 8.0.0's libuiohook back ends).
The check covers the package, not the engines downloaded later: read their release notes. Calibre stays on 9.17.0 on
Linux for this reason (9.20.0 needs glibc 2.38), and on macOS until it is clear that its newer builds still start on
macOS 14; Windows has the newer one.

## Windows on ARM64

`build/build-installer.ps1 -Runtime win-arm64` builds `Filee-<version>-win-arm64-Setup.exe` (and `-Portable.zip`): the
app, the command line and Setup for win-arm64 and the Explorer menu DLL for ARM64 (`build-explorer-menu.ps1
-Architecture arm64`, packaged as `arm64`). The engines the app downloads stay x64: on Windows 11 on ARM, which runs them under emulation, the app
offers the win-x64 downloads (`EngineDownloads.DownloadRuntime`); Windows 10 on ARM can't run them and gets none.
Setup's engine list is made when it is packed (`build/tools/make-setup.cs --runtime=win-arm64`, also on the x64 PC
that signs the release): the x64 downloads, without the packages the ARM64 app has none of (the upscaler).

`fetch-engines.ps1 -Runtime win-arm64 -Only 7zip` fetches 7-Zip's ARM64 build for the archive tests on the ARM64 runner
(only the tests use 7-Zip): the official ARM64 installer of the version the script pins
(`$arm64Pins`), a 7z self-extracting archive unpacked by the x64 7-Zip (Windows' `tar.exe` can't undo its ARM64 executable
filter).

HWP / HWPX → TXT, Markdown and HTML are managed code ([HWP text](#hwp-text-markdown-and-html)) and work on ARM64 like
everywhere else. CI's `windows / build (win-arm64)` job builds and tests on Windows 11 ARM64 (for pull requests into builtin-engines
only with the `full-ci` label) and also builds the package (artifact
`windows-arm64-package`). Releases ship it next to the x64 files: the release workflow's `windows-arm64` job builds and
tests it the same way and keeps it unsigned for `build/sign-release.ps1` (see
[Releasing](../CONTRIBUTING.md#releasing-maintainers)), and the in-app updater of an ARM64 build takes
`-win-arm64-Setup.exe` (an x64 build keeps to the x64 Setup, also on Windows on ARM). Both are in the one Windows
`Filee-<version>-SHA256SUMS.txt`: Filee 2.4.0 and older take the last Windows-looking SHA256SUMS file of a release,
so a separate ARM64 one would break their updates.

## Images and vector graphics

- **Clean scan** (preset *Clean scan*, `ImageOptions.CleanScan`, #1512) cleans a phone photo of a paper page with
  ImageMagick alone (`Magick/ScanCleaner.cs`): no model and no download. Before the picture is resized, a border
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
  pictures, with `GDAL_NODATA` and NaN cells drawn black; ordinary 8-bit TIFFs stay on ImageMagick. With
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
  XMP, and ImageMagick's own `dng:*` values are rounded (#1545). So with "Keep metadata (EXIF)" on Filee reads the
  RAW's EXIF itself (`Metadata/CameraExif`, next paragraph) and attaches it to the picture as a JPEG's EXIF is: it goes
  wherever a JPEG's goes (JPG, PNG, WebP, AVIF, JPEG XL, HEIC, APNG, MNG, an upscaled picture; not TIFF, JPEG 2000 or
  PSD, which don't get a JPEG's either) and is counted in the size limit; with "Keep metadata" off nothing is copied. The
  maker notes and the embedded previews are left out, and Orientation is 1, as the picture is upright. The values are
  copied as they are: a fraction keeps its two numbers. What describes the RAW rather than the decoded picture is left
  out or set: no resolution (ImageMagick would write it as 0 dpi), no gamma, not how the camera's JPEG is coded,
  ColorSpace sRGB. The picture's width and height in the EXIF are its own, in a HEIC too. The place (GPS) and the body's
  and lens's serial numbers are EXIF fields and stay, as in a JPEG from the camera; those in the maker notes don't. The
  EXIF is copied only for those targets, when the picture is the conversion's output (not a picture on its way to another
  engine, nor a page or frame joined into a PDF, a multi-page TIFF, a video or merged images). ImageMagick leaves an EXIF
  block longer than a JPEG's segment holds (64 KB) out of a JPEG.
  `CameraExif` tells the container by its first bytes: **TIFF** (DNG, CR2, NEF, NRW, ARW, SR2, SRF, PEF, SRW, 3FR, FFF,
  IIQ, ERF, MEF, MOS, DCR, KDC), **ORF**, **RW2** and **RWL** (TIFF under a number of their own; a Panasonic's embedded
  JPEG fills in what its directories lack), **CR3** (Canon's box in `moov`), **RAF** (its JPEG's EXIF), **MRW** (its TTW
  block) and **X3F** (a JPEG preview's EXIF, which older Sigmas don't have). It reads headers, directories and the values
  it takes, never the whole file, a value of at most 1 MB and 4 MB together. `ExifBlock` writes a new block from a list of
  the EXIF standard's fields, so nothing else a RAW holds can get in, and brings a value of another type to the field's
  own or leaves it out. The files it was made with are built in the tests from the formats' public descriptions, not
  camera files. A file in which it finds none of the camera's fields (Canon CRW, old Sigma X3F and Kyocera `.raw` have no
  EXIF; a DNG that is a BigTIFF isn't read) goes to ExifTool when it is installed (`ExifTool.ExifBlockAsync`); without it
  the picture converts without the EXIF, and when ExifTool fails, too, and the file says the EXIF couldn't be copied (the
  reason is logged; a RAW ExifTool can't read at all is told apart from one without EXIF by its own error).
  A preset that makes pictures has **Camera RAW settings** (#1551, `ImageOptions.Raw`, the preset editor's Camera RAW
  card): the picture is either the RAW data developed or the **camera's JPEG**, the largest JPEG LibRaw finds in the
  file (`CameraJpeg`), used when its longer side is at least 0.9 of the picture's, given the RAW's orientation and XMP
  (and its EXIF, as above) and not changed further; otherwise the RAW data is developed, and the conversion says so
  (merged pictures can't say it). A camera set to Adobe RGB writes its JPEG in Adobe RGB with no profile and says so
  only in the RAW's EXIF or maker notes (a DNG in its preview's colour space): `CameraExif` reads them, whenever the
  camera's JPEG is read (Keep metadata on or off, the Develop RAW window too), and that JPEG is turned into sRGB, which
  is what viewers take a picture without a profile for and what the copied EXIF says. In this order: the DNG's
  PreviewColorSpace; the EXIF's ColorSpace, sRGB or (outside the standard) 2; "Uncalibrated" with the interoperability
  index R03; the colour space in a Canon's, Nikon's (type 3) or Pentax's maker note. Where none of them says (another
  maker's note, "Uncalibrated" alone), ExifTool is asked when it is installed; without it, or when it can't read the
  file, the JPEG is used as it is and looks less colourful if it was Adobe RGB. LibRaw is told the white balance (as
  shot or auto) and the demosaicing (AHD, modified AHD, DHT, DCB, PPG, VNG or linear); the other settings are applied to the decoded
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
- **EMF/WMF** are drawn by Filee's own [metafile renderer](#emf--wmf-renderer) on every platform: images at the
  preset's render DPI (at least 150), keeping their physical size, and PDF as vector drawing.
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
- **XMind mind maps** (`.xmind`, #1004, read only) are drawn by the drawing converter with the other mind maps — see
  [Mind maps](#mind-maps) (`MindMaps/MindMapDrawing.cs`): **PDF, SVG and PNG**, a page (or picture) per sheet, from
  XMind Zen / 2020+ (`content.json`, which wins when `content.xml` is there too) and XMind 8 (`content.xml` with
  `styles.xml`). Balanced maps, logic and tree charts (right / left) and top-down org charts; topics with their labels
  and web links below the title, pictures, markers, equations, relationships, boundaries, summaries and floating
  topics. Refused as 2.x refused them: a file that isn't an XMind map or has damaged text (`error.xmind_not_xmind`), a
  map with nothing to draw (`error.xmind_empty`) and one saved with a password (`encryptionData` / `encryption-data` in
  the manifest, `error.xmind_password`); DTDs are never read, and the package, depth, topic and relationship limits
  are DocumentLimits' and the drawing's.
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

## EMF / WMF renderer

Built in (`Metafiles/`), the same on Windows, Linux and macOS: Filee's own interpreter of Windows metafiles, written
from Microsoft's [MS-EMF], [MS-WMF] and [MS-EMFPLUS] specifications, drawing to an `SKCanvas` (no GDI+, LibreOffice or
ImageMagick needed). `EmfPlayer` and `WmfPlayer` read the records, `GdiPlayer` keeps GDI's device context and draws,
and the drawing is recorded into an `SKPicture` that is replayed for each output:

- **EMF / WMF → PNG, JPG, …** (image engine, `Magick/ImageReader`): rendered at the preset's render DPI (at least 150),
  on a transparent background, with the DPI recorded so the picture keeps its physical size. An EMF+ only file (see
  below) is drawn by GDI+ through ImageMagick on Windows, as before; elsewhere it fails with that reason.
- **EMF / WMF → PDF** (vector engine): a page the size of the picture frame with the drawing as vector graphics (paths,
  text as glyph outlines, bitmaps as images). PDFsharp's picture-to-PDF route is no longer offered for metafiles.
- **Pictures in documents** (layout engine, `Typesetting/FloatingObjects` and table cell fills): an EMF or WMF picture
  (clip art and OLE previews in HWP, Word's EMF pictures) is replayed into the page, so the PDF keeps it as vector
  drawing; its natural size is its frame (`Documents/PictureSize`). A picture that can't be drawn is left out, like a
  picture of any format that can't be read.
- Pandoc's Markdown / HTML results get PNGs of their EMF / WMF pictures on every platform.
- **Pictures in HWPX written by the HWPX writer** (DOCX, ODT, PDF, … → HWPX): an EMF or WMF picture is stored as a PNG
  rendered here (`Hwp/Hwpx/PicturePng`, at least 150 dpi), on every platform, and sized from its header's frame when the
  document gives no size. DOCX keeps EMF and WMF as they are; one under another name (told by its bytes) becomes a PNG
  the same way. What the renderer can't draw is tried with ImageMagick, then becomes a grey box (#1923).

What is drawn:

- **Coordinates**: all map modes, window / viewport origins and extents (scaled, offset), world transforms
  (`SetWorldTransform`, `ModifyWorldTransform`), SaveDC / RestoreDC. An EMF's frame (0.01 mm) is the picture; a WMF's
  placeable header box is, played as GDI+ plays it (MM_ANISOTROPIC with window and viewport on the box), and a WMF
  without that header takes its box from its first window records, the viewport on the box the right way up (an OLE
  picture's window runs up, SetWindowExt(cx, -cy), and GDI draws it upright into its rectangle).
- **Lines and shapes**: lines, polylines, polygons and poly-polygons (alternate / winding), Bézier curves, PolyDraw,
  rectangles, rounded rectangles, ellipses, arcs, chords, pies, ArcTo and AngleArc (arc direction followed), pixels.
- **Pens**: cosmetic and geometric, solid, dash, dot, dash-dot, dash-dot-dot, alternate and user styles, end caps,
  joins and the miter limit, PS_INSIDEFRAME, the background colour in the gaps of dashed pens (OPAQUE mode). A pen made
  by CreatePen is one pixel wide only at width 0; its dash styles hold only while it is a pixel wide, as in GDI.
- **Brushes**: solid, hatched (8 × 8 pixels, with the background colour in OPAQUE mode), DIB pattern and monochrome
  pattern brushes (text and background colours), the brush origin.
- **Paths**: BeginPath … EndPath with every drawing call above and text, CloseFigure, FillPath, StrokePath,
  StrokeAndFillPath, WidenPath, SelectClipPath, AbortPath.
- **Clipping**: IntersectClipRect, ExcludeClipRect, OffsetClipRgn, ExtSelectClipRgn (all region modes), clip paths,
  the meta region; regions are filled, framed, painted and inverted.
- **Text**: ExtTextOut (A and W), PolyTextOut, SmallTextOut, WMF TextOut / ExtTextOut. The LOGFONT's face name goes
  through the layout engine's font resolver (other names, a font of the same script when it is missing, fallback per
  character) and the text is shaped with HarfBuzz; where the record gives advances (the dx array, and ETO_PDY's
  vertical ones) each character's cluster starts where they put it. Alignment (left / centre / right, top / baseline /
  bottom, TA_UPDATECP), escapement, width (LOGFONT lfWidth), bold and italic (synthesized where the family lacks them),
  underline, strike-out, ETO_OPAQUE / ETO_CLIPPED, opaque text cells, ANSI text in the font's code page (CP949, Shift
  JIS, GBK, Big5, …), symbol fonts. Glyph-index text (ETO_GLYPH_INDEX) and symbol-font text are drawn only with the
  named font itself (glyph numbers of another font would be the wrong signs). For pixels, upright text is hinted at
  whole-pixel sizes and positions as GDI draws it; elsewhere text is drawn as outlines (in PDFs too, as SVG text is,
  since SkiaSharp's PDF backend would embed fonts whole).
- **Bitmaps**: BitBlt, StretchBlt, StretchDIBits, SetDIBitsToDevice (partial scan lines too), AlphaBlend (constant and
  per-pixel alpha), TransparentBlt, MaskBlt, PlgBlt, WMF DIB and Bitmap16 blits, pattern blits (PatBlt and blits
  without a source). DIBs of 1, 4, 8, 16, 24 and 32 bits per pixel, RLE4 / RLE8, bit fields, JPEG and PNG pixels;
  palette-index colour tables. GradientFill rectangles and triangles (triangles as small flat pieces, which the PDF
  backend keeps).
- **Raster operations**: SetROP2 and the blits' ternary operations map to blend modes (AND → multiply, OR → screen,
  XOR → difference, NOT → inverted), exact for black and white, which is what masks use; PSDPxax / DSPDxax use the
  source as a mask for the brush.
- **EMF+**: an "EMF+ dual" file (GDI+'s default) carries its drawing twice; the EMF records are drawn and the EMF+
  records skipped. An "EMF+ only" file has no EMF drawing to fall back on: it is refused (NotSupportedException), and
  on Windows the image engine hands it to GDI+.
- Not drawn: flood fills (they need the pixels already drawn), OpenGL records, colour management, right-to-left layout
  (EMR_SETLAYOUT), escapes.

Where GDI's rasterization shows, a bitmap follows it: one-pixel lines are aliased and on GDI's pixels, fills are not
smoothed, pen widths are whole pixels, a rectangle or ellipse leaves out its right and bottom pixel row. Bitmaps are
smoothed when scaled, as GDI+ draws them. Vector output (PDF, the layout engine's pages) has none of this.

Hostile files (`Metafiles/MetafileLimits.cs`): at most 512 MB per file, 5,000,000 records, 65,535 object table entries,
1,024 saved device contexts, 4,000,000 path points, 100,000 rectangles per region, 8,192 × 8,192 pixels per bitmap and
256 M pixels of bitmaps per file; past a limit the file is refused (`error.document_too_large` for bytes and pixels,
`error.document_too_complex` for the rest). Damaged files (a
record longer than the file or shorter than a record, a count its record can't hold, an object outside the table, a
bitmap whose pixels are cut off) stop with an InvalidDataException naming the record, its type and where it starts.
Every record moves on by at least 8 bytes (EMF) or 6 (WMF), so there are no loops; bitmap sizes are checked before
anything is allocated.

Tests: `MetafileTests` (every platform) writes EMF and WMF files record by record in code and checks the pixels, the
PNG and vector PDF conversions, the layout engine's pages, EMF+ dual / only and the hostile cases (cut off, oversized
and empty records, huge counts, wrong object numbers, the limits, random damage). `MetafileGdiTests` (Windows) records
metafiles with GDI and GDI+, draws them with GDI+ and with Filee at 4 × the size, and compares 400 × 300 pictures of
4 × 4 pixel blocks (GDI doesn't smooth edges and Filee does; the blocks measure where things are and what colour):

| Recorded with | SSIM (4 × 4 blocks) | SSIM (drawn at 400 × 300) |
|---|---|---|
| GDI: shapes, pens, hatch and solid brushes | 0.990 | 0.903 |
| GDI: bitmap, filled path, clip, world transform | 0.989 | 0.957 |
| GDI → WMF (GetWinMetaFileBits): shapes and text | 0.987 | 0.936 |
| GDI+, EMF only: shapes, hatch, gradient, dashed Bézier, rotation | 0.983 | 0.913 |
| GDI+, EMF+ dual: the same | 0.972 | 0.882 |
| GDI+, EMF only: bitmap, clip | 0.988 | 0.912 |
| GDI+, EMF only: text (Arial, Malgun Gothic bold, Times New Roman italic) | 0.967 | 0.637 |
| GDI: text (Arial, Times New Roman, Malgun Gothic, centred on a baseline) | 0.921 | 0.407 |

Text is held to 0.9: GDI hints glyphs to the pixel grid and draws their stems darker and wider than the outlines.
For EMF+ dual files GDI+ draws the EMF+ records, which lay text out with GDI+'s own grid-fitted advances and carry
undithered bitmaps, while the EMF records Filee draws (and GDI+ draws for an EMF-only file) don't: GDI+'s own pictures
of the two records agree at 0.59 for text and 0.90 for a bitmap, and Filee reaches 0.58 and 0.89 against the EMF+ one.

## Tracing (raster images → SVG)

Built in (`Vector/Tracing`), no Potrace or other program: Filee's own code, written from published descriptions of the
steps (no code of Potrace, AutoTrace or VTracer is used). Every raster format ImageMagick reads (PNG, JPG, BMP, GIF,
WEBP, TIFF, HEIC, PSD, RAW, DICOM, …) is traced, and other raster images through PNG (ICNS, APNG). Only raster images are traced:
PDF, EPS, PS, AI, EMF/WMF, CDR, documents and videos are never redrawn from a rendering, so without a real vector
route they have no SVG target (PDF → SVG, for example, is Filee's own vector writer, `Pdf/PdfSvgWriter.cs`, with LibreOffice as the fallback). The first frame or page is used, turned upright, in sRGB. The SVG has the picture's pixel size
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
Readers turn the source into a small document model (`Hwp/Hwpx/HwpxModel.cs`) and `HwpxWriter` writes the package.
The model also keeps what a renderer needs and the writers ignore (`Hwp/Hwpx/HwpxModel.Layout.cs`): line rules with
the source's meaning (Word's multiple and document grid, 한글's "between lines"), 한글's seven language slots and Word's
four run fonts, paragraph borders and line breaking, stored line layouts, crops, rotation, z-order, master pages,
polygons, curves and arcs (`HwpxReader.ReadForLayout` also keeps runs apart by that detail and reads master pages, which
`Read` leaves out, and those shapes as they are, which `Read` makes paths; it also takes an OLE object as the picture its program left in it,
`Hwp/Binary/OlePreview.cs`: the WMF or DIB of its presentation stream, or a Paint object's BMP). `StyleResolver` turns what a document leaves to the
한글 style into concrete values. A free-form path is written as `hp:polygon` (closed) or `hp:connectLine` (open), its
curves flattened. 한글's polygon is a single ring, so a path of several contours is a group (`hp:container`): its inside as
one polygon without an outline, which goes from contour to contour and back along the same line, and each contour's
outline as a polygon of its own; without an outline the one polygon is enough. A free-form with text has it in the
polygon (`hp:drawText`), an open one in an `hp:curve` of straight pieces, as a connector has no text. Read for other formats, 한글's polygons, curves and arcs are
such paths too (`CurveOutlines.cs`, the outline the renderer draws); an open one that is filled is two, its inside and its
line. Bent and curved connectors keep that they are connectors (`HGeometry.Connector`): `hp:connectLine` (STROKE for right
angles, ARC for curves) in HWPX, `draw:connector` with its route in ODT, the preset (`bentConnector2` to `5`,
`curvedConnector2` to `5`) in DOCX. Those of ODT and 한글 have no preset, so the one that draws the same route is looked for
(`OpenPaths.AsConnector`); a route none draws goes to Word as a free-form. OWPML doesn't describe the type numbers of
한글's control points; 3 (start), 2 (between) and 26 (end) are as other readers take them, not checked with a file from
한글. What the readers take over:

- **DOCX** is read directly (`Hwp/Hwpx/Docx/DocxReader*.cs`) so the layout survives:
  - page size, orientation and margins per section; columns, also when they change mid-page;
  - headers and footers (odd/even pages, hidden on the first page) with page numbers and page counts;
  - paragraph formatting (alignment, indents, spacing, line spacing, tab stops, keep with next);
  - character formatting (fonts incl. theme fonts, the East Asian ones by the document's theme language (`w:themeFontLang`, else the default text's), also for Latin letters where a run asks (`w:asciiTheme="minorEastAsia"`), size, colour, highlight and shading, bold/italic/underline/strike, super/subscript, spacing);
  - lists with Word's numbering formats (1., 가., ①, i., bullets);
  - symbols of Wingdings, Wingdings 2, Wingdings 3, Webdings and Symbol (Insert → Symbol, bullets, text typed in
    those fonts) as the Unicode characters they show: check boxes ☐ ☑ ☒, check marks and crosses, arrows, stars,
    hands, phone and mail signs, Greek letters and math signs (`Hwp/Hwpx/SymbolFonts.cs`, #350; PPTX bullets and
    text too). Codes without a table entry stay as before (an unknown bullet is "●");
  - tables with merged cells, column widths, borders and shading from the table style and cells, repeated header rows;
  - pictures inline and floating, text boxes, rectangles/ellipses/lines with solid or gradient fills, groups;
  - free-form shapes (`a:custGeom`, `Hwp/Hwpx/FreeForms.cs`) with any number of contours, filled even-odd, so a contour
    in another is a hole; several `a:path` elements, each with its own fill (lighter or darker) and outline, become one
    path where that says the same, else shapes over each other. Up to 4,096 pieces, a longer one is left out. With text
    they are text boxes in that outline, the text in the geometry's text rectangle (`a:rect`);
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
  shapes (rectangles, rounded rectangles, ellipses, lines, connectors, free-forms as DOCX has them) with solid or
  gradient fills, outlines and arrowheads (a line's own, else those of the theme's line style its `lnRef` names, as in
  DOCX), pictures,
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
- **ODT** is read directly (`Hwp/Hwpx/Odt/OdtReader*.cs`, see *ODT reader and writer*), without Pandoc.
- **RTF** (`RtfReader.cs`, no Pandoc needed) as Word, WordPad, LibreOffice and 한글 write it: text in the code page
  of its font (`\fcharset`, `\cpg`) or the document's (`\ansicpg`, so Korean, Chinese and Japanese RTF reads right)
  and `\uN` characters; bold, italic, underline, strike-through, raised / lowered, size, font, colour and highlight;
  alignment, indents, spacing, line spacing, keep options and tab stops (`\tx` with their kind and leader, measured
  from the indent as the model has them); the font table's other names (`{\*\falt …}`, used like Word's
  `w:altName` where a font is not installed) and the default tab interval (`\deftab`, Word's 720 twips when the file
  gives none, from the margin); the style sheet (headings by `heading N` or
  `\outlinelevel`); lists from `\listtable` / `\listoverridetable`; tables (`\trowd` … `\row`, merged and shaded
  cells, cell borders with their style, width and colour, the row's `\trbrdr*` where a cell gives none, per-cell
  padding read as Word reads it: `\clpadl` is the top and `\clpadt` the left; tables in cells as nested tables,
  `\itapN` / `\nestcell` / `\nesttableprops`, kept 32 deep); paragraph borders (`\brdrt` … `\box`, `\brdrbtw`,
  `\brsp`) and backgrounds (`\cbpat`, `\shading` of `\cfpat`); PNG, JPEG, EMF and WMF pictures sized by
  `\picwgoal` and cropped by `\piccrop*`, mirrored or turned by their `\*\picprop`; floating pictures (a `\shp`
  with a pib property: its place, wrap, distance from the text, crop and rotation; its `\shprslt` copy is
  skipped); footnotes and endnotes (the space after a note's own number is dropped, as in the DOCX reader);
  hyperlink, page and page count fields; bookmarks; headers and footers (`\header` / `\footer` for every page,
  `\headerr` / `\headerl` for odd and even ones, `\headerf` / `\footerf` with `\titlepg`: the first page's own, or
  none there); sections with their paper, margins, orientation and columns. Unknown `\*` destinations, index entries,
  comments and object data are skipped; group depth, paragraphs and pictures count against the reader limits. The
  missing-font notice (`DocumentFonts`) looks at the fonts the RTF's text is set in (`RtfReader.Fonts`, one pass
  over the tokens), with their `\falt` names.
- Markdown, HTML and Pandoc keep structure only, so page setup comes from the built-in template (A4).
- Pictures (and HTML style sheets) a Markdown, HTML or Pandoc document links to are read only from the document's
  own folder and its subfolders (`DocumentFiles.cs`, also for e-books, MHTML and translation): `../`, absolute paths
  and `file:` URLs outside are left out like missing pictures. A path or `file:` URL naming another computer
  (`\\host\share`, `file://host/`, `//host/`) is refused by its text alone, so no network connection is made.
- **Limits** (`Hwp/Hwpx/Nesting.cs`, `Infrastructure/BoundedXml.cs`): the XML parts of DOCX, PPTX, XLSX, HWPX and
  ODS packages (and FB2 and OPF files) are read without DTDs, each up to 256 MB unpacked, 1 GB per package, with
  elements nested at most 1,000 levels; larger files are refused with `error.document_too_large`, deeper ones with
  `error.document_too_complex`. Tables in
  table cells, text boxes, notes and links nested more than 32 deep become plain paragraphs of their text, in the
  DOCX and HWPX readers and again in every writer (whatever reader made the model); an equation deeper than 200
  levels becomes its text, notes inside notes are not followed, and PPTX groups are opened without recursion. The
  readers run on a thread with a 16 MB stack.

Element order and attribute values follow files saved by 한글 where the schema and 한글 disagree, for example:

- `hp:default` repeats paragraph margins and fixed line spacing doubled (`hp:case` holds the real values);
- page width/height are always those of the portrait sheet, `landscape="NARROWLY"` turns it;
- 한글 keeps a hanging paragraph's first line at `left` and indents the other lines;
- object offsets are unsigned: objects reaching into the margin are anchored to the paper instead;
- layout caches (table row heights, inline tab widths) are estimated, because simpler readers use them as-is.

Generated files are laid out by the Filee renderer in the tests and their text is read back
with Filee's HWPX reader, see `tests/Filee.Engines.Tests/DocxToHwpxTests.cs` and
`OfficeTests.cs`.

Not converted: Word charts, SmartArt, preset shapes other than rectangles, ellipses, lines and connectors, tracked
changes and comments.

### Equations

Word equations (`m:oMath`, `m:oMathPara`) become 한글 equation objects (`hp:equation`) with an equation script
(`Hwp/Hwpx/Docx/OmmlReader.cs` reads them into a small math tree, `Hwp/Hwpx/EquationScript.cs` writes the script),
so DOCX → HWPX and HWP keep editable equations and DOCX → PDF draws them (#143):

- fractions (`{a} over {b}`, also without bar or written linear `a/b`), sub- and superscripts and scripts before the
  base, square roots and roots with an index, sums, products, unions and integrals with their limits, brackets that
  grow (`LEFT ( … RIGHT )`), matrices (`pmatrix`, `bmatrix`, `dmatrix`), cases, equation arrays (`pile`), function
  names and `lim` with what goes under it, accents (hat, bar, vec, dot, tilde …), over- and underlines;
- Greek letters, operators and arrows as 한글's commands (`omega`, `TIMES`, `LEQ`, `INF`, `rarrow` …), upright text
  (`m:sty="p"`, normal text) in `rm`, bold in `bold`; a display equation alone in its paragraph is centred;
- variables are written letter by letter when they read like a command (`x _{i n}`, not `in` = ∈);
- boxes, phantoms and group characters (braces above or below) keep only their content; other characters are
  written as they are.

The box an equation is stored with (`hp:sz`) is measured from estimated character widths, a script scale of 0.7 and the
spacing of fractions and roots (`EquationScript.Measure`): a reader may stretch an equation to its stored width, so a
wrong box would distort it. 한글 lays the script out again when the equation is edited.
The model's other writers (Markdown, TXT, ODT, PPTX …) write a linear form instead, `(a+b)/(2c)`, `x_i^2`, `√(x)`,
which is also the equation's alternative text in HWPX. The DOCX writer writes every equation back as Word math
(`Hwp/Hwpx/Docx/OmmlWriter.cs`), the HTML and EPUB writers as MathML (`Hwp/Hwpx/MathMLWriter.cs`; EPUB pages with it
carry `properties="mathml"`; MOBI keeps the text).

More routes keep equations as equations. The ODT writer writes LibreOffice formula objects: MathML with a
`StarMath 5.0` annotation (`Hwp/Hwpx/StarMath.cs`, written from the tree) and the TeX one; the ODT reader reads them
back (`Hwp/Hwpx/MathMLReader.cs`), keeps a LibreOffice file's own StarMath source, and reads the StarMath when the
MathML shows nothing. The PPTX writer writes Office Math (`a14:m` in `mc:AlternateContent`) in text boxes, slide
titles and table cells; the fallback for other readers is a picture drawn by the slide renderer: of the text box or
title, filling the same shape, and of each cell with equations, filling that cell. The PPTX readers and the slide
renderer take the `a14:m` choice. HTML and EPUB `<math>` is read back as equations (`HtmlReader`, through
MathMLReader), its TeX annotation kept.

**TeX math in Markdown** (#1652): `$…$`, `$$…$$`, `\(…\)` and `\[…\]` (`Hwp/Hwpx/MarkdownMath.cs`, Pandoc's rules
for dollars: no space inside the delimiters, no digit after the closing `$`, code spans win) are read by
`Hwp/Hwpx/LatexMath.cs` into the same tree: fractions, roots, scripts, Greek letters and symbols, sums, integrals and
`\lim` with their limits, `\left … \right`, matrices, `cases`, `aligned` and `gather`, accents, `\text`, `\mathbf`,
`\mathrm`, `\mathbb` and the spacing commands. So Markdown → PDF typesets them, → DOCX gives Word math, → HWPX 한글
equations, → HTML and EPUB MathML (with the TeX as its annotation). Display math alone in its paragraph is centred.
An unknown command stays as its text (`\foo`); a formula longer than 32,768 characters or nested deeper than 100
levels stays its source, and the equations count against `MaxObjects`. Writers without equations keep the TeX
source as written (`$\frac{a}{b}$`). The other way, Word math, 한글 equations and MathML become TeX in Markdown,
LaTeX and AsciiDoc (`Hwp/Hwpx/TexMathWriter.cs`) and Typst math in Typst (`TypstMathWriter.cs`), so DOCX or HWP →
Markdown keeps them as equations.

## Spreadsheets

`SpreadsheetConverter` (engine id `spreadsheet`) converts between XLSX, XLSB (read only), XLS (and XLT templates), XLSB (read only), ODS, CSV, TSV (also
`.tab`) and jamovi OMV (read only) in-process; every format goes through one in-memory workbook (`Office/Sheets/Workbook.cs`) whose cells keep
the text the spreadsheet shows, the value behind it and its Excel number format.

| Format | Read | Written |
|---|---|---|
| XLSX | own reader: values, formulas, hyperlinks, notes, number formats, rich text, fonts, fills, borders, alignment, merges, widths, heights, hidden rows / columns / sheets, frozen rows, print titles; for printing the page setup, print areas, page breaks, headers and footers, conditional formats and pictures; filters, tables, data validations and defined names | every sheet (hidden ones hidden), numbers and dates as numbers with their formats, formulas, booleans, rich text, hyperlinks, notes, styles, merges, widths, heights, hidden rows / columns, frozen rows, page setup with headers and footers, conditional formats, sparklines, pictures, shapes, charts, filters, tables, data validations, defined names |
| XLSB (Excel binary workbook) | own reader from [MS-XLSB] (`XlsbReader.cs`): the BIFF12 records of the workbook, shared strings, styles and sheets give what the XLSX reader gives (values, formulas, hyperlinks, number formats, rich text, fonts, fills, borders, alignment, merges, widths, heights, hidden rows / columns / sheets, frozen rows, print areas and titles, page setup, breaks, headers and footers, pictures, conditional formats, chart sheets, tables with their table style, notes on cells, filters, data validations, defined names) | no |
| XLS (Excel 97–2003, also Excel 2 to 95) | own reader from [MS-XLS], [MS-CFB] and [MS-OFFCRYPTO] and the published description of the older versions (`XlsFile.cs`, `XlsCells.cs`, `XlsLayout.cs`, `XlsDrawings.cs`, one walk through the BIFF records): values, formulas and their results, rich text, hyperlinks, notes, number formats, merges, alignment, widths, heights, hidden rows / columns / sheets, frozen rows, conditional formats, charts, pictures and shapes, filters, data validations, defined names and the page setup; fonts, fills, borders and drawings from BIFF8; files encrypted with Excel's default password open (`XlsDecryption.cs`, `PackageDecryption.cs`) | own writer from [MS-XLS] and [MS-CFB] (`XlsWriter.cs`, also XLT): every sheet (hidden ones hidden), numbers and dates as numbers with their formats, formulas with their values, booleans, errors, text in the shared string table with its formatting runs, hyperlinks, notes, fonts, fills, borders, alignment, merges, widths, heights, hidden rows / columns, frozen rows, page setup, print areas and titles, page breaks, conditional formats, data validations, names of cells, pictures, shapes and text boxes, charts as pictures; BIFF8 holds 65,536 rows, 256 columns and 32,767 characters a cell, what doesn't fit is left out with a note |
| ODS | own reader (`content.xml`, `styles.xml`, `settings.xml`): repeated rows / columns (the empty repeats up to the end of the sheet are skipped), spans, every value type, the text Calc shows (`text:p`) with its spans, formulas, hyperlinks, annotations, data styles as Excel codes, cell styles, widths, heights, hidden rows / columns / sheets, frozen and header rows, page styles, conditional formats, pictures, shapes, charts, filters, validations, names | every sheet (hidden ones hidden), typed cells (float, percentage, currency, date, time, boolean) with data styles and the shown text, formulas, rich text, hyperlinks, annotations, styles, merges, widths, heights, hidden rows / columns, frozen rows, page styles with headers and footers, conditional formats, sparklines, pictures, shapes, charts, filters and tables (database ranges), validations, defined names |
| CSV / TSV | delimiter (CSV: comma, semicolon or tab; TSV: tab) and encoding (UTF-8 / UTF-16 with BOM, CP949 when it looks Korean or on Korean Windows, else the PC's code page) | UTF-8 with BOM, CRLF, one file per sheet |
| OMV (jamovi, `.omv`, #1818) | own reader (`OmvReader.cs`): single sheet with column names on row 1 and data rows below (`meta` / `META-INF/MANIFEST.MF`, `metadata.json`, `xdata.json`, column-major `data.bin`, `strings.bin`); integer and decimal columns stay real numbers, nominal/ordinal text uses `xdata.json` labels, ID text reads UTF-8 strings from `strings.bin`, missing values stay blank; Filter columns, analyses and results are ignored (every row is kept) | no |

- Number formats: Excel codes and OpenDocument data styles are converted both ways (`OdsNumberStyles.cs`) for
  digits, decimals, grouping, thousands scaling, percent, scientific, currency symbols, literal text, colours,
  positive / negative / zero sections, dates, times and durations. Codes with conditions (`[>100]`), fractions or
  text between digits are written as plain numbers (General).
- Column widths: Excel counts them in digits of the workbook's default font (a digit of Calibri 11 = 7 px),
  OpenDocument in lengths. The writers convert one into the other with that font's digits
  (`SheetPagination.WidthPoints` / `WidthDigits`) and write the workbook's default font, so a column stays as wide.
  LibreOffice measures with its own fonts, so a width can differ by up to a fifth after LibreOffice opens an XLSX.
- XLS fonts, fills and borders come from the FONT, XF and PALETTE records of BIFF8 files (Excel 97–2003); older
  files keep the default look. XLS text before Excel 97 is read in the font's character set, else the workbook's code page.
  An XLS encrypted with the password Excel tries by itself ("VelvetSweatshop", used for workbooks with a protected
  structure) opens; XLS and ODS files with a password of their own stop with a clear message. An XLS's records are
  walked a limited number of times, however many sheets point at them. XLSX, XLSB and ODS packages are read within `DocumentLimits` (sizes, inflate ratio, XML depth and
  elements; XLSB records count as elements, a record the reader takes apart holds at most 1 MB); ODS repeats expand
  to at most 20,000,000 cells.
- Only for another spreadsheet (`whole` in the readers) hidden sheets, hyperlinks, formulas, filters, tables, data
  validations, defined names and the rich text, notes and first and even headers of XLS are read; PDF, pictures, CSV,
  HTML and documents are made from what a workbook shows.
- Hyperlinks (`SheetLinks.cs`, `XlsLinks.cs`): http, https, mailto, relative and file paths and places in the workbook,
  with their tooltip, on a cell or a range; also `HYPERLINK("...")` with a written-out address. Other schemes and places on
  sheets that aren't there are dropped and counted. OpenDocument has links on texts only: a number gets a HYPERLINK
  formula, and a cell with a formula of its own loses the link.
- Notes (`SheetNotes.cs`, `XlsNotes.cs`): text with its fonts, author, shown or not, and the box's place in XLSX and XLS.
  A threaded comment becomes one note with its messages under each other.
- Formulas (`SheetFormulas.cs`): the readers keep a formula as text in A1 notation, and the XLSX and ODS writers take it
  apart and write every part again in their own grammar, next to the value the file had. A formula with anything not known
  for certain stays its value: functions outside the table in `SheetFormulas` (so WEBSERVICE, CALL, REGISTER, RTD, DDE and
  INDIRECT), other workbooks, several sheets at once, structured references, unions and intersections, broken references,
  names that aren't one fixed place. Between Excel and OpenDocument also functions the two work out differently (TEXT,
  CEILING, FLOOR, ...). Workbooks with dates from 1904, precision as displayed or iteration keep values. OpenDocument sets
  per workbook how text is compared: `OdsWriter` writes Excel's rules, and `OdsReader` keeps formulas that compare or look
  up text only from files that have them. A text that starts with "=" stays a text.
- Formulas in XLS (`CellFormulaTokens.cs`, `XlsFormulas.cs`): the same text becomes the tokens of [MS-XLS] 2.5.198 in a FORMULA
  record with its value, array formulas an ARRAY record, constants in braces a PtgExtraArray. References to other sheets go through
  EXTERNSHEET. Each formula is read back with `FormulaTokens` before it counts, and stays a value when the text differs. So do
  functions of Excel 2007 and of add-ins (IFERROR, SUMIFS, EDATE, ...), references past 65,536 rows or 256 columns, and formulas past
  the limits of [MS-XLS] (30 arguments, 8 functions inside each other, 1,800 bytes). A token says whether a reference, one value or
  an array is meant; where Excel's choice isn't certain (`SUM(A1:A3*2)` or `LOOKUP(2,1/(...))` that aren't array formulas) the value
  stays as well. A row holds up to 40,000 bytes of formulas and array formulas up to 65,536 cells a sheet.
- Looks of cells: rotation, indent, shrink to fit, the rarer alignments, patterns and diagonal borders are written to
  XLSX, XLS and ODS, gradients to XLSX. OpenDocument has one colour a cell, so patterns and gradients become one there, as
  gradients do in XLS; both are counted.
- Row heights: a row's own height, the sheet's default, and the heights that fit the text as the source stored them. Where it
  stored none, ODS and XLS get what Excel's autofit gives (`SheetRowHeights`), and XLSX none, for Excel to fit.
- Page setup (`XlsxWriter.Page.cs`, `OdsWriter.Page.cs`): paper, orientation, margins, scale or fit, print areas,
  titles, breaks, order, centring, gridlines, headings, and headers and footers with their fonts, fields, pictures and own
  first and even pages. XLS has those of first and even pages in a HeaderFooter record; pictures in them are counted.
- Windows and outlines (`SheetView.cs`), from XLSX, XLSB, XLS and ODS to XLSX, XLS and ODS: frozen rows and columns, the zoom,
  gridlines, headings and zeros shown or not, sheets from right to left, the cells in the corners, the active cell and
  selection, tab colours, the open sheet, and the groups of rows and columns with their levels, summaries and folded state.
  OpenDocument keeps the active cell without the rest of a selection and not whether summaries come first, which isn't named;
  its settings hide headings and zeros for a whole file and place split panes in pixels nothing documents, so split panes, and
  headings that only some sheets hide, are counted. Two groups of a level side by side are two in OpenDocument and one in
  Excel: counted, as is a sheet that hides every row it doesn't list. Page break previews open as normal views.
- Conditional formats (`XlsxWriter.Rules.cs`, `OdsWriter.Rules.cs`, `BiffConditionalFormatWriter.cs`): XLSX with the
  Excel 2010 parts, ODS as LibreOffice's `calcext` elements (other programs don't show them), XLS as CF, CFEX and CF12.
  Rules about standard deviations aren't in ODS and XLS; data bars and icon sets Excel 2007 didn't have take its form in
  XLS or are left out. A rule whose formula can't be written is left out. All of it is counted. Sparklines go to XLSX and ODS.
- Pictures, shapes and charts (`SheetDrawingPlaces.cs`, `SheetCharts.cs`) go to XLSX and ODS with the DrawingML, ODF and
  chart writers PPTX and ODP use. Charts keep pointing at their cells; in ODS only when all they show comes from
  cells (error lengths by point don't), else they hold the values. Chart kinds of Office 2016 become pictures, and
  members of groups stand alone, in XLS too.
- Pictures and shapes in XLS (`XlsWriter.Drawings.cs`, `XlsObjects.cs`, `OfficeArt/OfficeArtWriter.cs`): OfficeArt shapes
  ([MS-ODRAW]) in MSODRAWING records with OBJ and TXO, in one drawing with the boxes of the notes. Equal pictures are
  stored once (`OfficeArtBlipStore`): JPEG, PNG, EMF and WMF as they are, others as PNG. A preset has OfficeArt's own type
  when its outline is the same in any box, or when its adjust values are translated (`OfficeArtPresets`: rounded
  rectangles, triangles, parallelograms, block arrows, pentagons, chevrons); the others and freeforms are written as the
  outline Filee draws. Shapes in several shades of their fill (cubes, cans) have OfficeArt's type too, but are pictures of
  themselves when their adjust values are set. Counted: those pictures, charts (always pictures there), mixed alignments,
  indents, line spacing and bullets of text (TXO has one alignment for all; a bullet becomes text), text linked to a cell,
  round gradients (rectangular there), and what lies past row 65,536 or column 256.
  *Assumptions*, which no document settles and which weren't checked with Excel: how OfficeArt's adjust values are measured
  and their defaults, that TXO's alignments go with the lines of turned text, and that the largest shape id of the
  file's drawings is given as one more. The files were read back by Filee only, and checked record by record against
  the specifications (`SheetConversionTests.XlsDrawings.cs`).
- Filters and tables (`SheetFilters.cs`): chosen texts, comparisons and top or bottom values, with the rows they hide;
  colours, icons, groups of dates and moving days are counted, and their rows stay hidden. OpenDocument has no
  wildcards without a setting for the whole file and no "these or empty": counted. A table keeps its name, range and
  filter, not its style (the cells have its looks) and not its total row as such (it stays as cells). Excel names a
  table's columns by header cells that are different texts; a table without them becomes cells. XLS gets neither.
- Data validations (`SheetValidations.cs`): every kind, with prompts and messages cut to Excel's lengths, to all three;
  ones that point at another sheet not to XLS, whose Dv record can't. ODS cells name theirs, `table:content-validation`.
- Defined names (`SheetNames.cs`), of the workbook or a sheet: written like formulas, part by part, so names of other
  workbooks, DDE, macros and unknown functions are left out and counted, as are Auto_Open and its kind. XLS gets names of
  one fixed range. Formulas have the places instead of the names.
- Protection (`SheetProtection.cs`), of sheets and of the workbook's structure and windows: which cells, rows and columns
  are open to typing and which hide their formula, and in XLSX and XLS what a protected sheet still allows (15 settings).
  OpenDocument has words for none of those settings but selecting cells, nor for locked windows: counted. The check of the
  password goes along where both formats have the same kind: the 16-bit verifier of XLS, XLSB and XLSX, the salted hash of
  XLSB and XLSX, and OpenDocument's digest. One can't be made from another, and Filee neither guesses nor recovers
  passwords: the sheet stays protected, anyone can lift it, and the notice says that the password is gone. Ranges that open with
  their own password, the element Calc keeps such settings in (nothing documents it), files that ask to be opened read-only,
  the open cells of Excel 2 to 95 files, and open columns past the 1,024th, where Filee's ODS sheets end, are left out and
  named.
- `SpreadsheetConverter.NotKept` names what was lost or counted in the notice `notice.sheets_left_out`. Only named
  (`SheetLosses.cs`; the values and cells stay): pivot tables, macros, links to other workbooks and programs, queries, data
  connections and the data model, scenarios and custom views, the change history of shared workbooks, the style of a table
  (its cells have its looks), pictures behind the cells of a sheet, document properties (title, subject, keywords, comments,
  category and custom ones), phonetic guides, and dialog sheets, chart sheets without a chart Filee reads and sheets whose part
  is missing. Neither kept nor named: the author and dates of the file, which nearly every workbook has, page break previews
  and several sheets selected at once.
- Checked with tests that write, read back and compare (drawings by the printed page), with the Open XML validator and against
  the specifications. Not opened in Excel or LibreOffice.

The XLSX donut also offers **PDF + Edit** (`tool-sheet-studio`). This interactive tool preserves the original
workbook, makes one disposable copy per selected sheet region, applies that region's print settings, and prints it
with the same engine as an ordinary XLSX → PDF: Filee's own print engine (below), or an installed
LibreOffice for a workbook with 3D charts or other objects the print engine doesn't draw yet (without LibreOffice the
studio shows the printer's notice). The caption under the preview names the one that drew it. Every
studio setting (paper, orientation, margins, scale or fit to pages, page order, print area, hidden rows and columns,
manual breaks, sheet choice) is written into the copy and read by the print engine; the sheet's own gridlines,
headings, centring and headers / footers are kept. PDFsharp combines the resulting PDFs. The live preview follows
this exact studio export path and uses PDFium/PDFtoImage for the thumbnails of the pages the strip shows and the
selected large page. An XLSB opens in the studio too: its records aren't rewritten, so Filee's own print engine prints
the region from what the XLSB reader reads, with the same settings put on the sheet (`SpreadsheetPrintBinary`).

## Spreadsheet printing

`SheetPrintConverter` (engine id `sheet-print`) prints XLSX (and XLSM / XLTX), XLSB, XLS (and XLT) and ODS to PDF the way
Excel prints a whole workbook, without Excel or LibreOffice (the built-in engines board, item *Spreadsheet print layout →
PDF*). The readers above keep each sheet's page setup; `Office/Sheets/Print` lays the pages out with Excel's page logic
and draws them with the Filee renderer's PDF writer (`Rendering/PdfPageWriter`, fonts subset by Filee) and its text
services (FontResolver with font fallback, the HarfBuzz shaper, the UAX #14 line breaker).

- **Route.** Cost 12; the engine is not in the default priority list, which adds 9: 21, below LibreOffice's
  fallback (25 + 9). CSV and TSV have no page setup: the Filee renderer lays them out as one table each. Arabic, Hebrew,
  Indic and Thai sheets are shaped. Pictures of the pages go on from its PDF through PDFium.
- **Units** (`SheetPagination`, `SheetRowHeights`, `SheetText`). Excel measures at 96 dpi (0.75 pt a pixel) with
  the Normal style's font at a whole pixel size. A column of width *w* (characters, as files store it) is
  Truncate(((256 × *w* + Truncate(128 / mdw)) / 256) × mdw) pixels, mdw the font's widest digit as GDI
  draws it, from the font's `hdmx` table or rounded (Calibri 11 → 15 px → 7 px; 宋体, 等线, 맑은 고딕 and 游ゴシック 11
  → 8 px). Columns without a width use the file's default width, else baseColWidth (8) digits + 5 px rounded up to a
  multiple of 8 px: 64 px (48 pt) for Calibri 11, 72 px for 맑은 고딕 11. ODS widths are points. A row's height is the
  file's (custom, or the autofit Excel and Calc store), else Excel's autofit: one line of a font is its rounded win
  ascent + descent + 2 px (Calibri 11: 14 + 4 + 2 = 20 px = 15 pt; Arial 10: 17 px; 맑은 고딕 11: 22 px), wrapped
  text a line per line in its column's width, rotated text its extent, at least the sheet's default height; merged
  cells don't count. When the Normal font isn't installed, the metrics of Calibri, Arial, Times New
  Roman and the default fonts of Chinese, Japanese and Korean Excel are known, so the page breaks don't depend on the PC.
- **What prints.** Every visible sheet with something on it (Excel's *Print Entire Workbook*), each with its own page
  setup: its print area (several ranges each start on a new page; whole columns or rows are cut to the used range),
  else its used range — the cells with text, a fill or borders, merged areas and pictures, from the first of them
  (not from A1). Hidden rows and columns take no room. A workbook with nothing to print gives one empty page.
- **Pages.** Scale: *Adjust to* (10–400 %), or *Fit to* N × M pages: the largest whole percent from 10 to 100 at
  which the print area fits (0 = as many as needed); manual breaks don't count then, as in Excel. Each print area is
  cut into columns and rows of pages: before a manual break, and before the column or row that no longer fits inside
  the margins (one larger than a page gets a page of its own). Print titles (rows at the top, columns at the left)
  repeat on the pages after them and take their room; printed headings take theirs. Pages go down, then over (or
  over, then down), centred inside the margins when the sheet asks.
- **Drawing** (`SheetPageRenderer`). Fills (solid; patterns as the mix of their colours; linear gradients), gridlines
  and row / column headings when the sheet prints them, borders (shared with the neighbour, inside merged areas left
  out, hair to thick, dots, dashes, double lines, diagonals), number formats as the readers show them with the colour
  of their section ([Red], [Color10]), numbers too wide for their column as #### (General ones first with fewer
  decimals or in E notation), alignment (General: text left, numbers right, booleans and errors centred; indent;
  fill; justify; distributed; centre across selection; top, centre, bottom, vertical justify), wrap, shrink to fit,
  rotation (−90° to 90°) and stacked text, text running over empty neighbours (to the next cell with text, a merged
  area or the edge of the page; clipped text is left out of the PDF), rich text, right-to-left sheets, pictures and
  shapes anchored to cells or the sheet (the printed range reaches as far as a drawing placed by its size does), and
  conditional formats and sparklines (below).
- **Conditional formats** (`ConditionalFormats.cs` the model all four readers fill, `ConditionalFormatting.cs` the
  rules). Comparisons, text contains / begins / ends, blanks, errors, dates (today, last week, ...), top / bottom N or
  N %, above / below average, duplicate and unique values and formulas, in priority order with "stop if true", give
  cells fills, gradients, font colours, bold, italic, underline, strikethrough, borders and number formats. Two- and
  three-colour scales; data bars (Excel 2007's and 2010's: ends by number, percent, percentile, formula or automatic,
  gradient or solid, border, colours of negative values, the axis, direction, bar only); the icon sets of Excel 2007
  and 2010, custom ones too, reversed or without the value, in Filee's own drawings (`ConditionalIcons.cs`).
  XLSX (conditionalFormatting and the x14 list), XLSB (`XlsbReader.ConditionalFormats.cs`), XLS (CONDFMT / CF, and
  CFEX, CONDFMT12 and CF12 of Excel 2007 and later: `BiffConditionalFormats.cs`) and ODS (style:map conditions and
  LibreOffice's calcext list: `OdsConditionalFormats.cs`). An ODS rule gives its cells a whole cell style, so it also
  changes font, size, super- and subscript, alignment, indent, wrapping, rotation and diagonals. What the printer has
  no drawing for (text shadow, outline, overline, relief, letter spacing and scale, content not to print) is named as
  left out, the rest of such a rule is still applied.
- **Formulas of rules** (`CellFormula.cs` parses, `CellFormulaEvaluator.cs` works them out; cells' own formulas are not
  recalculated, their saved values count). References (relative and absolute, other sheets, names of cells), the
  comparison, arithmetic and & operators and about fifty functions of the kind rules use (AND, OR, NOT, IF, IS...,
  text, dates, COUNTIF, SUM, MOD, ROW, MATCH, VLOOKUP, HLOOKUP, INDEX, ...). The nearest value (MATCH with 1 or -1,
  VLOOKUP and HLOOKUP without FALSE) is only looked for in sorted cells. XLSB and XLS keep formulas as tokens, which `FormulaTokens.cs`
  writes as text first; ODS formulas are put into the same notation (`OdsFormula.cs`). A rule with anything else is
  not guessed at: it isn't applied and is named as left out. Names of XLS files (NAME, with EXTERNSHEET and SUPBOOK for
  their sheets) are looked up too, also ones of cells on hidden sheets. The length, depth and work of formulas are limited; rules
  past the limit are named too.
- **Sparklines** (`Sparklines.cs`, `SparklineDrawer.cs`; XLSX, XLSB and ODS, XLS has none): lines, columns and win/loss with
  their markers, highest, lowest, first, last and negative points, the axis, scales of their own, of the group or by
  number, empty and hidden cells, right to left; also spaced by the dates in other cells. ODS files don't say which
  cells these are, so such a group is named as left out there.
- **Headers and footers** (`HeaderFooterText`). Excel's codes: &L &C &R sections; &P (with +n / −n), &N (the pages of
  the whole PDF), &D and &T (the PC's short date and time), &F, &Z, &A; &B &I &U &E &S &X &Y; &"font,style", &nn and
  &K; &G pictures (XLSX legacyDrawingHF). Different first page and odd / even pages, scale with document, align
  with margins. The header grows down from its margin, the footer up from its. Pages are numbered on across sheets
  unless a sheet sets its first page number. ODS header and footer regions (with page number, page count, sheet
  name, file name, date and time fields) become the same codes, and their height moves the top and bottom margins
  as LibreOffice does when it saves XLSX.
- **Readers.** XLSX: pageSetup (paper sizes by code and paperWidth / paperHeight, orientation, scale, fit, page
  order, first page number), pageMargins, printOptions, headerFooter and its VML pictures, sheetPr fitToPage,
  _xlnm.Print_Area and _xlnm.Print_Titles (rows and columns), manual rowBreaks / colBreaks, sheetFormatPr,
  stored row heights, rightToLeft, font names, superscript / subscript, double underline, pattern and gradient
  fills, diagonal borders, the whole alignment, rich text, dxf styles with conditionalFormatting, and pictures of
  the sheet's drawing (one-cell, two-cell and absolute anchors), those that fill a shape too, stretched or tiled and
  cut to its outline (a preset's or a freeform shape's own, `a:custGeom`, up to 100,000 path commands a drawing),
  TIFF read as PNG (#2461; DOCX, HWPX and ODT get them after the sheet's table, `SheetDocument`,
  those in groups at their share of the group's size, a tiled or cut fill drawn as a PNG). A pageSetup without
  paperSize means Letter (the schema's default, as Excel reads it); a sheet without pageSetup gets the region's paper (A4, or Letter where the
  region measures in inches). Pictures and shapes of XLS (`XlsDrawings.cs`) come from the OfficeArt records: type or own
  outline, fill, line, text, crop, turn, groups, palette and system colours; gradients, arrowheads, metafiles, form controls,
  embedded objects (their picture is drawn), WordArt (plain text), turned groups and adjust values of other presets are
  named as not drawn. XLS (BIFF8): FONT, XF and PALETTE for every cell (blank cells with fills or borders
  too), SETUP, the margin records, HCENTER / VCENTER, PRINTGRIDLINES / PRINTHEADERS, HEADER / FOOTER, page
  breaks, WSBOOL fit to page, the Print_Area and Print_Titles names, DEFCOLWIDTH / STANDARDWIDTH / DEFAULTROWHEIGHT
  and WINDOW2's right-to-left. ODS: the master page of each table's style and its page layout (paper, orientation,
  margins, scale-to percent, pages and X × Y, printed grid and headers, page order, table centring, first page
  number), header and footer regions, table:print-ranges, header rows and columns, page breaks before rows and
  columns, rotation, stacked text, indent, shrink to fit, font names, and pictures and shapes (`OdsDrawing`: frames
  with PNG / JPEG / GIF / BMP / WebP pictures (cropped by fo:clip) or text boxes, rectangles, ellipses, lines, custom
  shapes of a known type or with their own path, polygons, polylines and paths, groups, turned by draw:transform,
  filled in one colour or a draw:gradient and outlined from their graphic style, with their text), charts in their
  place among them. A date without a data style takes the
  standard short date (or date and time) of the document's language, as Calc does (`m/d/yy` for en-US, `dd.mm.yy`
  for de-DE, ...; ISO 8601 for languages Filee has no table for).
- **Pictures in cells** (`CellPictures.cs`, #2408; XLSX, XLSM, XLTX and XLSB, whose metadata part is records). Excel's *Place in Cell* and the picture it saved for
  `IMAGE()` are rich values ([MS-XLSX]): the cell's `vm` → a `valueMetadata` record → the `XLRICHVALUE` future metadata →
  `rdrichvalue.xml`, whose structure `_localImage` points into `richValueRel.xml` and `_webimage` into
  `rdRichValueWebImage.xml`. WPS names a picture of `cellimages.xml` in the formula `DISPIMG("ID_…",1)`. The cell shows
  the picture instead of `#VALUE!` or the formula: as large as the cell or merged area allows with its proportions kept
  (`IMAGE()` sizes 1 to 3: stretched, its own size, the size given; cut off at the cell), on the side a left, right or
  top alignment names, else in the middle. XLSX, XLS and ODS output place it over its cell, HWPX, DOCX, HTML and the other
  document formats put it into the table cell; CSV and TSV leave it out with a note. A picture the file doesn't
  hold, or in a format Skia doesn't read (EMF, WMF, TIFF, SVG), leaves the cell empty with the same note.
  What WPS crops off such a picture (`a:srcRect`) is cut off its file when it is read, so every output has the rest only.
- **Hostile input.** Packages are read within `DocumentLimits` (a malformed part is `InvalidDataException`, a bomb
  `error.document_too_large`); column ranges expand at most 4,000,000 times per workbook, merged areas fill at
  most 10,000,000 index entries, pictures up to 64 MB and `MaxPicturePixels`, header codes up to 4,096 characters.
  Each sheet's page count is checked against `MaxPages` before anything is drawn (a cell in A1 and one in
  XFD1048576 would be about 35 million pages), and the layout runs under `LayoutGuard`. `DocumentFuzzTests` mutates
  an XLSX and an ODS built in code and prints them.
- **Charts** (bar, column, line, area, pie, doughnut, scatter) on a sheet are printed from their chart part by the
  [chart drawer](#charts), with the pictures and shapes of their userShapes over them; an XLSX or XLSB chart sheet
  prints as one page, its chart filling the margins (or, when the sheet isn't sized to the window and the chart is
  clearly smaller than the page, at its own size and place), with the pictures and shapes placed over it and the
  sheet's header and footer (`Workbook.ChartSheets`, for the printer only); ODS charts (chart objects in frames
  anchored to a cell or the sheet) are read by `OdfChartReader` and printed the same way. 3D, radar, stock, surface
  and bubble charts and new chart types (`chartex`) are named, so such a workbook takes LibreOffice where it is
  installed.
- **Notes and tables.** Notes on cells print when the page setup asks for them (XLSX pageSetup cellComments, XLSB
  BrtPageSetup fNotes / fEndNotes, ODS style:print "annotations"): at the end, as a list after the sheet ("Cell: B2",
  "Comment: …", "Reply: …" in the app's language, `SheetWords`), or as displayed, the shown notes in their boxes (the
  legacy VML drawing's anchor and colours, or Calc's annotation box) with a line to their cell (`SheetComments`,
  `SheetCommentList`). Threaded comments (threadedComments and persons parts) are read with their authors and
  replies in place of Excel's legacy copy, and print at the end only. Tables (XLSX table parts, XLSB BrtBeginList /
  BrtTableStyleClient) take the look of their table style: the 60 built-in styles of ECMA-376's
  presetTableStyles.xml or the workbook's own (`SheetTables`), then the cell styles the table and its columns name
  (headerRowCellStyle / dataCellStyle / totalsRowCellStyle, XLSB stStyle*) and their own formats (headerRowDxfId /
  dataDxfId / totalsRowDxfId and the border ones, XLSB nDxf*), under the cells' own formatting. PivotTables (XLSX
  pivotTableDefinition, XLSB PivotTable parts) take the look of their PivotTable style the same way: the 84 built-in
  PivotStyle* of presetTableStyles.xml or the workbook's own, on the page fields, header rows, row labels, stripes,
  subtotal and blank rows and columns, subheadings and grand totals their location and items place
  (`SheetPivots`). Theme colours with a tint come out as Excel shows them (whole-number HLS out of 240,
  `OoxmlColors.SpreadsheetTint`). XLS files have the theme as a package in the Theme record and the colours a cell
  format can't hold in XFEXT records (`XlsColors.cs`): the text, fill, gradient and border colours of cells and the
  colours of conditional formats are the workbook's own; formats a program without XFEXT added or removed (XFCRC's
  count) keep their palette colours. Text in XLSX shapes and text boxes prints with its paragraphs, fonts, bullets and
  numbers, indents and line spacing, inside the preset's text rectangle, with the body's anchor, insets, vertical
  text (vert, vert270, eaVert with CJK upright, stacked) and the shrink "shrink text on overflow" saved; text linked
  to a cell (textlink) shows that cell's text.
- **Not printed yet.** Conditional formats whose formulas use something Filee doesn't work out, and sparklines whose
  cells or dates aren't there (`SheetCapabilities` finds both, and the file's notice says how many); rich text in XLS cells; text running past the
  edge of a page onto the next one; black-and-white and draft printing; the margins a real printer can't print in
  (a PDF has none).

`tests/Filee.Engines.Tests/SheetPrintTests.cs` builds workbooks in code and checks the page count and where each page
starts against the numbers Excel's units give (10 default columns and 48 default rows on A4 with the Normal margins,
scale, fit to pages, breaks, print areas and titles, hidden rows and columns, widths and heights, wrapped text,
landscape Letter, XLS and ODS page setups), and the drawing (fills, patterns, gradients, conditional formats and
pictures by their pixels; headers, footers, page numbers, centring, merged cells, overflow, ####, rotation, stacked
and shrunk text, indents, right-to-left sheets by the PDF's text).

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
- Subsetting (`Fonts/FontSubsetter.cs`) is not a conversion: it serves the Filee renderer's PDF output, see
  [Filee renderer: PDF output](#filee-renderer-pdf-output).

`tests/Filee.Engines.Tests/FontTests.cs` checks every conversion with small OFL fonts in
`tests/Filee.Engines.Tests/Fonts` (see `OFL.txt` there): round trips keep every table byte for byte, a WOFF2 made
by Google's encoder decodes to the source font, and converted CFF glyphs are compared with the originals in Skia.
`tests/Filee.Engines.Tests/FonTests.cs` builds synthetic FON samples in code (`FonBuilder`) and compares every
rendered glyph with its source bitmap.

## Filee renderer: PDF output

Groundwork for Filee's own document renderer (the built-in engines board, item *Layout engine: PDF
backend and font subsetting spike*). The layout engine's page model is drawn through it; the engine itself is the
default document → PDF engine (below).

**Recommended decision (for the maintainer to confirm, "Decisions to make" #1): write PDFs with Skia's PDF backend
(`SKDocument.CreatePdf`) and fonts subset by Filee (option A), not with a page writer of Filee's own on PDFsharp's
low-level objects (option B).**

### The Filee renderer engine

`Typesetting/FileeRendererConverter.cs` (id `layout`, "Filee renderer") reads a document into the document model,
lays it out and writes the PDF in one step, in-process. It is always there and has no setting.

- **What it takes:** HWPX and HWP (read with 한글's stored line layout; HWP through the [HWP reader](#hwp-reader)),
  Word documents (DOCX, DOCM, DOTX, DOTM, and DOC, DOT, WPS through the [DOC reader](#doc-reader)), ODT, RTF, text,
  Markdown, HTML and MHTML, EPUB, KEPUB, MOBI / AZW3 / AZW / PRC, FB2, HTMLZ, TXTZ, the other e-book and markup
  formats Filee reads, CSV and TSV (one table each: sheet print needs a page setup), UYAP documents (the [UYAP reader](#uyap-reader)), and Pandoc's formats when Pandoc is installed, to
  PDF. Pictures of the pages go on from its PDF through PDFium, which applies the image options.
- **Slide decks** (`Slides/SlideFormats.cs`): PPTX, PPTM, POTX, POTM and PPSX, PPT through the PPTX package the
  [PPT reader](#ppt-reader) translates it to, and ODP, OTP and FODP through the [ODP / ODG reader](#odp--odg-reader)
  to PDF, PNG and JPG through the [slide renderer](#filee-renderer-slides): a page or a picture per slide, the
  pictures drawn directly (no PDF →
  PDFium step) with the image options applied.
- **What keeps its route:** workbooks ([Spreadsheet printing](#spreadsheet-printing)), other presentations (Keynote,
  WPS Presentation, StarImpress), drawings ([Drawings](#drawings-visio-odg)) and PDF.
- **Cost 1:** it wins over every other engine whatever its place in the priority list (1 + at most 9). HTML, MHTML and Markdown cost 21 (30 with the 9): WeasyPrint, which the user installs for these files, still
  makes their PDFs (29 at most).
- **What another engine makes a document of first** (`Intermediates`): data files and maps as CSV, e-mails as HTML,
  TeX, AsciiDoc, Typst and man pages as Pandoc's Markdown, and Word backups (`.wbk`) as DOCX are laid out here too, by
  edges at cost 10 for those sources only (`ConversionEdge.Sources`), so no other file takes a detour through the
  renderer. WeasyPrint, when installed, still draws e-mails (cost 1). `LibreOfficeHandOverTests` tries every format.
- **The check before converting** (`ConversionEdge.Checked`, `ICapabilityCheck`): the engine looks through an HWPX, Word
  or ODT package (an HWP as the HWPX package it becomes, a DOC as the DOCX package it becomes) for what it doesn't draw yet — OLE objects (other than Word's embedded equations), charts
  other than the DrawingML ones the [chart drawer](#charts) draws (Word charts, HWPX `hp:chart` parts) and the ODF ones
  `OdfChartReader` reads (ODT chart objects), form controls it doesn't draw (ActiveX, ODF controls), videos, SmartArt without Word's drawing of it — and a deck for what the slide
  renderer doesn't draw (charts the chart drawer doesn't draw without a stored picture, SmartArt without its drawing, presets and text warps it lacks, ...) — and `JobQueue` plans again
  without it (logged). With LibreOffice installed, a Word document, ODT or deck then goes to it: its `HandedOver` edges
  exist only for that second plan, at cost 0 (DOC and PPT at 24, so a DOC → DOCX still goes to LibreOffice
  directly and not over a PDF). A checked edge is only ever a route's first step, where the
  file is the one the engine looked at. Text formats hold nothing it can't draw.
- **Without LibreOffice the renderer keeps the file** (`ConversionEdge.DrawsNamed`): it converts what its check named
  something in as well, and the result says what was left out or drawn another way (`HDocument.LeftOut`,
  `SlideDeck.LeftOut` → `notice.renderer_left_out`, with LibreOffice to install where it would draw the file). Only a
  route with a `HandedOver` edge is worth leaving for; a route through a DOCX of an
  HWP would lose more without saying so. Where there is no such route (no LibreOffice; HWP and HWPX, always) the check
  isn't run at all.
- **When LibreOffice fails on the file** (it stops, runs out of time, can't open it), `JobQueue` starts over with the
  renderer, whose result or reason (a password, a damaged file) counts. Not for a Word 6.0 / 95, Works or PowerPoint 95
  file, which only LibreOffice reads (`ICapabilityCheck.Reads`): there its failure is the reason. A deck → ODG
  whose check names something is, without LibreOffice, drawn from the renderer's PDF.
- **What the check names, the note says.** `RendererNoticeTests` has a small file for each thing the check knows and
  compares the two. Not looked at, since they aren't on the pages: Word's building blocks (`word/glossary`) and comments,
  the definitions of ODF forms (only `draw:control` shows), objects in tracked deletions. A formula in an ODT's text is
  an equation, so it isn't named; one that floats is. An HWP's videos, unknown objects and form controls of a kind that
  isn't known aren't in the HWPX package it becomes: `HwpToHwpx.Write` returns them. A 글맵시 along a shape Filee
  doesn't know is in the note ("WordArt drawn as plain text") but not named: no other engine draws it. Form controls of OpenOffice.org 1.x files are dropped by
  `StarOfficeXml` and neither named nor counted.
  Tests: `LibreOfficeHandOverTests` (each kind, fine and refused, with LibreOffice, without it and with it failing).
- Arabic, Hebrew, Indic and Thai documents are shaped by it and need no other engine.

### How option A writes a PDF

- `Rendering/PageContent.cs` records a page: shaped glyph runs (`GlyphRun`: glyph IDs, positions, the source text
  and HarfBuzz's cluster per glyph), other drawing as `SKCanvas` calls, URL links, links to named destinations and the
  destinations. The same record draws onto any `SKCanvas`, so PNG output comes from the same code as the PDF.
- `Rendering/PdfPageWriter.cs` collects the glyphs every page uses per font, subsets each font once for the
  document, and draws the pages with the subset typefaces into `SKDocument.CreatePdf`. Each run is one text blob with
  its UTF-8 text and clusters (`SKPositionedTextRunBuffer`): Skia writes a Type 0 / CIDFontType2 font with a subset
  tag, a ToUnicode map built from the subset's cmap, and `/ActualText` for clusters that don't map one glyph to one
  character (ligatures, Indic conjuncts and reordered vowel signs, Arabic contextual forms). Right-to-left runs are
  drawn in logical order (glyphs reversed, each at its own position), so text comes out the way it was written in
  readers that take it in content order.
- **Pictures of the pages** (`FileeRenderer.ToImages`, PNG / JPEG / WebP at a given DPI) are drawn from the same page
  record onto a Skia bitmap (`PageContent.Render`), with no PDF → PDFium step. They match PDFium's drawing of the PDF:
  the same glyphs at the same places (SSIM ≥ 0.95 on the matrix's pages; PDFium draws horizontal stems a little darker).
  `ToPdf` and `ToImages` report pages done and stop when cancelled between pages.
- Afterwards PDFsharp adds what Skia can't: the outline (bookmarks, with `/XYZ` destinations) and exact page sizes.
  Skia rounds the media box to whole points (A4 becomes 595 × 842) and draws from its top edge; the media box is set
  to end at that edge (`[0 0.11 595.28 842]`), so nothing moves. Pages of whole-point sizes without an outline skip
  this pass.
- `Fonts/FontSubsetter.cs` keeps the outlines of the used glyphs (and the components of composite glyphs) at their
  original glyph IDs and empties the others; the glyph count is cut to the highest used ID + 1. Kept: glyf / loca,
  head, hhea / hmtx, maxp, OS/2, a cmap of the used glyphs (`Fonts/CmapTable.cs`, formats 4 and 12), post 3.0, name
  records 0–6 and the hinting tables (cvt, fpgm, prep, gasp: some CJK fonts build glyphs with instructions). Layout,
  vertical, bitmap and variation tables are dropped. CFF fonts are converted to TrueType first, only the used glyphs
  (`CffToTrueType`), so Skia always gets a TrueType font. Keeping glyph IDs costs about 1 KB per font after deflate
  (loca and hmtx of the empty glyphs); hinting about 3 KB per font.
- Fonts the subsetter can't take (CFF2, colour fonts) are handed to Skia whole: it draws them as Type 3 fonts (still
  searchable), as it does today.

### What was measured

One A4 page built in code (`PdfPageWriterTests`): Korean (11 pt, 6 lines), English with ligatures and quotes, Arabic
with harakat (right-to-left, right-aligned) and Hindi with conjuncts and reordered vowel signs, four headings with
rules, a link, an outline and a filled box. Latin and Arabic in Segoe UI, Devanagari in Nirmala UI, Korean in the font
of each row. Option B was a prototype on PDFsharp's low-level objects (Type 0 / CIDFontType2, Identity-H,
CIDToGIDMap Identity, its own ToUnicode CMap and per-cluster `/ActualText`, the same subsetter); it drew only text, so
its page had no rules or box. The prototype is not in the repository.

| Korean font | A: PDF | A: fonts embedded | B: PDF | B: fonts embedded |
|---|---|---|---|---|
| Malgun Gothic (TrueType, 13.5 MB) | 72.7 KB | 28.1 + 19.3 + 12.4 KB | 73.4 KB | 27.8 + 19.0 + 12.2 KB |
| Noto Sans KR VF (variable TrueType, 10.4 MB) | 57.5 KB | 12.3 + 19.3 + 12.4 KB | 57.9 KB | 12.1 + 19.0 + 12.2 KB |
| Pretendard (CID-keyed CFF, 1.6 MB) | 57.2 KB | 12.4 + 19.3 + 12.4 KB | 57.7 KB | 12.2 + 19.0 + 12.2 KB |
| S-Core Dream (CFF, 0.7 MB) | 56.0 KB | 11.0 + 19.3 + 12.4 KB | 56.2 KB | 10.9 + 19.0 + 12.2 KB |

- **Without Filee's subsetter**, Skia embeds the whole font: one line of Malgun Gothic makes a 7.45 MB PDF, one line of
  Segoe UI 550 KB, and the variable fonts and CFF fonts above come out as Type 3 fonts.
- **Size**: both options under 200 KB with every font embedded as a subset (`ABCDEF+` tag, FontFile2), under 75 KB
  in fact. The writers' own overhead differs by less than 1 KB.
- **Text**: PdfPig reads back the exact source text from both (content order, `/ActualText` spans replacing their
  glyphs): every cluster whole, Arabic in logical order, with every Korean font.
- **Look in PDFium** (PDFtoImage, rendered at 300 dpi and averaged down to 100 dpi, compared with Skia's own picture
  of the page; SSIM over the windows with ink): A 0.946–0.954 with 0.45–0.5 % of the pixels more than 64 grey levels
  apart, B 0.960–0.971 with 0.07–0.2 %. B also matches PDFium's picture of the same glyphs drawn as paths (0.99),
  A less (0.945). Crops at 300 dpi look the same: the difference is anti-aliasing, most likely because PDFium draws
  Skia's text through a flipped text matrix (`1 0 0 -1`), not glyph shapes or positions (PdfPig finds all 966 glyphs
  of both files within 0.001 pt of each other).
- **Speed**: A 0.17–0.4 s for the page including subsetting (1.1 s for Pretendard, whose 1.6 MB CFF is parsed whole),
  B 0.03–0.17 s.
- **Not checked**: browsers (Chrome and Edge use PDFium, the engine checked; Firefox's pdf.js wasn't run), Adobe
  Acrobat and macOS Preview; the full Noto Sans CJK OTF (not installed here: CID-keyed CFF is covered by
  `FileeTest-CID.otf`, a subset of Noto Sans KR OTF, and by Pretendard locally); Linux and macOS. Set
  `FILEE_RENDER_OUT` to a folder when running `PdfPageWriterTests` to keep the PDFs for a look in those viewers.

### Why A

- Text is a draw, not the hard part: both options write the same small, searchable PDFs, because the subsetter, the
  cluster handling and the logical order do the work in both.
- Everything else a page has, A gets from Skia: paths, strokes and dashes, gradients, clipping, transparency, pictures
  (JPEG passed through, others deflated with soft masks), links and destinations. B would need its own writer for each
  of them, and the PNG route would need a second renderer that has to look the same (the planned check is SSIM ≥ 0.99
  between PNG and PDF). The [EMF/WMF renderer](#emf--wmf-renderer) draws to `SKCanvas` and gets PDF for free with A.
- A's workarounds are small and contained in `PdfPageWriter`: exact page sizes and the outline through PDFsharp, a
  document-wide glyph collection before drawing (the page model is complete by then).

What A can't do, as of SkiaSharp 3.119: tagged PDF (Skia's structure tree API isn't in SkiaSharp), ActualText spans
other than per cluster, and control over the font dictionaries (Skia's subset tags are `AAAAAA+`, `BAAAAA+` … in every
document). If tagged PDF (PDF/UA) becomes a goal, it would need post-processing or option B.

### Still open

- Variable fonts: the subset is the default instance. A non-default instance needs an instancer that applies gvar /
  HVAR deltas before shaping and subsetting. The font resolver doesn't pick one: it uses a variable font at its default
  instance and reports a missing weight as synthetic (see [fonts, shaping and Unicode
  tables](#filee-renderer-fonts-shaping-and-unicode-tables)).
- CFF2 outlines can't be converted or subset yet (Type 3 through Skia). The font resolver uses a CFF2 font only when no
  other font for its script is installed.
- HarfBuzzSharp's `Blob.FromStream` let HarfBuzz read freed memory in the spike's shaper (wrong glyphs, then a
  crash). The layout engine's shaper (`Typesetting/Shaper.cs`) hands HarfBuzz `PageFont.Data` pinned for as long as
  HarfBuzz's face lives.

The spike also fixed CID-keyed CFF fonts whose Top DICT and font dictionary both carry a units-per-em scale (Top DICT
1/2048, font dictionary 1/1000, as in Pretendard): the two FontMatrix scales were multiplied, so OTF → TTF and EOT gave
glyphs a thousand times too small. They are now combined the way rasterizers do (`CffFont.Combine`).

`tests/Filee.Engines.Tests/FontSubsetterTests.cs` checks the subsetter with the small OFL test fonts (same outlines
and advances at the same glyph IDs in Skia, composite components kept, CFF converted, tables dropped, cmap round
trips); `tests/Filee.Engines.Tests/PdfPageWriterTests.cs` builds the page above and checks size, fonts, text and the
PDFium picture, with each installed Korean font (Malgun Gothic, Noto Sans CJK, Noto Sans KR VF; skipped when none is
installed), plus page sizes, links and the outline. The page also passes the render quality harness's read-back checks.

### Render quality harness

How the renderer is measured, against another renderer and against the PDFs 한글 printed: [RENDER-QUALITY.md](RENDER-QUALITY.md).
A feature matrix of documents written in code, read-back checks of the PDF (text, overlapping glyphs, page and
margins, page count, baselines, embedded fonts), a compare of two renderings (page count, line breaks, per-page SSIM
at 100 dpi) with thresholds kept in `tests/Filee.Engines.Tests/RenderQuality/render-thresholds.json`, and
`build/render-compare.ps1` for a private corpus. The layout engine plugs in at `DocumentRenderers.Candidate`.

## Filee renderer: fonts, shaping and Unicode tables

The text services of Filee's own document renderer (the built-in engines board, item *Layout engine: font resolver, HarfBuzz
shaper and Unicode tables*), in `src/Filee.Engines/Typesetting`. No converter uses them yet; paragraph layout, CJK
typography and the bidirectional algorithm build on them. They use only what Filee already runs in-process: SkiaSharp's
font manager, HarfBuzzSharp and .NET.

- **Font slots** (`FontSlots.cs`): which of a run's fonts draws a character. 한글's seven language slots (한글, 영문, 한자,
  일어, 외국어, 기호, 사용자) go by script: ASCII, Latin-1 and the spacing modifiers to 영문, quotes, dashes, CJK
  punctuation, fullwidth forms and other symbols to 기호, private use to 사용자, Greek, Cyrillic, Arabic, Thai, ... to
  외국어. Word's four run fonts: ASCII to `ascii`, right-to-left, Brahmic and Southeast Asian scripts to `cs`, CJK
  scripts and blocks to `eastAsia`, the rest to `hAnsi`; with `w:hint="eastAsia"` ambiguous-width characters and
  private use go to `eastAsia`. Word's finer rule for Latin-1 letters in Chinese text (hint plus East Asian language)
  isn't made. A grapheme cluster takes the slot of its first character, so marks stay with their base.
- **Font resolver** (`FontResolver.cs`, `FontNames.cs`, `SystemFonts.cs`): installed fonts through `SKFontManager`
  (DirectWrite, CoreText, fontconfig); nothing is downloaded or shipped.
  - Fonts installed while Filee runs (#2041): Skia's own font manager lists the fonts once per process. Each document,
    sheet, slide or drawing conversion starts with `SystemFonts.Hold`, which compares the dates of the font folders
    (`FontFolders.cs`, well under a millisecond on Windows) and lists the fonts again only when one changed; a document that
    names a missing font lists them again too (`DocumentFonts`). The conversion keeps the fonts it started with, also
    when another one lists them again meanwhile, and the lookups are kept when the list comes out the same.
  - Names: a family is found by its name, by its name without trailing style words ("Pretendard Medium" is weight
    500), and by other names: Korean ↔ English names (함초롬바탕 ↔ HCR Batang, 맑은 고딕 ↔ Malgun Gothic, the HY
    fonts, Nanum fonts; checked against the fonts' name tables), the fonts built into 한글 (한양신명조, 한양중고딕, ...)
    → the HY TrueType fonts of the same design, and metric-compatible replacements (Arial → Liberation Sans, Calibri →
    Carlito, ...). Generic families (serif, sans-serif, monospace) get the language's default fonts.
  - Style: the face nearest the requested weight and slant by the CSS matching rules. A bold or italic the family
    lacks is reported as synthetic (`ResolvedFont.SyntheticBold` / `SyntheticItalic`) for the drawing to fake.
  - Missing fonts and the document-wide rules come from `FontSubstitution.cs` over the installed fonts
    (`InstalledFonts.cs`): a missing font is replaced by an installed one of the script its name points to (else the text's language) and the same
    style (serif or sans); `Plan` swaps Korean default fonts in Chinese or Japanese text (#64) and gives text without
    Hangul, Han or kana one font that has all of it.
  - Per-cluster fallback: a run is split into pieces each drawn by one font. A grapheme cluster keeps the run's font
    when it has every character of it, else takes a font already used in the run, a font for its script (a list per
    script: Nirmala UI, Leelawadee UI, Noto, Lohit, ... ; Han by the text's language), then the platform's own
    fallback (`SKFontManager.MatchCharacter`). On Linux that fallback can name a bitmap font without the character
    (Misc Fixed Wide, #2412): it only counts when it has the character and outlines, else the installed fonts are looked
    through, sans-serif first. Punctuation and spaces stay with the font of the text around them.
  - Variable fonts are used at their default instance: HarfBuzzSharp 8.3 has no binding for variation coordinates, the
    PDF subset is the default instance, and Filee has no instancer. DirectWrite's named instances of one variable
    font count as one face, with the weight the font's own OS/2 table gives; a heavier weight is synthetic bold.
  - CFF2 fonts (Source Han VF and the like) are used only when no other font for their script is installed: the
    subsetter can't take them, so Skia would embed them as Type 3 fonts (still searchable, not subset).
- **Shaper** (`Shaper.cs`): HarfBuzz shaping generalised from `Vector/GlyphOutlines.cs`. A run is shaped with up to
  five characters of the paragraph on either side as context (HarfBuzz's own context length), so a word split into two
  runs still joins and reorders as one. Results are in font units, cached by font, features, script, direction,
  language and the run's text with its context, and carry glyph IDs, advances, offsets, HarfBuzz's cluster per glyph
  (monotone graphemes, visual order) and its unsafe-to-break flags for the line breaker. `ShapedRun.ToGlyphRun` makes
  the page model's `GlyphRun` (`PdfPageWriterTests` now builds its page with it). `Shaper.Metrics` gives ascender,
  descender, line gap, Win metrics, x-height, cap height, underline, strikeout and super / subscript metrics.
- **Unicode tables** (`UnicodeData.cs`, `UnicodeData.Generated.cs`): Line_Break, Bidi_Class, Script and
  East_Asian_Width for every code point, as range tables searched by binary search, and the paired brackets of the
  bidirectional algorithm; unassigned code points get the
  UCD's defaults (`@missing` lines: ID for the CJK blocks, R and AL for the right-to-left blocks, ...).
  `build/generate-unicode-tables.ps1` downloads the pinned UCD files from unicode.org into `build/.cache` (SHA-256
  checked, not committed) and writes the C# file, which is committed (Unicode License v3, in THIRD-PARTY-NOTICES.md).
  - Version: **Unicode 16.0.0**, the version .NET 10 uses for `CharUnicodeInfo`, `Rune` and `StringInfo` (checked by
    a test over every code point), so the layout engine's properties and .NET's grapheme clusters and categories agree.
    HarfBuzz 8.3 inside HarfBuzzSharp uses Unicode 15.1 for its own normalization and mark handling; the scripts added
    in 16.0 (Garay, Todhri, Sunuwar, ...) shape with HarfBuzz's default shaper until HarfBuzzSharp moves on. Change the
    version together with the target framework: update `$Version` and the hashes and run the script.

Tests: `FontSlotsTests`, `UnicodeDataTests`, `FontResolverTests` (a fake font list like `FontSubstitutionTests`, plus one
check of the installed Malgun Gothic) and `ShaperTests`. The shaper is checked three ways for Arabic, Devanagari,
Gujarati, Thai and Hangul jamo: against HarfBuzz itself (the text shaped the plain way, one buffer with guessed
properties) with every installed font of the script, against recorded HarfBuzz output for the pinned Noto fonts of
`build/fetch-fonts.ps1` (CI fetches them; there is no pinned Gujarati font), and by what each script needs whatever the
font (joining forms and lam-alef, vowel signs drawn before their consonant, conjuncts, the SARA AM split, jamo composed
into precomposed syllables, a dotted circle only for a broken cluster).

## Filee renderer: line breaking and paragraph layout

본 제품은 한글과컴퓨터의 한/글 문서 파일(.hwp) 공개 문서를 참고하여 개발하였습니다. (The layout engine's HWP and HWPX handling was checked against Hancom's published HWP 5.0 file format
document, whose license asks for this notice in the product's interface, manuals, help and source; it is also in
THIRD-PARTY-NOTICES.md, which the About page shows.)

Paragraph layout of Filee's own renderer (the built-in engines board, item *Layout engine: paragraph layout and line breaking*),
in `src/Filee.Engines/Typesetting`.

- **Line breaking** (`LineBreaker.cs`): UAX #14 at Unicode 16.0, rules LB1–LB31; it passes all 16,672 cases of
  Unicode's `LineBreakTest.txt` (checked when written; the file isn't kept, `LineBreakerTests` covers each rule
  family). Tailorings: 한글 어절 keeps non-Latin words whole (Hangul, and as 한글 does Chinese and Japanese characters,
  East Asian punctuation and quotation marks: a run without spaces is one word, broken between characters only when
  longer than a line), 글자 breaks between syllables as UAX #14 does (한글 writes
  them the other way round from the names: `breakNonLatinWord` BREAK_WORD is 어절, KEEP_WORD 글자; the binary HWP
  of the same document and 한글's own line layout say so); Latin words broken anywhere (`breakLatinWord` BREAK_WORD,
  Word without `w:wordWrap`); a document's own characters forbidden at a line's start or end (Word
  `w:noLineBreaksBefore` / `After`). Hyphenation keeps words whole (no dictionaries), and Thai, Lao, Khmer and Myanmar
  break only at spaces until there is dictionary breaking.
- **Paragraph text** (`ParagraphText.cs`): the inlines as one string (tabs, line breaks as U+2028, links and bookmarks
  kept, a list item's number or bullet in front, followed by a tab when the paragraph hangs) and each character's style:
  the font, 장평, 자간, relative size and 글자 위치 of its 한글 language slot, or Word's run font, scale, absolute
  spacing and raise. 한글's 자간 is a share of each character's own width (장평 applied), not of the font size, so a
  space or a narrowed character closes up less (한글's stored line layout breaks where this puts the line end). 한글's
  "글꼴에 어울리는 빈칸" off (`useFontSpace="0"`, as in Filee's template) makes a space half the size
  wide, and `useKerning="0"` turns the font's kerning off; both are read into `HCharLayout`.
- **Layout** (`ParagraphLayout.cs`, output in `LineBox.cs`): items of one style, font, script and direction are shaped
  (`Shaper`), lines fill greedily to the column width and break at the last opportunity (a word wider than the line
  between clusters), spaces hang at the line end. 최소 공백 (`condense`) keeps a word that fits once the spaces
  shrink; `lineWrap` KEEP and SQUEEZE hold the paragraph on one line. Each line's parts are shaped again with their
  context, so a break inside an Arabic word or after an Indic cluster shapes as it ends.
  - Alignment: left, right, centre; justify widens the spaces (the clusters where a line has none) on all but the last
    line; distribute (배분) widens between all clusters, the last line too. Indents and hanging indents as the model
    has them; the start indent of a right-to-left paragraph is on the right.
  - Tabs: left, right, centre and decimal stops with dot, dash and solid leaders, measured from the paragraph's left
    indent as 한글 does; default stops every 40 pt; a hanging indent is a stop on the first line.
  - Line height by the paragraph's rule: 한글's percent, fixed, at least and between lines measure from the font size
    with the baseline at 85% of the text height (as 한글's stored line segments put it); Word's multiple and 한글's
    "글꼴에 어울리는 줄 높이" from the fonts' OS/2 win ascent and descent.
  - Characters: size, ratio, letter spacing, baseline shift, super- and subscript, colour, shade, underline,
    strike-through, links and bookmarks; synthetic bold and italic (`GlyphRun.Embolden` / `SkewX`) for faces a family
    lacks. Synthetic bold (documents, sheets and slides) grows each stroke by 3.1 % of the font size, Skia's own
    amount. Measured for #2346: WPS's PDFs have an outline of 2.9 %, LibreOffice's 3.3 %, DirectWrite's bold simulation
    grows by 2 %. Word itself wasn't there to compare with.
  - Text set as one character (`ParagraphLayout.Characters.cs`, `HTextObject`): 덧말 and Word's `w:ruby`, the small text
    over or under the main one, half its size unless the file says otherwise, along it as aligned; it makes the line
    taller. 글자 겹치기 (`hp:compose`): the characters over each other, or in a circle, square, triangle, rhombus … as wide
    as the text is high (reversed: filled, with white characters), narrowed to fit. The proportions of the frames and the
    reading of `charSz` (tenths of the text's size up or down) are ours, not compared with a page printed by 한글.
  - Both go to the other formats as what each has (`HRuby`, `HCompose`), and are read back from them:

    | | Ruby | Overlapping characters |
    |---|---|---|
    | HWPX, HWP | `hp:dutmal`: size as a ratio, not a colour or font of its own | `hp:compose` |
    | DOCX | `w:ruby`; none below its text, so such a small text goes above | the enclosed character Unicode has (⑫, ㉮, ❸), else the EQ field Word's "Enclose Characters" writes (`eq \o\ac(○,12)`), with the nearest of ○ □ △ ◇ and their filled ones |
    | ODT | `text:ruby`, the small text's look a named style | the enclosed character, else the text |
    | HTML, EPUB, Kindle | `<ruby>` with `<rp>`, for readers without ruby | the enclosed character, else the text |
    | TXT, Markdown and the rest | the base text alone | the text |

    An EQ field has no result text, as Word writes it; its arguments are parted by a comma, which Word reads by the
    system's list separator (a semicolon in some countries). `DocxReader.Characters.cs` reads both, and the phonetic guide
    of `.doc` files, an EQ field too. A base longer than 40 characters in HTML and ODT, which break it over lines, stays
    text (in HTML with the small text in parentheses, as is a ruby with pictures, links or another ruby in it).
  - 글맵시 is a text box whose text fills it (`HTextArt`, as WordArt), in its own font. 한글 stretches what the glyphs draw
    over the box, not their lines. Its fill (one colour or a gradient over the whole text), its outline and its shadow
    (`DROP` a copy, `CONTINUOUS` one joined to the text; the offsets are percent of the text's width and height) are drawn
    as outlines of the glyphs; the glyphs stay on the page all but transparent, for the PDF's text.
    - **Shapes** (`TextArtShapes.cs`, `TextArtBend.cs`, `TextArtCircles.cs`): `textShape` bends those outlines, all 55 names
      and numbers (0 to 54). Shapes 0 to 47 have a left, right, upper and lower edge the text is stretched between, by the
      shape's points (`hp:outline`) where the file moves them; the outlines are bent by the code slides use (`TextWarp.cs`).
      The arches and circles (48 to 54) have their letters standing on a circle, whole, each stretched with the box.
    - **What it rests on.** Hancom's document of HWPML numbers the shapes but doesn't show them; the order of the names is
      that of the element model Hancom publishes. No document says how a shape looks. The edges and circles were measured
      on what 한글 2024 draws, and all 55 were compared with its pictures by eye, for one line of text. Assumed: a curved
      shape whose points are moved keeps its curve, scaled (up to 0.03 of the box off 한글's where it was checked); the
      circles' measures come from one font, texts of one to seven lines, and are within a few hundredths of the circle;
      the space between the lines doesn't change with the text art's line spacing there.
    - A name or number after 54 is the plain box, and the note says so.
    - **HWP** has the rest of the record after the font style (font type, shape number, line and character spacing,
      alignment, shadow, points) in the order HWPML has them. Both directions carry it.
  - **Word's WordArt** is bent too: a text box with `a:prstTxWarp` into the shape slides have, with its adjust values, and
    VML text of the built-in WordArt types (`o:spt` 137 to 175) into the DrawingML shape [MS-ODRAW] 2.4.24 names for the
    number. A VML adjust value is taken over only where the file's `v:shapetype` shows that it counts the same thing (its
    default is DrawingML's); else the shape has its default. Plain text (136), which watermarks are, and text on other
    shapes are stretched over the box as before. VML WordArt in the line of text (no position of its own) is drawn in its
    shape when that isn't the plain one, and stays text for the other formats. How text goes along the arch shapes isn't
    in the standard (the slides' WordArt has the same choice); that `fitpath` spreads the letters from one end of the
    line to the other is an assumption. Not compared with Word. Text of more than 1,000 letters is stretched, not bent.
    WordArt in `.doc` files isn't read, nor is a turned or mirrored text of its own.
  - Direction: a simplified bidirectional algorithm (strong letters and numbers set the levels, neutrals take the
    direction around them, rule L2 reorders). The runs stay in logical order in the page, so the PDF's text reads as
    it was written. Explicit embeddings, isolates and brackets come with the bidi milestone.
- **한글's stored lines** (the built-in engines board, item *Layout engine: honor stored HWP/HWPX line layout*): an HWPX that
  한글 saved stores each line's start, height and baseline (`hp:linesegarray`), and 한글 draws from them when it opens
  the file rather than breaking the lines again (checked with 한글: a paragraph whose stored line no longer fits is
  squeezed into it; without the stored lines 한글 breaks it like Filee).
  - The reader converts 한글's text positions, which count every control (tab, field, object, note, equation, section
    and column definition, bookmark) as eight and line breaks and special spaces as one, as Hancom's HWP 5.0 document
    defines them, into positions in the layout's text (`HLineLayout.Starts`). A paragraph a table splits, or a start
    inside an object, keeps no positions.
  - The layout uses them when the lines weren't estimated by Filee and, for text in a font that isn't installed, the
    font standing in for it still fits each stored line (within 8%: Hangul is as wide in nearly every font); otherwise
    it breaks the paragraph itself and says why (`ParagraphBox.StoredLinesIgnored`).
    Each line then takes its stored height and baseline, its place beside an object, and a stored line wider than the
    line is now squeezed between its characters. A place beside an object is measured against a whole line, which
    한글 stores from the paragraph's left margin to the column less its right margin; a paragraph whose first line is
    already beside an object (every line next to a chart, say) is measured against those margins.
  - On the HWPX files attached to Filee's issues, 768 of 769 stored paragraphs convert. The body text of the one
    single-column document breaks exactly where 한글's own PDF of it does; the rest of the pages differ where tables,
    columns and equations are, which later items lay out.
- **Page composer** (`PageComposer.cs`, built-in engines board item *Layout engine: page composer*; `FileeRenderer.cs`
  writes its pages as a PDF):
  - Pages: each section starts a page with its paper, margins and gutter; the body runs from the top margin and header
    area to the footer area; a page break before a paragraph starts a page, a column break the next column (a page in
    a one-column section).
  - Keep rules: keep lines together, keep with next and widow / orphan control (two lines on either page); none moves
    anything off an empty page.
  - 한글's stored layout: lines on it take 한글's page breaks (the stored first-line-of-page flag) and their stored place
    on the page, while the page so far follows it; a paragraph broken again, or a table not as high as 한글 laid it out
    (its line for it, else its stored size), ends that until 한글's next page or column (a column break, or in columns
    a stored place smaller than the last: where 한글 started the next column, Filee does too unless it moved on by
    itself).
  - 한글's numbers: a list number in its own character format (paraHead charPrIDRef), the lines after it hanging under
    the text when the number indents its paragraph (autoIndent); a note's reference in its run's format (an exam's
    endnote numbers are white); a page that hides its header or footer (hp:pageHiding) shows none.
  - Word's numbers: in the paragraph mark's run format with the level's `w:rPr` over it (a bullet keeps the mark's
    font, its character being mapped to Unicode), starting at, centred on or ending at the first line's indent
    (`w:lvlJc`); a tab stop between a hanging first line's start and the left indent counts on that line.
  - Headers and footers: both, odd or even pages by page number, none on a section's first page where it hides them,
    laid out in the header and footer areas. Page numbers count on across sections unless one restarts them; page
    number fields show their page's number, total pages fields the count (a first pass finds it when the body has one).
    A new number in the middle of a section (hp:newNum) numbers its own page and the pages after it.
  - 한글's automatic page number (hp:pageNum, read for layout as `HSection.PageNumber`) is drawn apart from the footer,
    in the character format of the "쪽 번호" style and its number format (letters and 가나다 counted round: page 33 is
    G), across the text width by its position, its baseline 0.3 of its size above the footer area's bottom (measured
    on 한글's PDFs), under the body as 한글 writes it; hp:pageHiding hidePageNum leaves it out.
  - Pictures laid out like characters (no anchor) take their size on the line (their own, else their pixels at 96 dpi)
    and stand on the baseline, 한글's objects set like a character as high as they are with their outer margins (85%
    above the baseline, as 한글's stored lines have them); links, bookmarks and headings (the PDF outline) as before.
  - Models read from other formats (TXT, Markdown, HTML, EPUB, FB2, MOBI, DOCX ...) leave formats to the 한글 style;
    with a `StyleResolver` every paragraph and run is resolved first, as the HWPX writer would write it. Their code
    lines (a code block's paragraphs, or paragraphs all of whose text is shaded as code) take a monospaced font where
    they name none and are set solid (130 %) without paragraph spacing, the style's space after coming back at the end
    of the block. A missing monospaced font (Menlo, "... Mono", "... Code", GulimChe) is replaced by an installed one.
  - Master pages (바탕쪽): laid out from the top of the body, as wide as it, behind everything on the page (in front of
    the text when the master page says so): the one for odd or even pages, else the one for both; the last-page and
    chosen-page masters replace it on their page, or are drawn with it when they overlap (겹치기). None on a section's
    first page where it hides them (hideFirstMasterPage), nor on a page that hides them (hp:pageHiding).
  - Page borders and backgrounds (쪽 테두리/배경, hp:pageBorderFill) under everything else: the odd or even pages' one
    where it draws something, else the one for both pages. As 한글 prints them, textBorder="PAPER" puts the border
    around the body grown by its offsets (around the header and footer areas too when they are inside), "CONTENT" its
    offsets in from the paper's edges; the background fills the paper, the page inside its margins or the border.
    The section's visibility (border, fill: all pages, all but the first, only the first) and a page's hp:pageHiding
    (hideBorder, hideFill) leave them out. Word's page borders (w:pgBorders) take the same place: w:space points in
    from the paper's edges (offsetFrom="page") or out from the text and around the header and footer areas, on all
    pages, the first or all but the first (w:display); line styles it doesn't draw become a single or double line,
    picture borders a single line. Word draws its page border over the text and objects unless w:zOrder="back".
- **Columns, footnotes and endnotes** (`PageComposer.cs`, built-in engines board item *Layout engine: multi-column layout,
  footnotes and endnotes*):
  - Columns: a section's newspaper columns at their gap, with a separator line between them when the section has one;
    text fills a column, then the next, then the next page. A column break starts the next column; 한글's stored lines
    that started a column (the stored first-line-of-column flag) start one.
  - Columns of their own widths (Word w:cols equalWidth="0", 한글 sameSz="0", ODF style:column rel-width): each its
    width and the gap after it, scaled to the text width, the first at the right in a right-to-left section. A
    paragraph going on in a column of another width is laid out anew from where it broke, a table from its next group
    of rows (a row split across the columns keeps its first part's widths); they are not balanced where columns change
    on a page (their lines are as wide as the column they were laid out for).
  - Columns changing on a page (한글 다단 설정 나누기, Word's continuous section break): the columns before are balanced,
    the first ones taking the odd line as 한글 does, and the new ones start under them. At the end of a section they
    are left as they are (neither 한글 nor Word balances there).
  - Note references show their number raised, in the section's note format (한글 각주 모양 / 미주 모양: number type,
    the characters around it); 한글's own numbers, else counted on through the document. The number also starts the
    note.
  - Footnotes go to the foot of the page their reference is on. As 한글 sets them, each is as high as its text from
    its first paragraph's space before, without the spacing below its last line; they stack with the section's space
    between notes, the last ending at the body's bottom, under the separator line (5 cm, 2 cm, a third of the column,
    the column, or a length) with the section's space above and below it. A line whose footnotes don't fit goes on
    with them; footnotes referenced in table cells go to the page the table ends on.
  - Endnotes follow the last section's body on a page of their own, or right under the text after the separator line
    when the section says so (한글 "beneathText").
  - Measured against 한글's own PDFs: hwplib's 각주미주 sample breaks and numbers every line as 한글 (<I>, <II> under a
    full-width line, the endnote on page 2 at 한글's baseline), its separator line at 한글's place and footnotes within
    0.8 pt; hwpxlib's three-column sample has every line as 한글's, on two pages, in the same columns.
  - Not yet: footnotes go across the text width also in columns (한글 puts them under each column); the separator line is solid; a note's own number is not
    raised where the section asks for it.
- **Tables** (`TableLayout.cs`, built-in engines board item *Layout engine: tables*):
  - Grid: cells take their column (or the next free one past cells spanning down from above) and their row and column
    spans. Columns take the table's absolute widths, else its relative ones (columns without one share the rest), else
    equal shares; tables of other formats (a spreadsheet's columns) are scaled down to the text width when wider, 한글's
    keep the widths 한글 gave them.
  - Word's column widths: the grid (`w:gridCol`), else the cells' preferred widths (`w:tcW`, a length or a share of the
    table), else the content. Autofit tables (not `w:tblLayout fixed`) widen a column to its longest word (a cell
    spanning columns widens them together) and the table to its preferred width (`w:tblW`, a length or a share of the
    text column). A table wider than its room (from its indent to the column's edge, or its cell for a nested table,
    which never overflows it) gives up first what its columns have beyond their widest line, then down to their longest
    words; a fixed table in the body keeps its widths and runs into the margin (both when centred). Cell margins
    nothing gives are Word's 0.19 cm at the sides. Grid columns a row leaves empty take its `w:wBefore` / `w:wAfter`;
    cells spaced apart (`w:tblCellSpacing`) sit that far in from their columns and rows, the table's border around
    them. Documents in Word 2010's compatibility mode or older (and those whose settings don't say) measure `w:tblInd`
    to the first cell's text, so the table sits a cell margin further out. RTF rows with `\trautofit1` are sized as
    Word's autofit tables.
  - Cells: padding (the cell's, the table's, else 한글's 1.8 × 0.5 mm), content laid out at the column width less it,
    nested tables included; lines on 한글's stored layout take their stored place in the cell. A row is as high as its
    own height or its tallest single-row cell, whose height is its content without the spacing below its last line (as
    한글 sizes cells); a cell spanning rows stretches its last row. Content sits at the top, middle or bottom.
  - Drawing: fills (a colour, or a picture stretched over the cell: 한글 imgBrush), content, then borders (the cell's,
    the table's, else a thin grid) as solid, dashed, dotted, dash-dot or double lines at their width; captions under
    the table.
  - Pages: rows bound by spanning cells move together; a table that must not split (한글 나누지 않음) moves whole when it
    fits on a page; others split between rows (한글 셀 단위로 나눔) or, where rows may split (한글 나눔 and sources that
    don't say), inside a row's cells unless the row must not split; header rows repeat on every page.
  - 한글's placement: the outer margin (`hp:outMargin`) around the table, the offset of a table placed at its paragraph
    (`vertOffset`), the paragraph a table sits in as a character (the model's empty part before it takes no line; the
    table takes the paragraph's stored place and line spacing), the text after a table that starts its paragraph (its
    stored lines still map, `HTable.OpensParagraph`), and a table that is all its paragraph holds as a character: it
    takes that line's stored place, height and line spacing (`HTable.Line`; 한글 often stacks such tables with a negative
    spacing). A table as high as 한글's line for it keeps the page on 한글's stored places.
  - Measured against 한글's own PDFs (exported by 한글 automation) of the HWPX files attached to Filee's issues: the
    form of #49 (행정정보동의서) breaks every line where 한글 does, on one page as 한글, every line within 0.8 pt of
    한글's; the other form (강사카드) now takes one page like 한글's, 97% of its lines the same.
  - Measured: those formats compose without losing text (read back from the PDF), and some 650 pages of Korean text
    compose in about 6 seconds (the item asks for 640 pages in 30 s, #127).
- **Floating objects** (`FloatingObjects.cs`, built-in engines board item *Layout engine: floating objects*):
  - Placement as 한글 places objects, measured on 한글's PDFs of written test files: across, against the paper, the text
    area between the margins (PAGE), the column or the paragraph within its indents; LEFT from the left edge, RIGHT the
    offset in from the right edge, CENTER from the centre; INSIDE and OUTSIDE by the page's side. Down, against the
    paper or the body (PAGE) the same way, or from the top of the paragraph's first line (PARA: whatever the alignment,
    never above it).
  - Drawing: pictures with their crop inside their inner margin (`hp:inMargin`) under their outline; rectangles
    (rounded), ellipses, lines, polygons, curves (smooth through their points, as 한글 draws them) and arcs
    (counterclockwise from the first axis point) with a colour or gradient fill and their outline style; free-form
    paths with holes and several parts, filled even-odd or, where an ODF file says so, non-zero; rotation and
    mirroring about the centre; text boxes as their shape with their paragraphs and tables inside their padding, at
    the top, middle or bottom. Objects behind the text are drawn under the page's text, the others over it, by z-order.
  - Where: objects of body paragraphs on their page; of table cells, headers, footers and text boxes in their list
    (against the list, or against the paper or page for those that say so), a cell growing and a text box centring to
    hold the objects placed at their paragraph. Pictures, shapes and text boxes laid out like characters take their
    place on the line.
  - Text wrap: lines on 한글's stored layout already leave the room 한글 left. Lines laid out anew go beside objects
    text goes around (on the object's wider side) and below objects text goes above and below; a paragraph's own
    objects are placed before its lines for that.
  - Measured against 한글's PDFs: every anchor of a written test file within 0.7 pt; hwplib's 곡선·호 sample as 한글
    draws it; hwpxlib's rectangle-in-rectangle sample with every line where 한글 has it (SSIM 0.91); a 보도자료 from
    issue files with the ministry emblem in its header cell and every body line within 0.4 pt; a stamped certificate
    with its seals (against the paper, beside the paragraph, in a table cell over "(인)") where 한글 puts them.
  - Sizes: drawings other than pictures take the size 한글 laid them out at (hp:curSz) where it is given, as hp:sz may be
    a share of the column or not grown to the text.
    A picture or other object in the line that is too wide for every stretch beside an object goes below it; no document
    says what Word and 한글 do there, but text can break and an object can't.
  - Word's floating tables have the text beside them in table cells, headers, footers and text boxes too (`TableLayout.Stack`),
    placed from the top of the paragraph after them. Assumed: two that would overlap go one below the other, a table in
    the flow goes below them, and the cell or header grows to hold them. The text still goes under one placed against the
    margins or the paper inside a cell or text box, and around none that a header places down the page.
  - Not yet: pictures' effects (shadow, glow, soft edge, reflection), and text beside pictures and shapes in table cells,
    headers and text boxes.
  - Word's automatic paragraph spacing (`w:beforeAutospacing`, `w:afterAutospacing`) is 14 pt, or 5 and 10 with the
    compatibility setting. Whether Word leaves it out at the edges of a cell or in lists is in neither ECMA-376 nor
    [MS-OI29500] (17.3.1.33) nor [MS-DOC], so it isn't.
- **Equations** (`MathLayout.cs`, `Hwp/Hwpx/EquationParser.cs`, built-in engines board item *Layout engine: equations*):
  - 한글's equation script is read into the equation tree Word math is read into, the way 한글 reads it: command words
    split off the start of a run of letters ("rmA" → rm A, "cupB" → cup B, "itn" → it n), the letters left one
    variable; over and atop between neighbours, sqrt and root … of, LEFT … RIGHT (a missing side empty), matrices,
    cases and piles, sums and integrals with _ ^ or from to, lim, accents, rm / it / bold to the end of their group,
    symbol words and "<=" "!=" "->". Nothing written is lost: what can't be read stays text.
  - Layout with the document's fonts (한글's equation fonts HancomEQN and HYhwpEQ when installed, else Times New Roman
    or another serif, with fallback): italic variables, upright numbers, functions and symbols; relations and binary
    operators spaced unless a sign; scripts at 0.7 raised or lowered; fractions and big operators on the math axis;
    drawn radicals, brackets as tall as their content, accents.
  - On the line, an equation takes the box 한글 laid it out in (hp:sz) with its baseline (baseLine), at its own size
    (baseUnit) and colour, drawn narrowed to the box where Filee's comes out wider (한글 sets equations tighter than the
    fonts' advances); Word's equations take their own box.
  - Word's and TeX's inline equations break across lines of text at their top-level binary and relation operators,
    following the document's `m:brkBin` (before, after, repeat) and `m:brkBinSub`; a line ending inside one leaves out
    the room before the next operator, as at a space.
  - Measured against 한글's PDFs: two two-column exam papers from Filee's issue files (488 and 249 equations): the
    problems' text and equations on 한글's lines and in 한글's columns, the second paper on 한글's 9 pages, its first
    page as 한글's (the first paper takes 11 pages to 한글's 10); hwplib's 수식 and hwpxlib's SimpleEquation samples
    drawn as 한글 draws them. Filee's equations come out a median 9% wider than 한글's boxes, so they are narrowed.
  - Not yet: 한글's own character widths for equations, equation captions, colour and font changes inside an equation.
- **CJK typography** (built-in engines board item *Layout engine: CJK typography*):
  - No overlapping glyphs in Chinese, Japanese and Korean paragraphs with curly and corner quotes, brackets, book title
    marks and Latin in between: glyphs take the advances HarfBuzz gives with the font that draws them, and with Word's
    `w:hint="eastAsia"` ambiguous characters (curly quotes, dashes, ellipsis) take the East Asian font (`FontSlots`).
    The render matrix's Chinese, Japanese and Korean paragraphs hold such text; #237's document is drawn
    without overlaps.
  - Line breaking in 한글's 어절 setting keeps Chinese and Japanese runs together like Hangul words, as 한글 does: the
    matrix's Chinese and Korean paragraphs break on 한글's lines and baselines (from 한글's own PDFs; the Japanese one
    as well, its PDF writing Kangxi radicals for some characters).
  - Word's tab stops (measured from the margin) become 한글's (from the paragraph's indent) and back: the indented
    entries of #280's table of contents keep their page numbers on their line at the right margin instead of wrapping
    them onto a line of their own.
  - Word's punctuation compression (`ParagraphLayout.Punctuation.cs`; `w:characterSpacingControl`, #2176, #2452): two
    full-width marks in a row are set close (not with `w:doNotUseEastAsianBreakRules`), and a line closes up the blank
    halves of its punctuation, then its auto-spacing, for one more character when that changes it less than leaving the
    character out. From compatibility mode 15 on justified lines shrink their spaces a little too. The rules are
    measured on the PDFs WPS made of the reporters' documents (#280, #1823, #2452): every line of the four long
    documents without MathType objects but one breaks where WPS breaks it. Without the setting nothing is compressed. The value is kept in DOCX, and read from DOC. Japanese kana keep their width.
  - Word's document grid (`ParagraphLayout.WordLines.cs`): a line is the multiple of the grid's pitch, or the whole grid
    lines its text or picture needs (less than single spacing: that share of them, at least one; #1313), with the content in the middle; a paragraph's space before stays at the top of a page
    that a section or a page break starts; a table's horizontal borders take room in its rows. With these #280's two
    test documents, #2176 and #2452 have WPS's (or Word's) page counts, their lines within 0.5 pt.
  - Next to the text (`ParagraphLayout.AlignObjects`): `w:position` of a picture or an embedded object, and
    `w:textAlignment`; a Word equation that starts or ends with a letter or digit gets auto-spacing at that side.
    Embedded equations (MathType, `Equation.3`, WPS's `Equation.KSEE3`) are drawn from their EMF or WMF, as Word draws
    them, and no longer send a document to another engine.
  - Blanks to fill in: underlined spaces at a line's end (`w:ulTrailSpace`), underlined tabs, spaces alone in an
    equation. WPS's own documents have spaces half an em wide where they say `w:balanceSingleByteDoubleByteWidth`.
  - Not yet: 한글's 문장 부호 압축, and Word's choice of the East Asian font for ambiguous characters by the run's language
    without a hint. How Word itself (not WPS) picks the lines it closes up isn't measured.
- **Bidirectional text and complex scripts** (built-in engines board item *Layout engine: bidirectional text and
  complex-script line breaking*):
  - The Unicode Bidirectional Algorithm in full (`BidiAlgorithm.cs`, UAX #9 of Unicode 16): the paragraph's direction
    from its first strong character outside isolates, explicit embeddings, overrides and isolates, isolating run
    sequences, weak types (numbers with their separators and terminators, Arabic numbers after Arabic letters), paired
    brackets (`BidiBrackets.txt`, generated with the other tables), neutrals and the reset of tabs and trailing spaces
    to the paragraph's level. It passes every case of Unicode's `BidiTest.txt` (770,241) and `BidiCharacterTest.txt`
    (91,707); the files aren't kept in the repository, `BidiAlgorithmTests` holds the common cases. Lines reorder their
    parts by level; HarfBuzz mirrors brackets in right-to-left runs, and a right-to-left paragraph aligns and indents
    from the right.
  - Thai, Lao, Khmer and Myanmar put no spaces between words, so their lines break between dictionary words
    (`WordDictionary.cs`): ICU's word lists (Unicode License v3), written by `build/generate-word-dictionaries.ps1`
    as sorted, prefix-shared, Brotli-compressed lists (about 500 KB for the four) and loaded the first time a script
    is broken. A run splits into words with as few characters outside a word as possible, then as few words, then as
    few one-character words; characters no word covers stay together. This is how Word breaks them; 한글 has no
    dictionary, and Filee breaks as 한글 does where the document says how (어절: a run without spaces is one word;
    글자: between any two characters), matching 한글's lines for Thai in both.
  - Shaping: Arabic joining, Indic conjuncts and reordered vowel signs, Thai, Lao, Khmer and Myanmar marks come from
    HarfBuzz; the tests check that Arabic, Devanagari and Thai paragraphs are drawn without dotted circles or missing
    glyphs. The render matrix has Lao, Khmer, Myanmar and a right-to-left paragraph with Latin, numbers and brackets:
    text read back in order and no overlapping glyphs. 한글 itself lays such a Hebrew line out against UAX #9 (its words
    come out in reverse order), so Filee follows the standard there.
  - Not yet: Word's and 한글's character spacing for Arabic (kashida
    justification).

The PDF writer's subsets now keep only the characters the text has in their cmap: CJK fonts map 文 and the Kangxi
radical ⽂ to one glyph, and the PDF's ToUnicode took the lower code point, so Japanese and Chinese text copied out as
radicals.

Tests: `LineBreakerTests`, `ParagraphLayoutTests` (with the pinned Noto fonts of `build/fetch-fonts.ps1`), and the
render quality harness, where the renderer is `DocumentRenderers.Candidate`. Against 한글 itself, `HangulLineBreakTests` compares the line starts 한글 stored in
its HWPX files (`hp:linesegarray`) with Filee's, for the plain-text paragraphs of a private corpus
(`FILEE_RENDER_CORPUS`): on the HWPX files attached to Filee's issues, 150 of 152 paragraphs break where 한글 broke
them. Of the other two, one uses a font that isn't installed, and the other is a run of 75 hyphens wider than the
line, which 한글 keeps on one line.

## Filee renderer: slides

Filee's own slide renderer (the built-in engines board, item *Built-in slide renderer (PPTX → PDF / PNG)*), in
`src/Filee.Engines/Slides`: a deck read into a slide model and drawn with the layout engine's text services onto the
page record PDF and pictures are written from, without LibreOffice. It is part of the Filee renderer: PPTX, PPTM, POTX, POTM and PPSX → PDF, PNG and JPG take it, and PPT
([PPT reader](#ppt-reader)) and ODP, OTP, FODP ([ODP / ODG reader](#odp--odg-reader)) with them
(`FileeRendererConverter`, edges `Checked`, formats in `Slides/SlideFormats.cs`). `PptxReader` (Hwp/Hwpx/Pptx) stays the reader the document writers
use: it turns a deck into flowing pages of text boxes, which is right for DOCX or HWPX output but not for a picture of
a slide.

- **Cost 0**, so it wins wherever the engines stand in the priority list. A deck with what it doesn't draw goes to
  LibreOffice when that is installed ([the check before converting](#the-filee-renderer-engine)).
- **Slide model** (`SlideModel.cs`): the deck's size and slides; each slide's background and elements in drawing order
  (the master's and layout's own shapes first). Elements have a box in their parent's coordinates, a rotation and
  mirroring: shapes (outlines with a fill, a line and a text frame; a picture is a shape filled with its picture),
  groups (a child space mapped onto their box) and tables (columns, rows, cells with spans, fills, borders and text).
  Fills are solid, gradient (linear, circle, rectangle), picture (crop, fill rectangle, tiles, recolouring) or
  pattern; lines have width, dash, cap, join, compound lines and arrowheads; colours are final (alpha included).
- **Other formats fill the same model.** Geometry is resolved to outlines in the element's own box, so each format
  brings its own geometry language to the same place: DrawingML presets and custom geometry today
  (`ShapeGeometry`), ODF's `draw:enhanced-geometry` (the same kind of guide formulas and path commands, translated
  into a `GeometryDefinition`), Visio's Geometry sections (MoveTo / LineTo / ArcTo / NURBS rows in shape units), PPT's
  escher shapes (preset numbers map to the same presets, their vertices to custom geometry). Text is the document
  model's paragraphs (`HParagraph`), which the ODT and DOCX readers already make, with bullets and numbers resolved
  into the text by the reader. Masters, layouts, themes and placeholders are inherited by the reader, so ODP master
  pages and Visio masters resolve the same way before the renderer sees an element.
- **PPTX reader** (`PptxSlideReader*.cs`): slides in order, hidden ones left out (as PowerPoint's PDF export); each
  slide's layout, master and theme; backgrounds (slide → layout → master, `bgPr` fills and `bgRef` theme styles);
  `showMasterSp`; placeholders inheriting position, geometry, fill, line, body properties and list styles from the
  layout's and master's placeholders (by index, else by type); text properties along PowerPoint's chain (run →
  paragraph → shape list style → layout placeholder → master placeholder → shape style font and colour → master
  title / body / other style → presentation default); theme colours under the colour map and its overrides, with
  every colour transform (`DrawingColors`: lumMod/lumOff, sat, hue, tint and shade in linear RGB, alpha, ...); theme
  fonts (`+mj-lt`, `+mn-ea`, script fonts by the run's language); theme style references (`fillRef`, `lnRef`,
  `fontRef`, `bgRef`); tables with `tableStyles.xml` styles (PowerPoint's default *Medium Style 2 – Accent 1* is built
  in, as files often name it without writing it out); SmartArt through the drawing PowerPoint keeps with it (the data
  part's `dsp:dataModelExt`); charts from their chart part ([Charts](#charts)); OLE objects and other charts through
  their stored picture; `mc:AlternateContent` through its fallback.
- **Text frames:** insets, the geometry's text rectangle, anchoring (top, middle, bottom, centred across),
  wrapping on or off, columns, vertical frames (`vert`, `vert270`), the body's own rotation; "shrink text on overflow"
  with the font scale and line spacing reduction PowerPoint stored; line spacing as a multiple of the fonts' own line
  height (taken above the text, as PowerPoint does: less than single lets a line reach into the one before) or exact;
  space before (not before a frame's first paragraph) and after; no space between Chinese text and Latin letters or
  digits, justified lines spread between their Chinese characters and, with `hangingPunct`, commas, full stops and
  closing quotes and brackets hanging past the line's end (#2337: both slides break into WPS's lines); bullets in their own font, colour and size followed
  by a tab to the hanging indent, auto numbers per level; tab stops; right-to-left paragraphs; hyperlinks in the
  theme's hyperlink colour; slide number fields; Latin, East Asian and complex-script fonts per character
  (`HWordFonts`), symbol fonts as the Unicode characters they show. Text turns with its shape but isn't mirrored; a
  vertically flipped shape turns it upside down, as PowerPoint does.
- **Geometry** (`ShapeGeometry.cs`, `PresetShapes*.cs`): the guide formula language and path commands of ECMA-376
  (20.1.9), with arc angles turned into the ellipse's parameter (seen in the path's own space when it has a w / h).
  All 187 presets of ST_ShapeType are written from the standard's definitions in Filee's own compact notation
  (rectangles and rounded / snipped variants, ellipses, polygons, stars of 4 to 32 points, arrows, callouts with
  leaders and accent bars, brackets and braces, connectors, flowchart shapes, action buttons, ribbons, scrolls,
  curved and circular arrows, gears, clouds, sun, moon, math signs, waves, ...); families that repeat one rule
  (callouts, gears, circular arrows, action buttons) are generated, and turned twins (curved arrows, ribbon2,
  ellipseRibbon2, verticalScroll) are their shape mirrored or transposed. Damage stays contained: unknown names
  count as 0, a division by zero gives 0, values are clamped, guides and path commands are limited per shape and per
  deck.
- **Drawing** (`SlideRenderer.cs`, `SlidePaint.cs`): on `PageContent`, which now also draws glyph runs and layers
  through a matrix (`GlyphRun.Transform`, `PageContent.Add(layer, matrix)`), so turned shapes and vertical frames keep
  real text in the PDF. Paths filled (the lighter and darker parts of 3D-looking presets as a white or black veil),
  then stroked; double lines as the stroke's outline less its middle third; dashes shortened for round and square
  caps; arrowheads (triangle, stealth, diamond, oval, open arrow) at the first path's start and the last's end, a line
  stopping short under a pointed head. Pictures are decoded once per deck and keep their encoded data (a JPEG goes
  into the PDF as it is); EMF / WMF through the [metafile renderer](#emf--wmf-renderer). Text is laid out by
  `ParagraphLayouter` (shaping, font fallback, bidi, line breaking, tabs, alignment). Tables: rows as high as their
  text needs at least, the fill behind all cells (`tblPr`, or the style's `tblBg`), the cells' fills with their bevels
  (`cell3D`; a cell without a fill shows none), text, then borders.
- **Effects** (`SlideRenderer.Effects.cs`, `DistanceField.cs`, ECMA-376 Part 1, 20.1.8), of shapes, pictures, groups,
  tables, slide backgrounds and runs of text (an equation has those of its first run, over its bars and roots too), through an effect list, the theme's effect styles, or an `effectDag` that says no more than a list
  could: outer shadows (scaled, leaning, aligned, a second one), the 20 preset shadows, inner shadows, glow, soft edges,
  reflections, blur and fill overlays. A shape without a fill gives its effects to its text, and a reflection shows the
  shape's text too. The text of a filled shape stays sharp under the shape's soft edges and blur. What needs no pixels
  stays vector (hard shadows, reflections, overlays); a blurred part is a picture of its own area only, as fine as
  the blur needs, at most 6 million pixels, coarser once a deck's pictures came to 4 billion. Groups
  with effects inside each other are drawn with them three deep, from the outside in; the note names the rest. Letters that are
  blurred, softened or overlaid are a picture with the text over it, invisible, so it can be searched and copied. The
  standard gives the preset shadows names, not sizes: their scale and lean are Filee's own. A background's effects are
  drawn about the slide's own edge, so an outer shadow of it doesn't show; how PowerPoint draws them wasn't compared.
- **3D** (`SlideRenderer.ThreeD.cs`, `SlideCamera.cs`, 20.1.5): the shape's face turned by its camera (a preset, its own
  rotation, a field of view; parallel, oblique or in perspective) with fills, pictures, lines and text on it, all vector
  and the text still text; the extrusion's sides and back in its colour, the contour, the front edge's bevel in its 12
  profiles, the materials and the 27 light rigs with their direction and turn; letters as solids (`bodyPr`
  `sp3d`). The standard names cameras, lights, materials and bevels without defining them, so the angles, the light
  and shade and the profiles' curves are Filee's own, set so that a flat face square to the viewer keeps its colour. They
  were not compared with PowerPoint or LibreOffice. Clear and translucent powder are drawn as an opacity. Not drawn: the
  back edge's bevel, a camera's zoom, `flatTx`, a shape's height above the ground (`z`).
- **Letters as outlines** (`SlideRenderer.Letters.cs`): a run's outline (`a:ln`, with its dashes, caps and colour; nothing
  inside it with `a:noFill`), and its gradient, pattern, picture or see-through colour. A gradient or picture spans all
  the text of its frame that has it. PowerPoint's own span isn't documented and wasn't compared. Letters outlined over an
  opaque colour stay text with the outline over them; the others are outlines with the text over them, invisible, so it
  can be searched and copied. Double lines are drawn as one.
- **WordArt** (`TextWarps.cs`, `a:prstTxWarp`): the 40 text shapes of ECMA-376's `presetTextWarpDefinitions` with their adjust
  values, evaluated as preset shapes are. The text's outlines go between the shape's two edges (20.1.9.19), several
  lines sharing the height, or dealt out where the shape has more than one band; fills, lines, underlines, effects and
  letters as solids go along. `textArchUp`, `textArchDown`, `textCircle` and `textButton` have single lines, and the standard
  doesn't say how text uses them: the letters run along the line in their own size, smaller only when they don't fit.
  Bent text isn't wrapped or set in columns. All 40 were compared by eye with the pictures in the standard, none with
  PowerPoint.
- **Ink** (`InkReader.cs`, `InkOutlines.cs`; InkML 1.0, W3C 2011). PowerPoint keeps a picture of ink beside its strokes, and that
  picture is drawn. Where there is none the strokes are: traces with explicit values, first and second differences and
  wildcards, trace formats with the units and resolution of X, Y and pressure, contexts, groups and brushes with their
  inheritance; the brush's width, height, colour, transparency, round or flat tip, `fitToCurve`, `ignorePressure`, and
  `maskPen` (a highlighter), which is multiplied with what is under it. Two things no published document says, so they are
  assumptions: the box of the ink is that of its points, and pressure makes a stroke half to one and a half times its
  brush's width. Not read: canvas transforms, trace views, the pen's tilt and the other raster operations. Written to PPTX
  and ODP the strokes are shapes, a highlighter's half see-through, which the note names among the effects.
  ODF has no ink of its own; programs put pictures or lines there. Checked with InkML's own example and decks written in
  the tests, not with files of a pen computer.
- **TIFF and JPEG XR** (`SlidePictures.cs`): a TIFF's first page through ImageMagick, JPEG XR (PowerPoint's HD Photo parts)
  through Filee's own decoder (`JpegXr/`), both as sRGB, as PNG inside a PDF or SVG. The size is read from the header first; a
  deck's have at most 2^30 pixels together, those after that are left out. Written to PPTX and ODP a TIFF stays a TIFF, a JPEG XR
  becomes a PNG.
- **Pictures of slides:** the PDF options' page range and resolution (`RenderDpi`, lowered so one picture stays within
  200 million pixels), then the image options (`ImageEncoder.ApplyOptions`), one file per slide (`_p2`, ...).
- **The check** (`SlideCapabilities.cs`) looks at the shown slides and the layouts and masters they use, leaving out
  what a fallback replaces, and names: charts the chart drawer doesn't draw without a stored picture, SmartArt without its drawing, OLE objects and
  other embedded content without a picture, ink without a picture whose strokes can't all be read, an `effectDag` that says more than a list of effects, solids drawn as
  wire frames (`legacyWireframe`), names of text warps and preset shapes the standard doesn't have, and TIFF and JPEG XR
  pictures that can't be read.
- **Hostile input:** parts through `DocumentPackage` (part and package sizes, inflate ratio, XML depth and elements),
  `DocumentBudget` for paragraphs, objects and group nesting, pictures whose header claims more than
  `MaxPicturePixels` left out, slide sizes clamped to PowerPoint's range; text of more than 1,000 letters isn't bent, and
  after 2 million points of letter outlines a deck's text is drawn plain; an ink part has at most 500,000 points and
  50,000 strokes and a deck shows 2 million points of ink; a file that is no deck, or a damaged part, is
  `InvalidDataException`. `DocumentFuzzTests` fuzzes the reader, the check and the renderer together.
- **Font styles:** the slide work found that `FontStyle.Regular` (`new()` of a record struct with a defaulted
  primary constructor) had weight 0, so a family name with a style word ("Calibri Light", Office's heading font) never
  took its own weight. It is now 400.

Measured on the slide feature deck of the [render quality harness](RENDER-QUALITY.md#slides) (10 slides written in
code), against LibreOffice 26.2's PDF of the same deck on Windows 11: SSIM per slide at 100 dpi from 0.98 (shapes),
0.97 (SmartArt and chart), 0.96 (turned and vertical text), 0.92 (tables), 0.88 (pictures, lines), 0.86 (fills) to
0.62–0.63 for the text slides and 0.30 for the scripts slide, where text sits a point or two apart, LibreOffice
recomputes "shrink text on overflow" instead of using the stored scale and picks other Korean and Japanese fonts.
Every slide's text reads back, nothing is outside a slide, every font is embedded and subset; the deck takes about
6 s (most of it loading fonts), LibreOffice about 60 s with a fresh profile.

Effects and 3D are tested in `SlideEffectsTests` as pixels, model values, routes and hostile values; their look was
judged by eye on decks written in code, as neither PowerPoint nor LibreOffice was at hand.

`SlideWordArtTests` does the same for WordArt and outlined and filled letters.

Not yet: tiled pictures at their own resolution (taken as 96 dpi); a gradient
that doesn't turn with its shape; 3D and other charts the chart drawer doesn't draw; notes pages and handouts.

## Charts

`Charts/` reads a DrawingML chart part (`c:chartSpace`, ECMA-376 Part 1 §21.2) and draws it with Skia, text as glyph
runs, for the sheet printer (`XlsxDrawing`, XLSX and XLSB, chart sheets too), the document renderer (Word `c:chart`
through `DocxReader` and `FloatingObjects`, HWPX `hp:chart` through `HwpxReader`) and the slide renderer
(`PptxSlideReader`, `SlideRenderer`). OpenDocument charts go through the same model (`OdfChartReader`), and Excel
chart templates are drawn on their own (`ChartTemplate`).

- **Read** (`ChartReader`): bar and column (clustered, stacked, 100 %, horizontal), line (markers, smooth, stacked),
  area, pie (first slice angle, pulled-out slices), doughnut and scatter plots, several in one plot area against
  their own axes; values and categories from the part's caches (`c:numCache`, `c:strCache`, `c:multiLvlStrCache`,
  literals), so no formula is evaluated; in XLSX and XLSB files, references without a cache (other programs than Excel often
  write none) take the workbook's cells, hidden rows and columns as `c:plotVisOnly` says (`ChartReader.Cells.cs`,
  `XlsxDrawing.FillCharts`); title (rich text, a cell's text, or the lone series' name Office shows),
  axis titles, category / date / value axes (scaling, logarithmic base, orientation, number format, gridlines, tick
  marks, label position, crossing, label skip and turn), legend (position, deleted entries), data labels (value,
  category, series, percent, position), fills and outlines of the chart area, plot area, series and points (solid,
  first colour of a gradient or pattern, none), the theme's accents in Office's order (then darker and lighter
  variations), manual layouts of plot area, title and legend.
- **Drawn** (`ChartDrawer`): Office's automatic layout (title on top, legend on its side, axes' labels and titles
  around the plot); value axes scale as Excel's (zero kept unless the values sit far from it, 1-2-5 units for the
  axis' length, a little room above the top value); category labels level, wrapped at spaces, turned 45° or thinned
  out. Writers that take pictures get a PNG of the chart (`ChartPicture`): the Word chart's picture in HWPX, ODT,
  EPUB, ...; the slide's picture in ODP and in a deck's text.
- **Named instead** (the left-out notice says "charts"; the checks send the file to LibreOffice where it is
  installed): 3D, radar, bubble, stock, surface and bar-of-pie charts and new chart types (`chartex`); a fallback
  picture, when the file stores one, is drawn for those on slides (and an HWPX chart's OLE object in its place).
- **Hostile input:** the part comes through the package's XML limits; more than 1,024 series or 1,048,576 points per
  chart (a cache's `ptCount` or highest index counts, not only the points it holds) is refused with
  `error.document_too_complex`, as is a document whose charts draw more than ten times that (`ChartBudget`, a chart
  placed many times counting each time); texts are cut at 1,024 characters, values clamped to ±1e100, data labels
  (4,096), markers (100,000), measured category labels (2,000) and ticks per axis (1,000) capped. `ChartTests` builds
  the charts in code; `ChartFuzzTests` mutates chart parts alone, in a printed workbook (a chart sheet too) and in a
  chart template.
- **Chart templates** (`.crtx`, `ChartTemplate`, #1354): the package's chart part (its chart template relationship,
  else the content types, else `chart/chart.xml`) with its theme override's colours and fonts. Series without cached
  values get Office's sample values (4.3, 2.5, 3.5, 4.5 / 2.4, 4.4, 1.8, 2.8 / 2, 2, 3, 5; a pie 8.2, 3.2, 1.4, 1.2)
  and "Category 1–4" / "Series N", and a plot without series gets three sample series (one for a pie or doughnut), as
  Excel's template preview shows a template. 3D bar, line, area and pie plots are drawn flat. Drawn by the
  [drawing engine](#drawings-visio-odg) on a 5 × 3 in page to PDF, SVG and PNG. Radar, bubble, stock, surface,
  bar-of-pie and `chartex` templates are refused with `error.chart_template_unsupported`. Read within
  `DocumentLimits` and the chart limits, charged to a `ChartBudget`. Tests: `ChartTemplateTests`, `CrtxSettingsTests`
  (settings v159: existing vector donuts learn `.crtx`).
- **OpenDocument charts** (`OdfChartReader`): an embedded object whose content is `office:chart`, its values from
  the chart's own table (`table:table` inside `chart:chart`; a range into a Calc sheet falls back to the series'
  column, or row, of that table). Bar (stacked, percent, horizontal), line (symbols, curves), area, pie (`circle`),
  doughnut (`ring`) and scatter (`chart:domain`) plots, a series' own class and its secondary Y axis; title and
  subtitle, axis titles, axes (visible, labels, logarithmic, minimum, maximum, interval, reversed, tick marks, label
  angle, gridlines), legend position, data labels, number formats of axes, labels and equations (`style:data-style-name`,
  as Excel codes), trendlines, error bars, fills (gradients with LibreOffice's extra colours, hatches, opacity) and strokes
  of chart area, wall, series and points (with pie offsets) and text properties; series without a fill take LibreOffice's default palette. Radar, bubble (sizes
  from the values, Y and X from `chart:domain`), stock (range lines, open / close ticks or candlesticks), surface
  (bands from the first series' data points) and Gantt charts (start and end pairs as floating bars), and 3D charts
  seen from the plot area's `dr3d:transform`, are drawn too. Used by the ODT reader (a picture that carries the chart; a chart it
  doesn't draw keeps its replacement picture and is counted as `charts_pictured`, or as `charts` without one), the
  ODP / ODG reader and the ODS reader (sheet printer). Bounded like `ChartReader` (series, points), plus the chart
  table's cells (4 × 1,048,576, repeats counted before they expand) and style chains. Tests: `OdfChartTests`
  (with a fuzz target), seeds in `OdtFuzzTests` and `DocumentFuzzTests` (ODS printing).
- **Written as ODF charts** (`OdfChartWriter`, for the [ODP writer](#odp-writer)): bar, line, area, pie, doughnut, scatter,
  radar and bubble plots and their combinations with their values in the chart's own table, title, axes, gridlines,
  legend, data labels, number formats as data styles, trendlines with their equation, error bars (custom lengths in
  columns of the table), the 3D view as the plot area's `dr3d:transform`, gradients and hatches as named styles of the
  object's `styles.xml`. ODF can't say everything: Excel's standard deviation bars stand around the series' mean, ODF's
  around each point, and its statistics are written as constant lengths; bars without end caps get them; the
  3D view's depth and height, a moved equation, a trendline's entry in the legend, labels of single points and gradients whose
  colours differ in opacity (one opacity for all) lose that. The picture beside the object shows the chart as drawn.
  Checked by reading the charts back (`OdfChartTests`, `OdpEffectsTests`), not in LibreOffice.
- **Excel 97–2003 charts** (`BiffChartReader`): an XLS chart sheet's substream, or an embedded chart's after its OBJ
  record (placed by the MSODRAWING client anchor), read from its records ([MS-XLS] 2.1.7.20.1: chart groups, series
  and their cached values, formats, labels, trendlines, error bars, axes, 3D view, legend, frames) into the DrawingML
  chart part that says the same, which `ChartReader` reads; automatic colours are the workbook palette's chart fills
  and lines. At most 256,000 points a chart (Excel 2003's limit), refused beyond. Tests: `XlsChartTests`, fuzz
  targets in `ChartFuzzTests`.
- **한글 charts in HWP and HWPX** are OLE objects; the DrawingML part 한글 2018 and later keeps in them
  (`OOXMLChartContents`) is drawn, an older chart (its own `Contents` only) is drawn from its picture and counted as
  `charts_pictured`.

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
  rectangles / rounded rectangles / ellipses / lines / free-form paths (`a:custGeom`, each contour from its own
  `a:moveTo`) as Word 2010 shapes (wps) with solid or gradient fills and outlines, hyperlinks (web and to bookmarks), bookmarks, footnotes and endnotes.

Parts, relationships and content types are written per part (pictures and links in headers and notes are related
from their own part), children in schema order. The tests validate every file with the Open XML SDK schema
validator, read it back with DocxReader (DOCX → model → DOCX → model keeps the layout) and convert it with
LibreOffice as an independent reader, see `tests/Filee.Engines.Tests/DocxWriterTests.cs`.

Its edges cost 8, less than Pandoc's and LibreOffice's direct conversions, so Markdown → DOCX, PDF → DOCX, ... use
it. DOCX → DOCX is no edge; the Word variants are the Office Open XML engine's job.

## ODT reader and writer

OpenDocument text (LibreOffice Writer's format) is read and written in-process, written by hand from the ODF 1.3
specification, so ODT → DOCX / HWPX / PDF / Markdown / HTML and anything → ODT need neither Pandoc nor LibreOffice.

`Hwp/Hwpx/Odt/OdtReader*.cs` reads `content.xml`, `styles.xml` and `meta.xml` into the document model:

- styles: the default styles, named styles (`office:styles`) and automatic styles, followed through
  `style:parent-style-name` (loops and chains longer than 20 end there). Automatic style names are looked up in the
  part being read: content.xml's for the body, styles.xml's for headers and footers (both may have a "P1");
- pages: each master page becomes a section with its page layout (paper, orientation, margins, columns with their
  separator) and its headers and footers (`style:header` / `style:header-left` as odd / even pages, an empty
  `style:header-first` hides the first page's). ODF's top margin reaches the header and the header's minimum height
  and spacing come before the body, which is the model's Top / Header. A paragraph or table whose style names another
  master page starts a new section, the same one a page break; `style:page-number` restarts the numbering;
- paragraphs: alignment (start / end in right-to-left text), indents, spacing, line height (ODF's proportional line
  height is a share of single lines, about 130 % of the font size as the DOCX reader takes Word's), fixed and
  at-least heights, keep with next / together, widows and orphans, tab stops with leaders, page and column breaks;
- text: fonts (through `style:font-face`), sizes (also in percent of the parent's), bold, italic, underline, strike,
  colour, background, super/subscript, letter spacing; white space as ODF collapses it (`text:s`, `text:tab`,
  `text:line-break`); spans, links (`text:a`, with their character style), bookmarks, page number and page count
  fields; ruby (`text:ruby`); other fields and `text:meta` keep the text they show. Comments, tracked deletions and hidden text are
  left out;
- headings (`text:h`, outline levels 1–9), lists: number formats (1, a, A, i, I and LibreOffice's 가, ㄱ, ①, 一),
  prefixes, suffixes and the levels a number shows (`text:display-levels`), bullets, start values, nesting, items
  with more than one paragraph and list headers, lists continued after other text (`text:continue-list`,
  `text:continue-numbering`), the list style of a list's paragraphs, the list level's indent (unless the paragraph
  has its own);
- tables: column widths (absolute or relative), spans by covered cells, header rows, row heights and rows kept
  together, cell fills, borders, padding and vertical alignment, tables in cells; text sections with columns
  (`text:section`) change the columns for their content; indexes (tables of contents) keep their text;
- frames: pictures (from `Pictures/` or inline base64, never a file outside the package; SVG / WMF / EMF too) and
  text boxes, as characters or floating with position, relation, wrap, outer margins, border and padding; rectangles,
  rounded rectangles, ellipses (also LibreOffice's custom shapes of those kinds), lines, polygons, polylines and paths
  of any number of contours (by `svg:fill-rule`, even-odd without one, as LibreOffice fills), with fill and stroke;
  shapes with text become text boxes, paths and polygons in their outline; formulas (embedded Math objects) become their StarMath text;
- footnotes and endnotes with their numbering (`text:notes-configuration`);
- default tab stops as LibreOffice sets them: every `style:tab-stop-distance` of the default paragraph style, else
  LibreOffice's 1.25 cm, counted from the paragraph's indent unless `settings.xml` has `TabsRelativeToIndent` false
  (documents that came from Word); the layout engine then puts a tab after the text at the next of them.

The package is read within DocumentLimits (see **Limits** under *HWPX reader*): `DocumentPackage` counts every part, SafeXml
reads the XML, `DocumentBudget` counts paragraphs, objects and nesting (tables, notes, frames, groups and lists);
repeated columns, rows and cells are cut to the table limits and counted. A password-protected package (one whose
manifest has `manifest:encryption-data`) is refused with a message saying how to remove the password; a package
with another OpenDocument mimetype (a spreadsheet) is no text document.

`Hwp/Hwpx/Odt/OdtWriter*.cs` writes the model back (the package as the ODS writer does: `mimetype` first and stored,
the manifest listing every part): one master page and page layout per section with its headers and footers, named
styles for headings (`Heading 1`..`Heading 9` with outline levels), footnotes, endnotes, headers and footers, one
automatic style per distinct paragraph, text, table, row, cell and frame format, list styles in styles.xml (a list
that goes on after other content continues the first one), tables with covered cells, frames and shapes. Lengths are
written in points with two decimals, exactly one HWPUNIT in 1/100, so an ODT read and written again reads back to
the same model (`tests/Filee.Engines.Tests/OdtTests.cs` builds such an ODT in code and checks ODT → model → ODT →
model, the hostile inputs and, when LibreOffice is installed, LibreOffice reading the written file).

`OdtWriterConverter` (engine `odt-writer`) offers every built-in reader's format → ODT at cost 8, like the DOCX writer,
so it wins over Pandoc and LibreOffice. ODT → PDF goes through the Filee renderer.

Not yet: numbering restarts in the middle of a list (only an item's start value on the first item counts), outline numbering
of headings (`text:outline-style`), different first-page headers with content, gradients (a gradient fills with its
start colour), rotated or cropped pictures, charts and other OLE objects, drop caps, change tracking, fields other
than page number / count (their text is kept).

Templates (`.ott`) and flat files (`.fodt`) are read by the same reader and written from its ODT, see
[OpenDocument templates and flat files](#opendocument-templates-and-flat-files).

## RTF writer

`Hwp/Hwpx/RtfWriter*.cs` writes Rich Text Format from the document model, by hand from the RTF 1.9 specification, so
anything Filee reads becomes an RTF file without LibreOffice or Pandoc. `RtfWriterConverter` (engine `rtf-writer`)
offers every built-in reader's format → RTF at cost 8 (PDF at 14), like the DOCX and ODT writers, so it wins over
Pandoc (Markdown and the markup languages → RTF) and LibreOffice (Word, ODT, HWP → RTF).

- **The file:** `{\rtf1\ansi\ansicpg1252\deff0\uc1` with the font table (each font with its `\fcharset` and, where
  one is known, its other name in `{\*\falt …}`: the document's own (DOCX `w:altName`), the Korean or English name
  of a Korean font, a font of the same widths), the colour table, Normal and `heading 1`..`heading 9` with outline
  levels, `\listtable` / `\listoverridetable`, `\info` (title, authors), the first section's page, `\deftab` (the
  model's default tab interval, else 한글's 40 pt) and note numbering. The body is written first into a temporary
  file beside the output (the tables fill as it is written), then the header and the body go into the output through
  a temporary file of their own.
- **Text:** ASCII only. Other characters are `\uN` (negative past 32767, surrogate pairs as two) followed by the
  same character in the code page of its font's `\fcharset`, with `\ucN` saying how many bytes that is (two for
  Korean in CP949), or `?` where the code page has none. Text is split where its script changes: Hangul, kana and
  Chinese characters in the East Asian font with an East Asian `\fcharset` (which Word and Filee's reader take as
  the East Asian font), Greek, Cyrillic, Hebrew, Arabic and Thai in the Latin font with their own `\fcharset`;
  spaces and punctuation stay with the text around them. Arabic and Hebrew pieces are `\rtlch`.
- **Paragraphs** repeat their style's formatting after `\pard\plain` (RTF paragraphs carry it themselves), then
  alignment, indents (`\lin` / `\rin` too, for right-to-left paragraphs), spacing, line spacing (as the DOCX writer
  converts it), keeps, widow control, page breaks, tab stops (measured from the margin), borders and shading, and the
  list (`\ls`, `\ilvl`; continuation paragraphs indented to the item's text). Runs are groups with only the
  control words that differ from the paragraph mark's formatting.
- **Links, fields, notes:** HYPERLINK fields (`\l` for a bookmark), bookmarks, PAGE / NUMPAGES fields with a result,
  footnotes and endnotes (`\footnote`, `\ftnalt`) after their reference mark; a note outside the body text and
  its tables (in a header, note or text box) stays in place in brackets, as in the DOCX writer. Equations are their
  text (TeX source or linear form).
- **Tables:** `\trowd` with the row's padding, indent, alignment, height, header and keep, a cell definition per
  grid column (`\clmgf` / `\clmrg` across columns, `\clvmgf` / `\clvmrg` down rows, vertical alignment, borders,
  shading, padding, width, `\cellx` at its right edge), the cells' paragraphs (`\intbl`, each cell ending with
  `\cell`) and `\row`. Tables in cells are nested tables (`\itapN`, `\nestcell`, `\nesttableprops` with
  `\nestrow`). Column widths come from the model as in the DOCX writer, and the cell grid goes through
  `HwpxWriter.PlaceCells` with its limits. A Word autofit table (`HTableSizing` not fixed) is `\trautofit1` with
  its preferred width (`\trftsWidth`) and each cell's own (`\clftsWidth`, auto where it has none), so readers size it
  by its content again.
- **Pictures:** `\pict` groups, PNG and JPEG as they are (`\pngblip`, `\jpegblip`), EMF as `\emfblip`, WMF as
  `\wmetafile8` (without the placeable header), any other picture converted to PNG; sized by `\picwgoal` /
  `\pichgoal` (a cropped picture's whole size, with `\piccrop*` cutting it to what shows), turned or mirrored by a
  `\*\picprop`. A floating picture is a drawing object (`\shp`, shape type 75) placed by its anchor (`posrelh` /
  `posrelv`, `posh` / `posv`, wrap, distance from the text, rotation) with the picture in its pib property, as
  Word writes it; it has no `\shprslt` copy. **Text boxes and shapes** are Word drawing objects (`\shp` with their
  placement, wrap, fill and outline), a free-form one with a move, its pieces and a close for each contour
  (`pSegmentInfo`), which the reader takes back; a text box's paragraphs are in `\shptxt`, and its text in `\shprslt` too,
  for programs (Filee's reader among them) that don't draw shapes.
- **Sections:** `\sectd` with the paper, margins (the model's Top / Header become `\margtsxn` and `\headery`),
  gutter, orientation, columns (own widths, separator, right to left), page number restarts, headers and footers
  (`\header`, or `\headerr` / `\headerl` with facing pages; `\titlepg` with `\headerf` for a first page that
  hides or has its own); columns that change in a section start a section without a page break (`\sbknone`).
- **Limits:** the model is opened up past 32 levels of nesting (`Nesting.Limit`); a file that would pass
  `DocumentLimits.MaxPackageBytes` (what the RTF reader takes) and tables past the cell limit are refused
  (`error.document_too_large`), font, colour or list tables past `MaxObjects` too (`error.document_too_complex`), and
  leave no file; pictures past
  `MaxPartBytes` or claiming more than `MaxPicturePixels` are left out before anything decodes them; cancelling stops
  the write and removes its temporary files.
- Tests: `RtfWriterTests` builds models in code, writes them and reads them back with the RTF reader into the same
  model (`HDocumentAssert.Similar`), checks the file is valid RTF (one balanced `{\rtf1` group, ASCII only), the
  Unicode fallbacks, the fonts and their other names, the routes, and the refusals.

Not yet: first-page headers' own content when the model has none (`\headerf` repeats the others), paragraph and
character styles other than Normal and the headings, floating tables (`\tpos*`), comments and tracked changes (the
document model has no character style names, comments or revisions: the DOCX reader applies styles to the runs,
drops comments and shows the document with its changes accepted).
Checked by reading the files back with Filee's RTF reader, not with Word or LibreOffice.

## DOC reader

Word 97–2003 documents (`.doc`, templates `.dot`, and WPS Office's `.wps`, which WPS Writer saves in the same format)
are read in-process, written from Microsoft's published [MS-DOC] and [MS-ODRAW] specifications, so DOC → DOCX / PDF /
HWPX / ODT / PPTX / TXT / Markdown needs neither Word nor LibreOffice. Like the [HWP reader](#hwp-reader), it doesn't map the
format onto the document model itself: `Hwp/Hwpx/Doc/DocToDocx*.cs` writes the binary document out as the DOCX package
Word would save for it, and `DocxReader` reads that, so both Word formats share every mapping (styles and their
inheritance, numbering, fields, notes, sections, tables, drawings). LibreOffice stays the fallback.

- `Documents/CompoundFile.cs`: the compound file reader the HWP reader uses (moved there from `Hwp/Binary`, shared);
  `Documents/PropertySet.cs` reads the title from the summary information of both.
- `DocFile.cs`: the FIB (FibBase, FibRgLw97 with the lengths of the main text, notes, headers, comments, endnotes and
  text boxes in the CP space, FibRgFcLcb97 with where each structure is), the table stream it names (`0Table` /
  `1Table`), the Data stream, the piece table (CLX: Prc property lists and the PlcPcd; 8-bit pieces map 0x80–0x9F as
  Windows-1252, as [MS-DOC] says, Prm1 property lists apply to their piece) and every CHPX and PAPX FKP. Every offset
  and length is checked against its stream; damage is `InvalidDataException`.
- `DocToDocx.cs`: the stories (main text, headers and footers, footnotes, endnotes, text boxes) as paragraphs, cut at
  paragraph, cell and row marks and at section marks; runs split at CHPX and piece boundaries and bookmark starts;
  characters: tabs, line, page and column breaks, field begin / separator / end (as `w:fldChar`, the instruction as
  `w:instrText`, so HYPERLINK, PAGE, NUMPAGES and tables of contents work as in DOCX), non-breaking hyphens, symbols
  (sprmCSymbol), note references (PlcffndRef / PlcfendRef, the note text from PlcffndTxt / PlcfendTxt), inline
  pictures and floating objects. Deleted revisions are left out, hidden text is hidden. Sections (PlcfSed, SEPX): page
  size and orientation, margins, header and footer distances, gutter, columns (with widths when not even, and the
  separator), section start, different first page, page number restarts, document grid, vertical text. Headers and
  footers (PlcfHdd, six stories per section; an empty story is the previous section's, as Word does it), different odd
  and even pages from the DOP. Bookmarks (SttbfBkmk, PlcfBkf).
- `DocToDocx.Properties.cs`: paragraph sprms (alignment, indents in twips and in characters, spacing with automatic
  spacing, line rules, keep with next / together, page break before, widow control, tab stops added and cleared,
  borders, shading, outline level, right-to-left, East Asian line breaking, the list) and character sprms (fonts for
  the four scripts, size, bold, italic, underline kinds, strike, double strike, caps, small caps, hidden, colour as ico
  or COLORREF, highlight, shading, letter spacing, scale, position, super/subscript, character style). Toggle
  properties relative to the style (0x80, 0x81) are resolved against the paragraph and character styles.
- `DocToDocx.Styles.cs`: fonts (SttbfFfn), the stylesheet (STSH: STSHI with the standard fonts; each STD's kind, base
  style, name, or the built-in name for its sti, and its UPX property exceptions, a table style's TAPX too) and lists
  (PlfLst: LSTF and their LVLs with number format, number text, start, alignment, follower, PAPX and CHPX; PlfLfo: the
  list instances paragraphs name with sprmPIlfo, with their start overrides and formatted levels).
- `DocToDocx.Tables.cs`: tables from the paragraphs inside them (sprmPFInTable, sprmPItap for nested tables, cell and
  row ends with their TTP): the row's TAP from its row end (sprmTDefTable cell boundaries and TC80s with merges,
  vertical alignment, text flow and borders; table borders, shading in Shd80 and Shd arrays, sprmTSetBrc,
  sprmTVertMerge / TVertAlign, cell padding, row height, header rows, rows kept together, alignment, the table style);
  the grid is every cell boundary of every row, as Word builds it.
- `DocToDocx.Objects.cs`: inline pictures (character 1: the PICF in the Data stream with its goal size, scale and crop,
  then the OfficeArt shape and the FBSE with the BLIP; older pictures hold a metafile there), an OLE object's picture
  as `w:object` (so the Filee renderer's check sees the OLE object, as in DOCX), floating pictures, rectangles,
  ellipses, lines and text boxes (character 8: the SPA in PlcSpaMom / PlcSpaHdr with the shape id, rectangle, what
  the position is relative to and the wrapping; the shape in the OfficeArt drawing at fcDggInfo with its fill, line,
  text insets and the BLIP it shows from the BStore; a text box's story from PlcftxbxTxt by the shape id). BLIPs:
  JPEG, PNG and TIFF are copied, DIBs get a BMP file header, EMF and WMF are inflated and a WMF gets its placeable
  header.
- `DocReader.cs`: the entry; a `.doc` that is really RTF, a web page or a DOCX (Word saves such files with a `.doc`
  name when asked to) is read by that format's reader.

What Filee doesn't read is refused with a message saying what to do: password-protected documents (fEncrypted, RC4
CryptoAPI or XOR obfuscation; nothing is decrypted), Word 6.0 / 95 files (their own wIdent, or a FIB older than Word 97's nFib) and older,
and Microsoft Works documents with a `.wps` name. The DOC formats' edges of the HWPX, DOCX, ODT and PPTX writers and
the Filee renderer are checked (`ConversionEdge.Checked`): `DocReader.Unsupported` names Word 6.0 / 95 and Works files,
so with LibreOffice installed they take LibreOffice instead (Word 6.0 / 95 read as text was the other choice;
LibreOffice reads them whole).

The edges are the DOCX ones: DOC → HWPX costs 10, → DOCX and ODT 8, so DOC → PDF goes through the Filee renderer, and DOC → DOCX through the DOCX writer.

Limits: the streams count against DocumentLimits like the HWP reader's (a stream up to 64 MB, all of them 1 GB);
paragraphs, objects, nesting (tables, notes, text boxes, fields) and drawing records are counted while the package is
written, and DocxReader reads the package within the same limits. `DocumentHostileInputTests` holds the hostile DOC
files (structures pointing outside their streams, impossible text lengths, deep tables, fields without end, lying
pictures), `DocumentFuzzTests` mutates two DOC seeds (`DocFuzzer`: the streams' bytes, most often the FIB and the
table stream, packed into a new compound file).

Tests: `DocReaderTests` builds DOC files in code (`DocBuilder`: FIB, Unicode and 8-bit pieces, FKPs, stylesheet,
fonts, sections, headers, notes, lists, tables, bookmarks, pictures, text boxes) and checks each structure, the files
refused and the routes. `DocFidelityTests` (when LibreOffice is installed) saves Filee's rich DOCX and the render
features written as DOCX as DOC with LibreOffice and compares the model of each DOC with its DOCX twin and with
LibreOffice's own DOCX of the DOC; FILEE_DOC_FIDELITY points it at files converted by hand on a machine where
LibreOffice is too slow for its time limit.

Measured with LibreOffice 26.2.6 (no Word on the test PC): the 22 render features written as DOCX and saved as DOC
by LibreOffice (it doesn't save Filee's rich DOCX as DOC at all), 75 paragraphs. Against the DOCX each DOC came from,
the DOC reads with the same text in 75 of 75 paragraphs, the same character formatting in 75, the same lists in 5 of 5
items and the same table shape; the paragraph formatting matches in 25: every other difference is LibreOffice's DOC
export (line spacing 332 twips saved as 334, 180 % read as 181 %; a tab stop added to list items; header distances
not written), as LibreOffice's own DOCX of the same DOC shows: against that the DOC reads the same in 70 of 75
paragraph formats (the 5 others are LibreOffice rounding the line spacing again when it writes DOCX), all character
formats and lists, and 75 of its 76 paragraphs (it adds an empty paragraph to a header). The DOC files DocBuilder
makes open in LibreOffice and read into the same model there as in Filee (paragraphs, runs, styles, lists, tables
with shading and borders, sections, headers, footnotes, inline pictures), apart from the title, which LibreOffice
doesn't take over.

Not read yet: comments (annotations), change tracking (deleted text is left out, inserted text kept), form fields
(their result text is kept), groups of shapes and shapes other than rectangles, ellipses, lines, pictures and text
boxes, linked text boxes, frames (sprmPDxaAbs: framed paragraphs are read as ordinary ones), Prm0 single-sprm piece
properties, fast-saved files whose PAPX FKPs don't cover their text, embedded fonts, and an OLE object without a
picture in its field result (its ObjectPool storage is not read). Nested tables and horizontally merged cells (TC80
fFirstMerged / fMerged) are checked against DocBuilder's files only: LibreOffice's DOC export of the render features
has none, and LibreOffice doesn't show them in DocBuilder's files.

## PPT reader

PowerPoint 97–2003 presentations (`.ppt`, `.pps`, `.pot`, format id `ppt`) are read in-process, written from
Microsoft's published [MS-PPT] and [MS-ODRAW] specifications (`Office/Ppt`), so PPT → PDF / PNG / JPG / PPTX / DOCX /
ODT / HWPX / TXT needs neither PowerPoint nor LibreOffice. Like the [DOC reader](#doc-reader) it doesn't map the format
onto a model itself: `PptToPptx` writes the binary file out as the PPTX package PowerPoint would save for it, and the
PPTX readers take it from there: the [slide renderer](#filee-renderer-slides) through the Filee renderer (the package
in memory, `Slides/SlidePackage.cs`), `PptxReader` for the document writers, and the PPTX writer, which hands
PPT → PPTX the translated package as it is (cost 8, `Checked`). A `.ppt` that is really a PPTX is read as one.

- `PptFile.cs`: the compound file (`Documents/CompoundFile.cs`); Current User → the chain of user edits → the persist
  directory (`PptPersist.cs`: each edit visited once, up to 65,536, later saves win); the DocumentContainer: slide size,
  fonts, the text master styles, the drawing group (default shape properties, the BLIP store whose pictures are in the
  Pictures stream), and the lists of masters, slides and notes with the outline text of the slides' placeholders.
- `PptToPptx.Masters.cs`: the main master as a slide master and theme (its 8-colour scheme as the theme's 12 colours,
  title and body fonts as the major and minor font), background, shapes and text styles; a slide with its own colour
  scheme gets a copy of its master with that scheme (up to 64), so scheme colours come out as PowerPoint shows them; a
  layout per master and per title master in use; hidden slides; notes as plain paragraphs.
- `PptToPptx.Shapes.cs`: shapes, connectors, pictures and groups in drawing order; anchors, rotation and flips;
  properties from the shape, its master shape (up to 4 levels), the drawing group's defaults and ODRAW's; the shape
  types mapped to DrawingML presets, every one of which the slide renderer draws; solid and picture fills (gradients
  and patterns as their first colour), lines with dashes and arrowheads, scheme and system colours; pictures with
  their crop (also the preview pictures of OLE objects, charts and media); placeholders; text frames.
- `PptToPptx.Text.cs`: paragraphs and line breaks, the paragraph and character runs (StyleTextPropAtom: what a run
  doesn't set comes from the master's styles), bullets, alignment, spacing, indents, bold / italic / underline,
  sizes, colours and fonts, slide number and date fields; the master text styles as `lvl1pPr`–`lvl5pPr`.
- **Refused:** presentations protected with a password (nothing is ever decrypted; the message says how to remove it)
  and compound files without a presentation (`InvalidDataException` with the reason). PowerPoint 95 and older files (no
  PowerPoint 97 Current User atom, or PowerPoint 4.0's `PP40` stream) are named by the check ("a PowerPoint 95 or
  older presentation"), so they take LibreOffice when it is installed; without it the reader refuses them with
  `error.old_ppt_needs_libreoffice` ("PowerPoint 95 and older presentations are converted by LibreOffice. Install it in
  Settings → Engines, or save the file again in a newer PowerPoint").
- **The check:** what the translation leaves out that would show (freeform shapes it can't read, PICT pictures, OLE
  objects without a preview picture) is named, and such a deck keeps its usual route; else `SlideCapabilities` looks through the
  translated package as through any PPTX.
- **Hostile input:** records are read only where they fit in what holds them, persist ids only when the directory
  lists them; `DocumentBudget` for objects and group nesting; pictures within `MaxPartBytes`, the package within
  `MaxPackageBytes`. `PptFuzzTests` fuzzes the PowerPoint Document stream through the slide renderer and the
  document reader.
- Tests: `PptReaderTests` with decks built in code (`PptBuilder`): the package against the Open XML SDK validator,
  the slide model, pixels, the routes (PPT → PDF, PPTX, DOCX), the refusals and hostile files.

Not yet: adjust values, tables as tables (they are drawn as the shape groups PowerPoint 97–2003 saves), slide headers and footers,
automatic numbering, hyperlinks, animations, sound and media, notes formatting, the document's title and author.
Checked against decks built from the specification, not against files PowerPoint saved.

## ODP / ODG reader

OpenDocument presentations (`.odp`, templates `.otp`, flat `.fodp`) and drawings (`.odg`, templates `.otg`, flat `.fodg`) are read
in-process into the slide model, written from OpenDocument 1.3 Part 3 (`Odf/Draw`), without LibreOffice:
presentations to PDF, PNG and JPG through the [slide renderer](#filee-renderer-slides) (the Filee renderer,
`Slides/SlideFormats.cs`), drawings to PDF, SVG and PNG through the [drawing engine](#drawings-visio-odg).
Presentations also reach DOCX, ODT, HWPX and text, a section per slide (`Slides/SlideDeckText.cs`: text frames,
pictures and table cells in reading order), and PPTX slide for slide ([Decks as PPTX](#decks-as-pptx)); PowerPoint
decks and documents reach ODP through the [ODP writer](#odp-writer).

- `OdfDrawPackage.cs`: a package through `DocumentPackage`, a flat file through `SafeXml` (up to 256 MB); the mimetype
  must be a presentation or a drawing (or their templates); encrypted packages are refused as for ODT;
  `office:binary-data` pictures are decoded once and counted against `MaxPackageBytes`.
- `OdfDrawReader.cs`: pages in order (hidden slides left out, as LibreOffice's PDF export does), the size of the first
  page's master; backgrounds (the page's, else its master's); a master's shapes behind each page, its placeholders
  not drawn apart from the footer, date and slide number a page shows; empty placeholders left out, one without a
  position at its master's; frames (text box, picture, table, an embedded object's replacement picture), custom shapes,
  rectangles, ellipses and circles (full, section, cut, arc), lines, polylines, polygons, SVG paths, connectors and
  measures (straight), groups and links; `draw:transform` resolved to the model's box, rotation and flips.
- `OdfGraphicStyles.cs`: default, named and automatic styles (those of the content and the styles part kept apart)
  along parent chains up to 20 levels; fills (solid with opacity, the six gradient kinds, hatches as the nearest
  DrawingML pattern, bitmaps stretched or tiled) and lines (colour, width, hairline, transparency, dashes, joins,
  caps, markers).
- `OdfEnhancedGeometry.cs`: `draw:enhanced-geometry` with modifiers, equations (arithmetic, the named values and
  functions) and every path command, LibreOffice's extensions included; a shape without a path takes the DrawingML
  preset its `draw:type` names (`ooxml-*` by name), an unknown type is drawn as a rectangle and named by the check.
  `OdfPathData.cs` reads `draw:points` and SVG path data.
- `OdfDrawText.cs`: paragraphs and spans with the ODT reader's text and paragraph properties (shared), along the
  graphic or presentation style → the master's outline style → the text style → paragraph → span chain; bulleted and
  numbered lists; padding, anchoring, wrapping, vertical text and columns of text frames; page number, page count,
  footer, header and date fields; tables with spans, covered cells, fills and borders.
- **Pictures** with their crop (`fo:clip`), mirroring (`style:mirror`), opacity, colour mode, luminance and contrast.
- **Charts:** chart objects are read by `OdfChartReader` ([Charts](#charts)) and drawn by the slide renderer; the
  ODP writer and the deck's text take a picture of the chart.
- **Effects and 3D** (`OdfDrawReader.Effects.cs`): shadows with LibreOffice's blur, a run's `fo:text-shadow`, glow, soft
  edges, and extrusions of custom shapes with their turn, projection, depth and colour. A viewpoint straight in front is
  the field of view; other viewpoints and the extrusion's own lights are not read.
- **Fontwork** (`draw:text-path`) is WordArt whose edges are the lines of the shape's own path: pairs of them have the
  text between them, an odd number, or `draw:text-path-mode="normal"`, has it run along each; the letters take the shape's
  fill and line. `style:text-outline` is hollow letters. ODF gives that outline no width: a fortieth of the letters' size
  is Filee's choice. Scaling (`draw:text-path-scale`) and equal letter heights are not read.
- **3D scenes** (`OdfDrawReader.Scene3D.cs`): cubes, spheres, extruded and turned outlines as faces lit by the scene's
  lights and drawn back to front. Smooth surfaces (`gouraud`, `phong` or no shade mode) are lit at their corners and filled
  with the gradient that fits, in pieces where a highlight (`dr3d:specular-color`, `dr3d:shininess`) needs them; `flat`
  has one colour a face, `draft` the edges alone. A scene has at most 200,000 faces. How sharp a highlight is for a
  shininess is Filee's own choice. Not drawn: textures, shadows, edge rounding, backface culling.
- **To be edited** (`OdfDrawReader.Editable.cs`, for the PPTX writer): hidden slides too, slide names and speaker notes;
  each master once with its shapes, background and placeholders (box, frame settings, the look of every text level),
  the pages with their own shapes only; which placeholder a shape is, empty ones too; names, descriptions, links of
  shapes, the shapes a connector joins; slide numbers as fields. Animations, transitions and videos are counted.
- **The check** (`FirstUnsupported`, a pass of the reader that draws nothing) names the first chart it doesn't draw,
  OLE or other embedded object, Fontwork without a path, form control, shape type without a preset, or SVG
  picture (or a TIFF or JPEG XR that can't be read) on a shown page, so such a file keeps LibreOffice's route.
- **Hostile input:** pages up to `MaxPages`; `DocumentBudget` for paragraphs, objects and nesting (groups, links,
  lists and tables, 32 levels); a limit for the whole deck on path commands, points and equation evaluations (2
  million; a master's shapes count again for every page on it); per shape at most 100,000 path tokens and 4,096
  equations; elements visited, transforms and repeated table rows capped. Refusals are `error.document_too_complex`,
  `error.document_too_large` (sizes, pages) or `InvalidDataException`. `OdfDrawFuzzTests` fuzzes packages and flat files through the reader, the check, the text
  and the renderer.
- Tests: `OdfDrawTests` (decks and drawings built in code by `OdpBuilder`, checked as model values and as pixels at
  72 dpi) and `OdfDrawRouteTests`.

Not yet: charts `OdfChartReader` doesn't draw, OLE objects, form controls (named by the check) and animations.

## PPTX writer

`Hwp/Hwpx/Pptx/PptxWriter*.cs` writes PowerPoint slides from the document model, so Markdown and every reader in
`DocumentReaders` reach PPTX without Pandoc (`Office/PptxWriterConverter.cs`, engine `pptx-writer`). The package is
written by hand on the code the PDF picture decks use (`Hwp/Hwpx/Pptx/PresentationPackage.cs`, shared with
`Pdf/PictureDeckWriter.cs`): presentation, one slide master with PowerPoint's "Title Slide", "Title and Content" and
"Section Header" layouts, Office's theme, the slides, pictures, notes master and notes slides, document properties
(title, authors). Slides are 16:9 (13.33 × 7.5 in, PowerPoint's default).

**Which blocks make a slide** follows Pandoc's PowerPoint writer, so a Markdown file gives the deck it gave through
Pandoc:

- the slide level is the highest heading level followed directly by content (not by a heading or a rule) somewhere
  in the document, else 6. A heading at that level starts a slide titled with it; a heading above it gets a
  "Section Header" slide of its own, and what follows it before the next heading an untitled slide; headings below
  it are bold paragraphs on the slide. Content before the first heading is an untitled slide;
- a horizontal rule ends the slide;
- a paragraph that starts with a picture: right after a title the picture joins that slide, else (after text) it
  gets an untitled slide of its own; the slide ends after it. A table joins a slide that has only its title (and
  ends it), starts a new slide when the slide holds a picture or a table already, else joins the slide;
- the YAML front matter's (or Pandoc meta's) title, subtitle, author(s) and date make the "Title Slide": the title,
  the subtitle with one line per author under it, the date in the date placeholder;
- `::: notes` divs (Markdown custom containers, Pandoc divs with the `notes` class) become the slide's speaker notes;
  footnotes are numbered in the text and gathered on a "Notes" slide at the end.

The readers mark what a block was (`HBlockRole`): the Markdown reader and Pandoc's AST code lines, thematic breaks
and notes; the HTML reader `<pre>` and `<hr>`. The other writers ignore it.

**What a slide holds**, every paragraph's indent, bullet and size written out (a reader that doesn't follow the
layouts, or a template applied later, still shows them): bullets "•" with their list level (28, 24, 20, 18 pt as
PowerPoint's levels), numbered items with their number (`buAutoNum` with the item's own `startAt`, so a list that
continues on the next slide counts on), block quotes indented at 20 pt, bold / italic / underline / strike /
super- and subscript / colour / highlight, hyperlinks (web and mail addresses; bookmarks keep their text), inline
code and code blocks in Courier New (code blocks at 18 pt in a light grey box), tables (column widths in the
source's proportions across the content area, merged cells, the header row in PowerPoint's default table look,
banded rows, a cell's own fill kept; 18 pt, smaller from five columns on, at least 10 pt; at most 75 columns,
PowerPoint's limit), pictures (PNG, JPEG, GIF, BMP, EMF, WMF as they are, other formats as PNG) at their size and
never enlarged, scaled down into the content area and centred when alone. A text box's paragraphs are text; tables
in cells become a line per row.

**Text that runs over** continues on a new slide with the same title, the way PowerPoint's "Continue on a new slide"
autofit option splits it, rather than shrinking: a long document would otherwise turn into 8-point text, and
PowerPoint applies a shrink only once it has laid the text out itself. The writer estimates heights without fonts
(each character a share of the font size by its kind: narrow, wide, capitals, Hangul / CJK at a full em; lines wrap
at spaces and between CJK characters; a line is 1.2 times the size) a little wider than Calibri, so slides keep
some room. It splits between paragraphs, between the lines of a long paragraph (the rest continues the same item
without a second bullet), between lines of code and between table rows (rows joined by a row span stay together,
the header rows repeat unless they fill half a slide). A picture shrinks into the room left when that is at least
a third of the content area, else moves on. Only a title of more than two lines is made smaller
(`normAutofit fontScale`, as PowerPoint stores a shrunk text). A document may become as many slides as the layout
engine makes pages (`DocumentLimits.MaxPages`, 20,000); more is refused with `error.document_too_large`.

**Routes.** The writer has two edges per source format: PPTX itself at cost 8 (as the DOCX and ODT writers), below
Pandoc's slides (20) even with Pandoc first in the engine order, and `DirectOnly`, so no document → PDF takes the
shortcut through slides and their PDF;
and PPTX as a step towards PPT and the other presentation formats at 25 (LibreOffice's fallback cost), taken
only where nothing else reaches them. ODP has a writer of its own, which lays documents out with these rules
([ODP writer](#odp-writer)). PDF has its own slides ([PDF → PPTX](#pdf--pptx)), the PowerPoint
variants the Office Open XML engine. `tests/Filee.Engines.Tests/PptxWriterTests.cs` checks the slide rules, the title
slide, levels, tables, pictures, code, notes, continuation slides, the Open XML SDK validator, Filee's own PPTX
reader reading every deck back, that every other route keeps its cost, and hostile documents.

Not yet: two-column layouts (Pandoc's `::: columns`), "Picture with Caption" slides, incremental lists, a table of
contents slide, slide numbers and footers, syntax highlighting of code, and a reference deck (template) to take the
look from.

### Decks as PPTX

`Slides/PptxDeckWriter*.cs` writes PresentationML from the slide model, so OpenDocument presentations (ODP, OTP, FODP, and
SXI / STI) and [whiteboards](#interactive-whiteboards-iwb-smart-notebook) become PPTX, PPSX, POTX and the macro-enabled kind of each (without macros) as slides to edit, without
LibreOffice. The counterpart of `PptxSlideReader`: a written file reads back into the same model, which the tests check
shape by shape and as pictures. The package is the other PPTX writers' (`PresentationPackage.cs`).

- **Masters and layouts.** Each master page is a slide master with a theme of its own: its background, its shapes and its
  title, text, footer, date and number placeholders; its presentation styles are the master's text styles, nine levels
  with their bullets. The layouts are the sets of placeholders the slides have ("Title Slide", "Title and Content",
  "Two Content", "Title Only", "Blank", ...). A slide's placeholder says only what is different: a title in its place in
  the master's look is its text. The fonts most text and the titles are in are the theme's, the links' colour its link
  colour. A slide without the master's shapes hides them, one with a background of its own keeps it, hidden slides stay
  hidden, notes go on notes pages, slide numbers stay fields.
- **Shapes** are PowerPoint's presets where these draw the same outline: the reader says which preset a shape's
  `draw:type` and modifiers may be (`OdfPresets.cs`), `PresetMatch.cs` compares both outlines at the shape's size, and any
  difference makes it custom geometry, with the text area as shares of the box. Lines and connectors are connectors:
  straight, or the elbow or curve that runs the same way, joined to the shapes at their ends where the end is at a
  connection site of a rectangle, rounded rectangle, diamond or ellipse. Groups stay groups; a table in one goes on the
  slide, since PowerPoint has none in groups. Pictures keep crop, mirroring and recolouring as settings.
- **Fills, lines, effects:** solid, gradients (an ellipsoid one as a circular one), patterns, pictures stretched or tiled;
  dashes as the preset or their lengths, caps, joins, compound lines, arrowheads in the nearest of three sizes; every
  effect of shapes, groups, tables, backgrounds and text, and 3D with its camera, light rig, material, bevels, contour and extrusion. A second
  shadow is a preset shadow, which has no blur. ODF's 3D scenes are their faces as shapes.
- **Text:** bullets and numbers as `buChar` and `buAutoNum` against the first run's size and colour (`startAt` where the
  count doesn't go on), indents, spacing, line heights, tabs, right to left, vertical text and columns; links to web and
  mail addresses, and to other slides by name; anything else a link names is dropped and its text stays. Formula
  objects are Office Math with a picture for readers without it. Letters keep their outline and fill, and WordArt its
  shape; Fontwork becomes the text shape with the same edges, and flat text (named) when there is none.
- **Tables** in the plain table style, each cell with its own fill, bevel, borders, margins and spans, over the table's
  fill.
- **Charts** (`Charts/OoxmlChartWriter.cs`) are chart parts with their workbook: every kind the chart model has but Office
  2016's, combinations, 3D, trendlines, error bars, data labels, axes and legend. A pie runs clockwise, as Office's always
  do, whichever way LibreOffice drew it.
- **Size.** Slides of a size PowerPoint doesn't take (1 to 56 inches a side) are scaled, text and lines with them.
- **Left out:** animations and slide transitions, videos and sounds, form controls, the curve of Fontwork no text shape has, embedded objects
  (their picture stays), the actions of shapes other than a link to a slide. The check names them
  (`OdfDrawReader.FirstUnsupported`, editable), so such a deck takes LibreOffice's route where it is installed. Without
  LibreOffice the check names nothing, because the next route leads through a Word document and would keep only text and
  pictures: the deck is written, and its result says what was left out.
- **Hostile input:** as the ODP writer: 512 million characters of XML, `MaxNestingDepth`, `MaxPackageBytes` of pictures;
  broken boxes left out, coordinates cut at PowerPoint's 32 bits, names of patterns and presets from a list.
- Tests: `PptxDeckWriterTests` (every package validated with the Open XML SDK; ODP → PPTX read back, ODP → PPTX → ODP,
  PPTX → ODP → PPTX, charts with their workbooks) and `PptxDeckWriterFuzzTests` (mutated presentations; what is written must
  validate).

Not yet: animations and transitions, comments, custom shows, the theme colours newer LibreOffice versions store. Checked with
the SDK's validator and Filee's own reader; not opened in PowerPoint, Keynote or LibreOffice by the tests.

## ODP writer

`Odf/Draw/OdpWriter*.cs` writes OpenDocument presentations (ODF 1.3) from the slide model, the one the
[slide renderer](#filee-renderer-slides) draws, so ODP output needs no LibreOffice (`Office/OdpWriterConverter.cs`,
engine `odp-writer`). The counterpart of the [ODP / ODG reader](#odp--odg-reader): a written file reads back into the
same model, which the tests check shape by shape and as pictures.

- **Sources.** PowerPoint decks (PPTX, PPTM, POTX, POTM, PPSX; PPT as the [PPT reader](#ppt-reader) translates it)
  through `PptxSlideReader`, with their speaker notes (`PptxNotes.cs`: the notes slide's body text). Every other format
  `DocumentReaders` reads is laid out on slides by the [PPTX writer](#pptx-writer) first (a slide per heading, Pandoc's
  rules, notes from `::: notes`), then written as the same deck, so both writers give the same slides.
- **Package** (`Odf/OdfPackageWriter.cs`): `mimetype` first, stored and without an extra field; `content.xml`,
  `styles.xml`, `meta.xml` (title), the pictures, and `META-INF/manifest.xml` listing every part with its media type.
  Written through a temporary file and moved into place.
- **Masters.** The shapes every slide of a group starts with alike (the master's and layout's own shapes, which the
  model repeats on each slide) become that group's `style:master-page`, behind its slides on the background-objects
  layer; the group's most common background is the master's, a slide with another one keeps its own. Each master has
  Impress's title and outline placeholders and presentation styles, and a notes page. The page layout is the deck's
  slide size.
- **Shapes** are `draw:custom-shape` with their outlines as `draw:enhanced-path` in a `svg:viewBox` of the box in
  1/100 pt (every preset and custom geometry the readers resolve, so nothing depends on a preset table; `draw:type`
  names a plain rectangle or ellipse), outlines without fill or line (`F`, `S`) and the lighter and darker parts of 3D
  presets (LibreOffice's `H`–`K`), the geometry's text area as `draw:text-areas`. A straight line without fill is a
  `draw:line`; pictures in a plain box are `draw:frame` with `draw:image`; tables are `table:table` in a frame
  (column widths, row heights, spans, covered cells, cell fills, borders, insets, anchoring); groups are `draw:g`.
  Placement is `svg:x / svg:y / svg:width / svg:height`, or `draw:transform` (rotate, translate) for a turned box; a
  mirrored shape is mirrored top to bottom (`draw:mirror-vertical`, a left-to-right mirror being that and half a turn).
- **Fills and lines:** solid with opacity; gradients as `draw:gradient` (linear, axial, radial, rectangular: the outer
  colours with a border, more stops also as LibreOffice's `loext:gradient-stop`), uneven transparency as
  `draw:opacity`; picture fills as `draw:fill-image`, stretched or tiled; line patterns as `draw:hatch`, dotted ones as
  their blended colour. Lines with width (0 a hairline), colour, transparency, dashes (`draw:stroke-dash` in multiples
  of the width), caps, joins and arrowheads (`draw:marker`, named by kind as Impress names them).
- **Effects and 3D** (`OdpWriter.Effects.cs`, `OdpWriter.Parts.cs`): shadows, LibreOffice's blur of them, glow and soft
  edges as attributes, a run's plain shadow as `fo:text-shadow`, a turn and extrusion as `draw:extrusion-*`, a scene
  read from ODF as a `dr3d:scene` again (its faces when its group is turned, mirrored or has effects). What ODF has no
  words for is a picture in a group with the shape: behind it scaled, leaning and second shadows, reflections and
  contours, over it inner shadows and bevels, and in its place a blurred or overlaid body. A bevelled cell and a
  background with effects have a picture as their fill. WordArt that looks the same
  throughout is Fontwork (`draw:text-path`), a filled shape's in a group on it; other WordArt is a picture with its words as
  the description, which the result names. Flat text stays text, hollow letters with `style:text-outline`. Lost, and named in the
  result: gradients, patterns, transparency and other outlines of flat letters; inner shadows, blur, soft edges, overlays and depth of letters; glow and reflection of text in tables and on
  turned solids; the inner effects of groups and tables; bevels, contours and materials of turned or extruded shapes. Light rigs
  aren't written, so an extrusion is lit as the program that opens it does.
- **Charts** as chart objects with their picture beside them ([Charts](#charts)); kinds ODF doesn't have stay their picture.
- **Pictures:** PNG, JPEG, GIF, BMP, TIFF, EMF and WMF as they are, others as PNG, each stored once; a cropped,
  recoloured or mirrored picture is drawn out once into a PNG (at its own resolution, at most 4096 px a side) as the
  renderer draws it, so every reader shows the same.
- **Text:** paragraphs with an automatic style (alignment, indents, spacing, the source's line height, tab stops, right
  to left as `rl-tb`) and the mark's character format, spans where a run differs (fonts, size, bold, italic,
  underline, strike, super- and subscript, colour, highlight, letter spacing), links, page number and count. A
  paragraph that starts with a bullet (a symbol and a tab or space) or a number in a known form (`1.`, `2)`, `(c)`,
  `iv.`, `B.`) becomes an item of a `text:list`: the label is the level's bullet character or number format, its size
  `text:bullet-relative-size`, its colour and font the level's, the number the item's `text:start-value`; levels are
  the frame's distinct indents. Frames: insets, anchoring, horizontal centring, wrapping, vertical text (`tb-rl`),
  columns and turned text (`draw:text-rotate-angle`).
- **What a picture of the slides doesn't show.** PowerPoint decks are read to be edited (`PptxSlideReader`, `editable`):
  hidden slides stay, hidden; slides and shapes keep their names, shapes their descriptions and what a click on them
  opens. Links, in text too, lead to web and mail addresses or to a slide of the deck; any other is dropped and its text
  stays.
- **Left out**, named in the file's result: animations and slide transitions, videos and sounds (their picture stays),
  form controls, and what the slide renderer's note names (`SlideCapabilities.Count`), on hidden slides too. A PowerPoint
  97–2003 deck's transitions and animated shapes are named as well, in PPT → PPTX too. LibreOffice is only recommended for
  what the check would leave to it. Not named: comments, custom shows.
- **Routes.** Its edges cost 8, as the PPTX writer's, below LibreOffice's fallback (25), and are `DirectOnly`. Deck
  edges are checked with the renderer's capability check (charts without a picture, SmartArt without its drawing, …), so such
  a deck keeps LibreOffice's route where it is installed; animations and videos alone don't send it there. Every source also goes to OTP and FODP: the writer
  writes the ODP and turns it into the template or the flat file (`Odf/OdfVariants.cs`), since a `DirectOnly`
  edge can't lead on. OpenDocument presentations (ODP, OTP, FODP) are not sources: they become each other through
  the [forms engine](#opendocument-templates-and-flat-files), and PPTX through [its writer](#decks-as-pptx).
- **Hostile input:** the model comes from the bounded readers; the writer caps the XML it makes (512 million
  characters), group nesting (`MaxNestingDepth`) and the pictures' bytes (`MaxPackageBytes`), refused with
  `error.document_too_large` (characters, bytes) or `error.document_too_complex` (nesting); non-finite boxes and turns are left out, coordinates cut at ±10 km, characters XML
  can't hold (control characters, unpaired surrogates) dropped; cancelling stops it between slides and shapes.
- Tests: `OdpWriterTests` (decks built in code by `SlideDeckBuilder`: the package rules, the round trip through the
  reader with boxes, text and pictures at 48 dpi compared, lists, masters, notes, fills and lines, routes, PPTX and
  Markdown conversions, hostile models).

Not yet: shapes as placeholders (`presentation:class`; the model doesn't say which shapes were), the preset name and
adjust handles of a shape (its outline is written, not the formula), SmartArt as
anything but its drawing, animations and transitions, compound lines. ODG output is the same writer's drawing mode
([ODG output](#odg-output)). Checked against
Filee's own reader; not yet opened in LibreOffice by the tests.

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
  borders that are drawn around it (weight as the page draws it, the line width scaled by the transformation it was
  stroked under; colour; dashed or solid), shading from a filled rectangle under it, and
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
option applies to every Markdown writer: e-books (`EbookConverter`), HWP / HWPX (`HwpTextConverter`) and Pandoc (a
Lua filter drops the pictures, figures keep their captions).

## OFD reader

OFD (GB/T 33190-2016) is China's fixed-layout format: fully digitalized e-invoices (数电票), contracts and official
documents. `Ofd/OfdReader*.cs` reads it into the document model with no external engine, so OFD → DOCX and HWPX are
one step, TXT too (`HwpTextConverter`), and Markdown, HTML, EPUB follow from there. PDF and pictures don't come from
this model: they are drawn from the pages themselves ([OFD pages](#ofd-pages-pdf-and-pictures)). OFD is read only (`Writable: false`) and
sits on the office donut (settings schema 27 teaches existing donuts `.ofd`).

- **Package** (`Ofd/OfdPackage.cs`): OFD.xml → the first document (Document.xml) → its pages, template pages and
  resource files (PublicRes, DocumentRes, a page's PageRes, and the unnamed `Res.xml` WPS writes next to them).
  Parts are looked up by name inside the ZIP and never written out under their own names; references are resolved
  against the referring part (or the package root for "/…"), "." and ".." applied, and anything that leaves the
  package, a URL or a drive path finds nothing. The package is read like HWPX and DOCX (`Documents/DocumentPackage.cs`,
  see [HWPX reader](#hwpx-reader)): XML without DTDs; a part may unpack to 64 MB, a picture to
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
  package of its own (the red oval of 全国统一发票监制章 with its characters set round the edge) is drawn
  like an OFD page (below) at 12 pixels per mm on a transparent PNG. The DER is walked with every length checked against what is left,
  nesting and the element count capped; a SignedValue is read up to 4 MB, a seal package unpacks to 32 MB, at most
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
  empty line of that height (some readers draw no space before at the top of a page).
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
differently inside an exact line (Word and LibreOffice at its foot, 한글 at its head). LibreOffice adds cell borders to row heights: the DOCX of a
full 140 mm invoice opened there puts its last line on a second page.


## OFD pages: PDF and pictures

OFD is a fixed-layout format, so OFD → PDF, PNG and SVG (and the other pictures through PNG) draw each page where the
file puts everything instead of laying it out again (#2176). `Ofd/OfdDocument*.cs` and `Ofd/OfdPageReader*.cs`,
written from GB/T 33190-2016, read a page into the fixed-page model of the [XPS reader](#xps-and-openxps-reader)
(`Xps/XpsModel.cs`), and the [drawing engine](#drawings-visio-odg) writes it (cost 0, below the Filee renderer, which
no longer takes OFD). Text stays text in the PDF, with subset fonts; the title and the bookmarks (`Outlines`) are kept,
and objects that open a web address are links.

- **Page**: its size is the page's Area, else its template's, else the document's. Templates and layers are drawn by
  their Z order (background, body, foreground; in each the templates first), then the annotations' appearances, then
  the seals. All documents of a package follow one another. Objects with `Visible="false"` are left out.
- **Text**: every character at its place (X, Y, DeltaX, DeltaY with "g n d" steps, CTM), turned by CharDirection and
  widened by HScale; without DeltaX the font's own advances along ReadDirection. Glyphs come from the embedded font
  (TrueType, OpenType, bare CFF; missing cmap, name, OS/2 and post tables are written, `Fonts/PartialFont.cs`) by
  CGTransform's glyph numbers, else by its cmap. Characters it lacks, fonts that aren't embedded and damaged ones are
  drawn with installed fonts of that name or script. Fill and outline, bold (Weight ≥ 600) and italic when the font
  has no such face. Text that is not to be seen (Alpha 0, no fill and no line: the text layer of a scan) goes under
  the page in white, so a PDF can still be searched.
- **Paths, pictures, vector graphics**: AbbreviatedData with both fill rules, line width, cap, join, miter limit and
  dashes; pictures through their CTM (their Boundary without one) with ImageMask (white shows, black hides) and
  Border, PNG, JPEG, GIF, BMP, TIFF, JPEG XR, JPEG 2000 and JBIG2; composite objects with their own resources. Clips
  (areas joined, clips intersected) and Alpha apply to all. Paths, pictures and composites are cut at their Boundary,
  with half the line width let through; text isn't, as writers often give it a Boundary that is too small.
- **Colours**: grey, RGB and CMYK (through the colour space's ICC profile when it names one), other bit depths,
  palettes, the document's default colour space; axial and radial shadings (Extend, Repeat, Reflect, eccentricity),
  patterns (tiles, mirrored ones, relative to the page or the object) and Gouraud shadings (as a picture of their
  triangles). What an object leaves out comes from its DrawParam, the ones that is `Relative` to, the layer's, then the
  standard's defaults.
- **Seals** (`OfdDocument.Seals.cs`): from the signed value, else the seal file (`Seal/BaseLoc`), at each StampAnnot
  with its Clip (a seal split over the edges of several pages). A seal that is an OFD is drawn as vectors; an opaque
  picture is laid on like ink, its white clear, so the text under it stays readable. Signatures aren't verified.
- **Limits**: the package as above; `XpsLimits` for pages, objects, nesting (64), points and path data; a composite
  inside itself isn't drawn again, a seal inside a seal isn't read; cancelling is checked per object. Pictures and seals
  that can't be drawn and embedded fonts that can't be used are named in the file's result.

Not drawn: links that lead to another page, colour spaces other than the three, video and sound, and shaping of Arabic
or Indic text whose glyphs the file doesn't give. Two points of the standard are read as other formats have them, since
no file at hand settles them: which side of an ImageMask shows, and CharDirection turning a character clockwise about its
own origin. Tests: `OfdPagesTests` (packages written in code, drawn by Filee and, from the PDF, by PDFium, compared by
colour and position; damaged packages at random).

## UYAP reader

UYAP's `.udf` (#1338) is the file of the UYAP Document Editor (UYAP Doküman Editörü), which Turkish courts, lawyers and
citizens write petitions and decisions in. `Uyap/UyapReader.cs` reads it into the document model with no external
engine, so UDF → PDF is one step through the Filee renderer, UDF → DOCX, ODT
and HWPX one through their writers, and TXT, Markdown, HTML and EPUB follow from there. Pictures of the pages (PNG,
JPEG, #1633) are drawn from that PDF as a Word document's are, and the tables go to XLSX, ODS and CSV through Document
tables. UDF is written too ([UYAP writer](#uyap-writer)) and sits on the office donut (new libraries; an existing
library learns `.udf` through a settings migration).

- **Package**: a ZIP with one part, `content.xml`, read within `DocumentLimits` (`Documents/DocumentPackage`: part
  sizes counted while unpacking, the inflate ratio, no DTD, depth and element limits). Its `<template>` holds the whole
  text in one CDATA block (paragraphs ended by a line feed), the page (`<properties><pageFormat>`), the paragraphs
  (`<elements>`) and the styles. Runs (`<content startOffset length …/>`) point into the text by offset, in UTF-16
  units as Java counts; offsets outside the text are cut to it.
- **Formats**: a run takes what it doesn't say from its paragraph, then from the style `<elements resolver>` names
  (`hvl-default`, Times New Roman 12 pt), never from the editor's own grey Dialog `default` style, which UYAP doesn't
  print. Family, size (points), bold, italic, underline, strikethrough, super- and subscript, foreground and background
  (Java ARGB integers); Java's logical fonts (Dialog, Serif, Monospaced) become Arial, Times New Roman and Courier New.
  Paragraphs: Swing alignment (0 left, 1 centre, 2 right, 3 justified), left, right and first-line indents, space
  above and below, line spacing, and the TabSet (`position:alignment:leader`, from the left indent; Swing's alignments
  1 right, 2 centre, 4 decimal). Text is drawn without kerning, as Java draws it, and Swing's default tab stops are
  every 72 pt.
- **Lists**: `Numbered` / `Bulleted` paragraphs with the same `ListId` are one list, at `ListLevel`; each level is
  numbered as its first item says (`NumberType`: digits, small or capital letters, small or capital Roman numerals,
  each followed by "." or ")"; `BulletType`: ellipse, rectangle, arrow, diamonds, triangle, open rectangle).
- **Line height**: the font's ascent, descent and leading together, rounded up to a point, for the fonts UYAP documents
  use (Times New Roman, Calibri, Arial, Courier New, Tahoma, Verdana, Cambria, Georgia, Segoe UI), as an "at least"
  height, so pages break where they break in the PDF the editor prints. Measured in five such PDFs: at 12 pt a line is
  14 pt in Times New Roman and Arial and 15 pt in Calibri. Other fonts take their own single line height.
- **Page**: A4 (`mediaSizeName` 1, and every other value until a file shows what it means), landscape for Java's
  orientations 0 and 2; margins in points, the header and footer distances (`headerFOffset`, `footerFOffset`) as the
  top of the header and footer areas.
- **Tables** (`<table columnCount columnSpans border><row><cell>`): the column spans as shares of the text width,
  `borderNone` without lines, cell spans (`colspan`), fill (`fillColor`, white is none) and vertical alignment
  (`align` top, vcenter, bottom) where a cell gives them, the sides `borderSpec` names (1 top, 2 right, 4 bottom,
  8 left) in `borderStyle`, `borderWidth` and `borderColor`; a `headerRow` repeats as a header row, a row `height` is
  its least height; tables nested past `Nesting.MaxDepth` become plain paragraphs. A row with merged cells has fewer
  cells and its own `columnSpans`, a share of the table's width each. Cells have no margins; the editor indents their
  paragraphs instead. **Pictures** (`<image imageData>`, Base64 in the XML): PNG, JPEG, GIF and BMP up to 32 MB
  each and 2,000 a document, left out when their header claims more pixels than `DocumentLimits` allows.
  **Page breaks**, **headers and footers** (paragraphs in `<header>` / `<footer>`) and page-number fields are read. The number the editor
  draws itself (`pageNumber-spec` on the footer, with its font, size, colour and the text before it) stands in the
  middle of the footer's last line.
- **The other `.udf`**: a Universal Disk Format disc image has the same extension. The content tells them apart
  (`UyapReader.IsUyap`): a ZIP whose `content.xml` has a `<template>` root is UYAP. Given to a document route, a disc
  is refused with `error.udf_not_uyap`, which points to Extract; the archive engine has a UDF → folder edge (Extract
  only, no repacking, and only from a `.udf` itself, never from a document written as UDF on the way) and unpacks a
  disc as an ISO (`ArchiveExtractor`), a UYAP file as the ZIP it is.

Compared with the PDF the editor prints, a petition in Calibri comes out on the same pages with the same page breaks,
fonts, alignment and indents. Lines inside a paragraph may break a word earlier or later: Java lays text out with
whole-point glyph advances, the Filee renderer with the font's own.

## UYAP writer

`Uyap/UyapWriter.cs` writes UYAP documents (#1546, #1633) from the document model, the counterpart of the
[UYAP reader](#uyap-reader): `udf-writer` (`Uyap/UyapWriterConverter.cs`) takes every format the built-in readers read
(not UDF itself) to UDF in one step, cost 8 (PDF + 6), like the RTF and ODT writers. It writes the file as the editor
writes it, checked against a petition the editor saved (#1338): read and written back through DOCX, the text and every
paragraph's and run's attributes come out the same (one empty run names Times New Roman, which DOCX made explicit;
the margins move by less than 0.05 pt through DOCX).

- **Package**: a ZIP with `content.xml` (`<template format_id="1.8">`). The text of the header, the body and the footer
  in that order is one CDATA block, every paragraph ended by "\n" in its last run (in a run of its own when the
  paragraph mark is formatted otherwise), and one "\n" more at the end that no element covers, as in the editor's
  files. Every run, picture and page break covers the next stretch of the text, so the offsets tile it. The styles
  are the editor's `default` and `hvl-default`.
- **Runs** say only what differs from `hvl-default` (Times New Roman 12 pt, black): family (the East Asian font for
  Hangul, kana or Han text), size, bold, italic, underline, strikethrough, super- and subscript, foreground and
  background as Java ARGB integers; runs alike are joined. Tabs stay in the text, line breaks are "\n" inside the
  paragraph's runs (Filee reads a line break; the editor breaks the line).
- **Paragraphs**: alignment (distributed is justified; right to left swaps left and right), indents and space above
  and below in points (0 left out, as the editor does), `LineSpacing` from the source's own multiple, a percentage
  (130 % in 한글's terms is one line) or a height against Java's line for the runs, and the TabSet; a hanging paragraph
  without stops gets the editor's `0.0:0:0`. Headings are bold and larger where their runs don't say. Lists are
  `Numbered` / `Bulleted` with the closest `NumberType` / `BulletType`, a `ListId` per list and the `ListLevel`; items
  without their own indent get 18 pt a level with the number hanging. A list's start number is not kept.
- **Page**: A4 (`mediaSizeName` 1, the only size known), landscape as orientation 0, margins in points with the header
  and footer distances. One header and one footer: the first section's (both pages, else odd, else the first one).
  Later sections start on a new page (`<page-break>` with its own paragraph).
- **Tables**: `columnSpans` in points (`HwpxWriter.ColumnWidths` over the text width), `colspan`, `align`, `fillColor`,
  and each cell's borders as `borderSpec` with style, width and colour (`borderNone` without any). UYAP merges columns
  only, so a cell over several rows keeps its text and loses its bottom border, and the rows under it get cells of
  their own without the borders between; nested tables stay nested; header rows are `headerRow`.
- **Pictures**: PNG and JPEG as they are, anything else (GIF, BMP, WebP, metafiles …) as PNG, Base64 in `imageData` on
  a U+FFFC in the text, with their size in points, never wider than the text (or the cell).
- **Left out or flattened**: page-number fields (the editor keeps its page number on the footer, in a form not known
  yet; a field's stored number is written as text), notes (a raised number in the text and the note's text after its
  section's body), text boxes (their paragraphs after the paragraph they were in), shapes, bookmarks and link targets
  (the link text stays).
- **Safety and limits**: text XML can't hold is left out (and "\r", which a parser would turn into "\n" and shift the
  offsets), lone surrogates become U+FFFD and "]]>" splits the CDATA block, so the offsets stay right; attribute values
  are escaped. `content.xml` stays within what the reader takes: `DocumentLimits.MaxPartBytes`, `MaxXmlElements`,
  `MaxParagraphs` and `MaxObjects` (refused with `error.document_too_large` for the bytes, `error.document_too_complex`
  for the rest), the inflate ratio (a part so repetitive
  that it would pass it is stored uncompressed), and the reader's picture limits (pictures past them, or claiming more
  pixels than `MaxPicturePixels`, are left out). Tables go through `HwpxWriter.PlaceCells`' cell limit and the model
  through `Nesting.Limit`. The elements are written to a temporary file first and the package through one of its own,
  so a refusal, a failure or a cancellation leaves no file.

Not checked yet in the UYAP Document Editor itself: tables, pictures, lists, headers and footers, nested tables and
page breaks follow what is known of the format, not a file the editor saved with them.

Autodesk's DWFx (`.dwfx`, #999) is an XPS package as well: its 2D sheets are XPS FixedPages that the package's
`fixedrepresentation` relationship lists, beside the DWF parts (`DWFDocumentSequence.dwfseq`), which are ignored. The
same XPS reader draws each sheet as a page (DWFx → PDF and pictures). Only those XPS pages are drawn, not 3D models;
old binary DWF (`.dwf`) isn't read.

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

## Documents → XLSX

`Office/DocumentTablesConverter.cs` puts the tables of a Word document (DOCX and its DOCM / DOTX / DOTM variants, DOC
and its DOT / WPS variants), an OpenDocument text (ODT), an RTF file, a 한글 file (HWP, HWPX), a web page (HTML) or a
saved web page (MHTML) into a workbook (#1016). The tables are the ones the built-in readers give the HWPX and DOCX
writers, with their merged cells (`gridSpan` / `vMerge`, DOC's merge flags, `number-columns-spanned` /
`number-rows-spanned`, `\clmgf` / `\clvmgf`, 한글's `cellSpan`, `colspan` / `rowspan`); text outside the tables is left
out. The cells are written as in PDF → XLSX (`Office/Sheets/TableSheets.cs`, shared by both).

- **One sheet per table** ("Table 1", "Table 2" …) in reading order, a table inside a cell too (its text isn't repeated
  in the outer cell), and a table in a text box or a shape with text (Word text boxes, 한글 글상자 and drawing objects)
  where the box stands. Nothing is joined: a Word table running over a page break is one table already. A table without
  any text, such as a web page's layout table around the real one, gets no sheet.
- **Boxes**: a table of one cell is a box around text (a 보기 box, a title, a source tag, a picture with its caption),
  not data. When the document has a table of more cells, the boxes get no sheet; when it has only boxes, they share one
  sheet, a row each in reading order.
- **Numbers and dates** become real values by the same rules as PDF → XLSX (above). 한글 files are read as the renderer
  reads them, so a number typed as an equation (common in 한글 tables) is its text ("40"), not its script ("40~~~").
  Equations are plain text (`EquationScript.Plain`): scripts Unicode has characters for are written with them ("x²",
  "cm³", "f⁻¹"), a raised word follows its base ("20 ^{이상}" is "20 이상"), other scripts keep the linear form.
- Cells keep their own borders (a Word table style's lines, the HTML grid unless `border="0"`), shading, vertical
  alignment, bold and italic (when all the cell's text is), and centred or right alignment (when all its paragraphs
  are; left and justified text keeps Excel's own, numbers to the right). Column widths come from the document's grid
  (Word, DOC, RTF, ODT, 한글) or the HTML `<col>` / first-row widths (shares of an A4 text width); without either, a
  column is as wide as its longest line, up to 60 characters. Rows fit their text: a document's row height is only a
  minimum. Excel doesn't fit a row to a merged cell, so the rows under a merged cell get the height its text needs,
  measured as the sheet printer measures a cell (its font, wrapped at the merged width); each row keeps what its own
  cells need.
  Leading header rows (Word's and RTF's "repeat as header row", ODT header rows, 한글's title cells, HTML `<thead>` or
  rows of `<th>`) are frozen.
- A file without tables fails with `error.document_no_tables`. The edges are direct only, like PDF → XLSX: a PDF,
  a picture or an e-book that became a DOCX on the way doesn't reach spreadsheets this way, and a document's tables
  don't go on to JSON or XML. DOC edges are checked: a Word 6.0 / 95 or Works file the DOC reader doesn't read gets
  the reader's own message (LibreOffice has no Writer → spreadsheet route to fall back on).
- Limits: the tables of one file get at most 10,000 sheets and 10,000,000 cell
  positions together (`HwpxWriter.MaxTableCells`), counted before anything is written; more is refused with
  `error.document_too_large`. Rows and columns past the sheet's edge (1,048,576 rows and 16,384 columns, Excel's) are
  left out (see *Limits: too large or too complex*). Nested tables are walked with a stack, not recursion.

## PDF → PPTX

`Pdf/PdfSlidesConverter.cs` turns a PDF into a PowerPoint deck with one slide per page (#1150). By default every
page is **rebuilt to be edited** (`Pdf/PdfDocumentReader.Slides.cs`): the page is read as for PDF → DOCX (PdfPig:
words → lines → paragraphs with their fonts, sizes, colours, bold / italic and links; ruled tables; pictures), but
each paragraph keeps its place on the page instead of joining a document's flow.

- **Text** becomes one text box per paragraph, as wide as its lines plus 2 % (room for a wider substitute font), its
  first baseline where the PDF has it, no insets, growing with its text when edited. A one-line paragraph doesn't wrap
  (a substitute font never breaks it in two); a longer one wraps at the box's width, so edited text flows, with line
  breaks only where a line ended early within the paragraph's own width. Runs carry the font (PostScript names
  mapped to family names, as for DOCX), size, bold, italic, colour and web links; paragraphs their alignment (found in
  the paragraph's column), indents, tab stops and the line distance (as a share of single spacing, 1.2 em).
- **Ruled tables** become real tables (`a:tbl`): the PDF's column widths and row heights, merged cells, each cell's
  text, borders, shading, padding and vertical alignment, as PDF → DOCX reads them. Their rules and shading are not
  repeated as shapes; pictures in their cells are picture shapes on top.
- **Pictures** are picture shapes at their place (JPEG kept as it is, others PNG), also one as large as the page (a
  slide's background picture, or a scan). A page with sideways text only is rendered as one picture (PDFium).
- **Vector graphics**: an upright rectangle (filled and / or outlined) becomes a rectangle shape and a straight line a
  line shape, with the PDF's colours, width and dashes; a rectangle filling the page first is the slide's background
  colour. Everything else (curves, polygons) is drawn by Skia into one transparent PNG of the area the page's
  remaining graphics cover, at the preset's render DPI (150-600, at most 25 megapixels), in the order the PDF paints
  them. A page with more than 1,000 simple shapes (a chart of bars) gets them in that picture too. Line widths and
  dashes are scaled by the transformation they were drawn under (q / Q / cm followed through the page's operations,
  PdfPig gives them untransformed), when the painting operators match the paths one to one.
- **Order** back to front: pictures and graphics by size (a background picture, then a coloured bar, then the logo on
  it), tables, then text.
- **Limits**: at most 20,000 pages (`DocumentLimits.MaxPages`), the document limits on paragraphs and objects
  (`DocumentBudget`), and at most 500,000 path segments drawn per page (the rest of a pathological drawing is left
  out); more is refused (`error.document_too_large` for pages, `error.document_too_complex` for the rest). The preset's page range picks the pages; cancelling stops
  between pages and between paths.
- **Fills** (`PdfSlideDrawing`, `PdfShadingPictures`): axial and radial shadings become gradient fills;
  function-based and mesh shadings are drawn into pictures and become gradient fills where they look like a linear or
  radial gradient over the whole shape; tiling patterns repeating upright become tiled picture fills (`a:tile`, the
  cell's PNG at 96 dpi), an uncoloured one (PaintType 2) once for each colour the content gives it. Soft masks of one shape in one colour or shading are alphas and alpha gradients, and cut what they mask to that shape; other mask groups are
  drawn into a picture of their alpha or luminosity (through the transfer function TR, a light backdrop BC outside the
  group's box too), which pictures take into their own alpha. Multiply / Darken over text put the shape under that
  text; other blend modes, blended pictures and Multiply / Darken over pictures are drawn over their backdrop: the
  page's colour, and the pictures, text and graphics painted before them there, drawn into the same picture (the text
  stays a text box under it). Backdrops have JBIG2 pictures (Filee's decoder), JPEG 2000 pictures (Filee's own
  JPEG 2000 decoder, see below) and JPEG behind other filters, Type 3 glyphs drawn from their procedures (the text a
  procedure shows included) and every letter of a ligature; a page's blends share a budget
  (50,000 earlier paints, 64 pages of area) instead of a count, so a page of 3,000 blends still gets them (about 2 s).
- **JPEG 2000** (`Jpeg2000/`, PDF's `/JPXDecode`, for the backdrops above and the PostScript writer): Filee's own
  decoder of T.800 Part 1 — JP2 boxes (colour, palette, channel definitions) or a bare codestream, tiles, every
  progression order and progression order changes, precincts, packed packet headers (PPM, PPT), SOP / EPH, every
  code-block style, scalar quantization and max-shift ROI, the 5/3 and 9/7 wavelets, RCT / ICT. Checked against
  OpenJPEG: its lossless files decode to the same pixels, lossy ones within one level. Left out: Part 2 and HTJ2K
  (Part 15) coding, more than 30 bit-planes a coefficient. Limits (`Jpeg2000Limits`): pixels and samples
  (`error.document_too_large`), components, tiles, layers, code-blocks, packets and visits of the progression
  (`error.document_too_complex`); in a PDF at most `MaxGraphicsPixels` (25 million) pixels a picture. Code-blocks
  and wavelet lines are decoded on all cores; a 2400 × 1800 RGB picture takes 2–5 s (lossy or lossless, measured on
  a machine busy with other builds), slower than OpenJPEG.
- **Annotations and form fields** (`PdfSlideDrawingProcessor.DrawAnnotations`, PDF → SVG too): their appearances
  (`/AP /N`, the state `/AS` picks) lie on top of the page as a viewer shows them, stretched onto their rectangles
  (one that doesn't turn with the page, NoRotate, upright on a turned one):
  rectangles and lines as shapes, their text and pictures drawn. Not hidden and no-view ones, popups, those on a layer
  that is off, or ones without an appearance other than form fields (below).
- **Text rendering modes** (`Tr`, PDF → SVG too): text that clips (4 to 7) is drawn, and what is painted after it (other
  text too) shows through its letters; filled and stroked text (2, 6) has both in an SVG, on a slide a text box of mode 2
  has the fill only.
- **Text inside pattern cells, mask groups and Type 3 procedures** (PDF → SVG too) is drawn into them, at most 20,000 glyphs
  a page (`MaxNestedLetters`); their outlines are kept for the page.
- **Type 3 glyphs** on the page stay text in a substitute font when they have a character, so it can be edited; one painted in
  colours of its own (a badge, a logo) is drawn, unless its character is an emoji or another symbol. A line with drawn
  glyphs in it is split around them, so the text after one keeps its place.
- **RGB profiles of curves and a matrix** (Adobe RGB, Display P3, ProPhoto RGB; PDF → SVG too): colours, spot colours and
  palettes over one, gradients and pictures become sRGB (`PdfIccRgb`), as PDFium shows them; colours outside sRGB are cut
  off. A JPEG in such a profile is written again at quality 95; one in sRGB is kept as it is. At most 64 profiles a PDF,
  4 MB each. RGB profiles of lookup tables, and CMYK ones, are still read without the profile, `/DefaultRGB` isn't
  applied, and PDF → Word and HWP take the numbers as sRGB. shortcut: on a slide, text and table colours are matched by
  number, so a device colour with exactly the numbers of a profiled one on the page gets that one's look.
- **Turned text** becomes text boxes turned by its own angle; letters within half a degree of each other are read together.
- **Form fields without an appearance** (`PdfFieldAppearances`; PDF → SVG too), as a script that fills in a form leaves
  them, get one from their value, `/DA`, `/Q` and `/MK` (`PdfAAppearances`, which PDF/A uses too): text fields (one line,
  several, comb, password), choice fields, check boxes, radio buttons, push buttons, turned ones included. With
  `/NeedAppearances` text and choice fields that have a value are drawn anew. PdfPig then reads a copy of the PDF with
  them, in memory; a PDF without such fields costs only a look at its field tree. At most 10,000 fields. Scripts that
  format values aren't run, signatures aren't drawn, and right-to-left text isn't shaped.
- **Not rebuilt yet**: form values as text boxes, vertical CJK writing. PDF → DOCX stays the route for a document that
  should flow.

**Pictures of the pages** (the preset option *Editable slides* turned off, `PdfOptions.EditableSlides`) makes the earlier
picture deck: every page is rendered (PDFium, as for PDF → images) and becomes one picture on its own slide. The slides
look exactly like the PDF but are not editable.
Presets from before the option (settings schema 140) keep their picture slides, except the built-in ones as they ship.

- **Resolution** is the preset's render DPI, at least 150 and at most 600; a page larger than 25 megapixels at that
  resolution (a poster) is rendered at a lower one.
- **Pictures** are JPEG at the preset's quality (90 by default, as the "PPTX (slides)" preset sets it). Pages are
  rendered on white, as PDF viewers show them, so they have no transparency that would need PNG, and JPEG keeps a
  long deck at a size that is easy to send (an A4 text page at 150 dpi is a few hundred KB).
- **Speaker notes** of picture slides hold the page's text, read like PDF → TXT (reading order, the invisible OCR layer of scans
  included), so it can still be searched and copied. Pages without text get no notes; when PdfPig cannot read a PDF
  that PDFium renders, the deck is written without notes.

Both kinds:

- **Slide size** is the first page's own size (an A4 portrait PDF gives A4 portrait slides, a PDF exported from a
  16:9 deck gives 16:9 slides), within PowerPoint's limits of 1 to 56 inches a side. Every page, also one of another
  size or orientation (pages turned in the PDF are shown turned), is fitted onto the slide without cropping and
  centred; on editable slides its font sizes and line widths scale with it.
- The package (`Pdf/PictureDeckWriter.cs` with `Pdf/PdfSlideXml.cs`, on the package code it shares with the
  [PPTX writer](#pptx-writer)) is written by hand: presentation, one slide master with a blank layout, a theme, the
  slides with their pictures and links, a notes master and notes slides, and the document properties. The tests
  (`PdfEditableSlidesTests`, `PdfSlidesTests`) validate it with the Open XML SDK and read it back with Filee's own
  slide reader and renderer.
- The edge is `DirectOnly`: the route planner uses it only for a PDF converted to PPTX. A Word document or an image is
  never turned into slides through PDF, and these slides are never a step towards ODP, PPSX or another format (a test
  checks that every other pair of formats keeps its route).

Password-protected PDFs fail with the same message as PDF → DOCX.

## PDF → PostScript and EPS

`Pdf/PostScript/` writes PostScript LanguageLevel 3 and EPS from a PDF without Ghostscript (engine `pdf-ps`,
`Pdf/PdfPostScriptConverter.cs`). A PostScript file holds the preset's pages; an EPS holds one page, so a PDF gives one
EPS per page (`_p{n}`, as PDF → PNG names them) whose `%%BoundingBox` is the page's crop box. PostScript, EPS and
PostScript-based AI → PDF stay with Ghostscript: reading PostScript takes a PostScript interpreter.

The PDF is read with PDFsharp, each content stream with `Pdf/PdfContentLexer.cs` (shared with the font subsetter), and
translated operator by operator (`PsTranslator.cs`) into short procedures named like the PDF operators (`m`, `l`,
`re`, `F`, `S`, `q`, `cm`, …, defined in `FileeDict`, `PsProlog.cs`). Only Filee's own procedures and operators are
written; operands are numbers, strings and names Filee made, so nothing of a content stream or a font program reaches
the PostScript as code. The files are Clean7Bit ASCII with DSC comments: `%%Page`, `%%PageBoundingBox`, each page in
save / restore with its size set by `setpagedevice` (not in EPS), the crop box clipped and the page turned as /Rotate
says (UserUnit scales it).

- **Graphics state**: q / Q (unbalanced Q ignored as viewers do), cm, line width, caps, joins, miter limit, dashes,
  flatness, the ExtGState entries that have a PostScript counterpart (also stroke adjustment and overprint). PDF keeps
  a fill and a stroke colour, PostScript one: the translator remembers which colour the PostScript state holds
  (restored with it by grestore) and sets the other before each painting operator. Paths, `W` / `W*` clipping after the
  painting operator (a stroked clip path isn't cut by its own clip).
- **Colour**: every colour becomes a device colour: gray, RGB and CMYK as they are, ICC-based spaces by their number of
  components (no colour management, as viewers without it), CalGray / CalRGB as gray / RGB, Lab converted to sRGB,
  Indexed looked up, Separation and DeviceN through their tint transforms (`PdfFunction.cs` evaluates sampled,
  exponential, stitching and PostScript calculator functions; the colorant None paints nothing, All paints gray).
- **Text**: every glyph is placed at its PDF position with `xshow` (character and word spacing, horizontal scaling,
  rise, TJ adjustments and the text matrix computed by Filee), so the fonts only have to draw the right glyph: a
  font of Filee's own whose code N draws glyph `/aN`. Embedded TrueType becomes a Type 42 font (subset to the drawn
  glyphs with their IDs kept, `sfnts` split at tables and glyphs); embedded Type 1 and CFF (Type1C, CIDFontType0C,
  OpenType) become Type 1 fonts of Filee's own built from the interpreted outlines (`Type1Font.cs`: subroutines, flex,
  hint replacement and seac accents of Type 1 charstrings, `Fonts/Cff/Type2Interpreter.cs` for CFF), without hints;
  the font program itself is never copied. Type 0 fonts (Identity-H or an embedded CMap) have their glyphs spread over
  base fonts of 256 glyphs each (Type 42 fonts share one copy of the TrueType tables), so neither CIDFonts nor CMaps
  are needed. Type 3 fonts become PostScript Type 3 fonts whose glyph procedures are the glyph streams translated like
  page content (d0 → setcharwidth, d1 → setcachedevice, colours ignored after d1). Fonts that aren't embedded become
  the closest standard font (Helvetica, Times, Courier with bold and italic, Symbol, ZapfDingbats), re-encoded with the
  PDF's glyph names. Text rendering modes fill, stroke, fill and stroke and invisible are drawn; stroked glyphs are
  stroked in user space.
- **Pictures** (`PsImages.cs`): image XObjects and inline images. Flate, LZW, RunLength and the ASCII filters (with PNG
  and TIFF predictors) are decoded by Filee with limits, the data padded or cut to the size the picture needs and
  deflated again; JPEG and CCITT fax data go to PostScript as they are, with PostScript's own filters. Device and
  Indexed spaces stay; a one-component Separation picture becomes an Indexed one with the converted tints; 16-bit
  pictures become 8-bit. Stencil masks become `imagemask`, colour-key masks ImageType 4, explicit masks and soft masks
  that are only opaque or transparent ImageType 3. The data a page reads follows its image as ASCII85 and is read
  through a filter that is flushed to its end afterwards, so no picture data can ever be read as PostScript.
- **Shadings and patterns** (`PsShadings.cs`): `sh` becomes `shfill`; function-based, axial, radial and mesh shadings
  (mesh data up to 64 KB) keep their geometry; in a device space their functions stay (exponential and stitching ones
  as they are, the others sampled, PostScript has no calculator functions), in any other space function and colour
  conversion are sampled together. Tiling patterns (coloured and uncoloured) and shading patterns become `makepattern`
  in the page's default space; pattern cells and Type 3 glyphs keep picture data in strings (up to 64 KB).
- **Forms, annotations, layers**: form XObjects inline (Matrix, BBox clip, nested up to 24 deep), annotation appearance
  streams of annotations that print (not hidden), placed on their rectangles (PDF 32000 12.5.5), optional content off
  in the default configuration left out (marked content and XObjects with /OC, OCMDs with their visibility policy).

**Pages PostScript can't hold** are drawn as pictures: PDFium renders the page (300 dpi, or the preset's render DPI when
higher, at most 600 and 40 megapixels; Flate, or JPEG when that is less than half the size of a large page) and the
file's result says so (`notice.ps_pages_as_pictures`; the app's log names the page and the reason). That is a page
with transparency (constant alpha below 1, a soft mask in the graphics state, a blend mode other than Normal, a soft
mask on a picture with partial transparency, a transparent annotation), text used as a clipping path (render modes 4–7),
pictures PostScript can't decode (JBIG2 and JPEG 2000 with features Filee's decoders leave out, Lab and DeviceN pictures; JPEG 2000 is
decoded by Filee into plain samples, its opacity a soft mask), fonts the writer can't place
(vertical writing, predefined CMaps, CID fonts that aren't embedded), a damaged content stream, and a page past the
limits below. A PDF PDFsharp can't open at all has every page drawn as a picture, when PDFium can draw it.

**JBIG2 pictures** (scanned pages, DjVu masks) are decoded by Filee's own JBIG2 decoder (`Djvu/Jbig2Decoder.cs`, from
ITU-T T.88: symbol dictionaries and text regions with refinement and aggregation, generic regions of all four
templates with adaptive pixels and typical prediction or MMR, generic refinement regions, striped pages, the image's
`/JBIG2Globals`). A JBIG2 image mask becomes an `imagemask` of its own bits, CCITT G4-coded when that is smaller than
Flate (a text page is a few tens of KB and stays sharp at any zoom, where it used to be a 300 dpi picture of the
page). Huffman-coded dictionaries and text regions, pattern and halftone regions, intermediate regions and extended
templates are left to the picture of the page. A CCITT G4 explicit mask (`/Mask` of a picture) is decoded too, so a
picture shown through it stays an ImageType 3 image. The decoder's limits (`Jbig2Limits`): 150 million pixels per
bitmap, 400 million for all of a stream's bitmaps together, 2 million symbols, 4 million symbol instances per text
region, 1 million segments, drawing bounded to four times the pixel limit; past them the file is refused with
`error.document_too_large` / `error.document_too_complex`.

**Limits** (hostile input): streams unpack to at most 64 MB (`DocumentLimits.MaxPartBytes`; a picture to the size
it needs), pictures of at most `MaxPicturePixels`, 4,000,000 operators per page (forms counted every time they are
drawn), forms, patterns and glyphs nested 24 deep, q nested 200 deep, arrays and dictionaries in content 32 deep,
200,000 different glyphs per file, sample tables of 4 M samples, calculator functions of 20,000 operators and 100,000
steps per evaluation, `DocumentLimits.MaxPages` pages. A limit makes the page a picture; a PDF neither PDFsharp nor
PDFium reads fails.

**Routes.** The edges cost 8, below Ghostscript's 10, so the writer wins with the default engine order (Ghostscript
still does PDF → PS / EPS when it is moved above the writer); SVG, images and documents reach EPS through PDF as
before. `tests/Filee.Engines.Tests/PdfPostScriptTests.cs` checks the routes (every route not ending in PS or EPS keeps
its cost), the files (7-bit, DSC, short lines), EPS bounding boxes, the notice, hostile content, fonts and functions,
and, where Ghostscript is installed, that Ghostscript renders Filee's PostScript like PDFium renders the PDF (pages
built in code with paths, every kind of font, pictures, shadings, patterns, turned pages, annotations, layers,
transparency; drawn at 300 dpi and compared at 100 dpi, SSIM ≥ 0.98, also against Ghostscript's own rendering of the PDF).

Not yet: EPS bounding boxes tight around the drawing (eps2write's), an EPS preview (TIFF / WMF), transparency
flattened as vectors rather than a picture of the page, vertical text, keeping fonts' hints and spot colours as
separations.

## Flattening a PDF

"Flatten PDF" (and any PDF → PDF preset with *Flatten annotations and form fields* set) draws the annotations and form
fields a PDF shows into its pages, so they can't be moved or edited any more. `Pdf/PdfFlattener.cs` does it with PDFium,
which comes with Filee.

- **What is drawn**: stamps, signatures, notes and filled-in fields, as they look on screen. Text stays text. A field with
  only a value (a form filled in by a script, with `/NeedAppearances`) is drawn first, so its text isn't lost.
- **What goes**: hidden notes, popups and links. The page keeps no annotations.
- It runs before the other options of the preset (grayscale, page range, compression). Presets that merge files into one PDF
  don't offer it: PDFs are merged as they are.

## Grayscale PDFs

A *Grayscale* preset turns a PDF gray and leaves it a PDF (#1930). `Pdf/PdfGrayscale.cs` does it on PDFsharp's objects;
nothing has to be installed (it was Ghostscript's pdfwrite before). It runs before the other PDF options (pages, sheets,
metadata, compression, password, PDF/A), so all of them work on the gray file, and after *Flatten*.

- **Which gray**: the one as light as the colour (`PdfGray`): the luminance of sRGB, written through sRGB's curve. That is
  what a colour-managed conversion to a gray profile with sRGB's curve gives, which is how Ghostscript's documentation
  describes its default, so files should look as they did before. ISO 32000's formula (0.3 R + 0.59 G + 0.11 B) would
  make blue nearly black. CMYK is as light as the inks print: the lightness of the solid SWOP inks and their overprints,
  mixed by coverage; within 7 of 255 levels of PDFium's own CMYK for mixes without black. Black ink keeps its value, so
  100 % black text is black, not a press profile's dark gray. ICC-based colours are read as gray, RGB or CMYK by their
  number of components, unless their profile has lookup tables (next point).
- **ICC profiles with a table for each rendering intent** (`PdfIccGray`: press CMYK profiles, scanner RGB ones): the
  gray is as light as the table for the intent says, that of the content (`ri`, a graphics state's `/RI`) or of the
  picture (`/Intent`), else relative colorimetric; a missing table is AToB0's. Black point compensation keeps black ink
  black, and paper is white under the absolute intent too. A separation takes its tint transform's colour through its
  alternate's profile. An RGB profile of curves and a matrix (Adobe RGB, Display P3) gives its luminance
  (`PdfIccRgb`); sRGB itself is read as a device colour. At most 64 profiles a PDF,
  32 MB each. shortcut: a form starts with the default intent, and a picture without one has it too.
- **Content** (`PdfGrayContent`): the colour operators of pages, forms, tiling patterns, Type 3 glyphs, annotation
  appearances and default appearances become `g` / `G`, from device, calibrated, ICC-based, Lab, Indexed, Separation and
  DeviceN spaces; every other byte is copied, so text, tags and layers stay. Damaged content is stepped over.
- **Shadings** (`PdfGrayShadings`): the function becomes one to gray (stitched pieces stay pieces, so sharp steps stay
  sharp), and meshes without a function get gray vertices. Between a mesh's vertices viewers then mix grays, not colours.
- **Pictures** (`PdfGrayPictures`): palettes and few-bit spot colours get a gray palette and keep their data; others are
  written with 8 bits of gray, JPEG and JPEG 2000 as JPEG (the JPEG's own quality, 75–95), the rest deflated. Soft and
  explicit masks stay, a colour key becomes a stencil. Gray, black-and-white, JBIG2 and fax pictures aren't touched.
  A picture that can't be decoded keeps its colours, and the result says so (`notice.pdf_pictures_in_colour`).
- **Stays**: links, bookmarks (their colours too in gray), form fields and their values, tags, attachments, page sizes,
  rotation, and the groups soft masks are drawn from. A certificate signature is taken out of its field, as the changed
  file would show it as broken; its look stays. An XFA copy of a form goes.
- **Limits**: PDFs open through the checked opens (`PdfObjectNesting`, `PdfStreamLimits`); at most 2,000,000 objects; one
  content stream unpacks to at most 256 MB and all to 1 GB; pictures up to `DocumentLimits.MaxPicturePixels`.

Not done: merged PDFs (the merge doesn't go through this step), blend modes worked out in colour first (they blend grays
now), JPEGs whose `/ColorTransform` contradicts their own marker. Tests: `PdfGrayContentTests` (PDFs written object by
object, drawn by PDFium before and after, every pixel gray and as light as its colour), `PdfGrayscaleTests` (the preset
with the other options).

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

- **Pictures**: `Pdf/PdfPictureUses.cs` follows the content streams of the pages, of the forms they draw and of
  annotation appearances (`q`/`Q`/`cm`/`Do`) to find the largest size each picture is drawn at. A picture drawn at more
  than 1.5 × the level's resolution is scaled down to it (as Ghostscript does); a picture whose drawing can't be
  followed is taken as large as the page holds it, so it is never scaled down too far. Photos are saved as JPEG at the
  level's quality, pictures with up to 256 colours (charts, screenshots, logos) losslessly (Flate with PNG
  prediction). A JPEG that keeps its size is encoded again only when that saves at least 10 %. A picture is replaced
  only when the result is smaller.
- **Which pictures**: 8 bits per component, gray, RGB (also ICC-based and calibrated) and CMYK, stored as JPEG, Flate
  (with or without PNG prediction), RunLength or uncompressed. CMYK JPEGs, 1-bit pictures and masks, indexed
  (palette) pictures, spot colours, JPEG 2000, JBIG2, CCITT and pictures with a colour-key mask stay as they are.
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
- **Fonts**: `Pdf/PdfFontSubsetter.cs` subsets embedded fonts again to the glyphs the pages draw, so a font embedded
  whole, or the fonts of a page split off a long document, keep only what is left. Glyph IDs stay where they were
  (TrueType through `Fonts/FontSubsetter.cs`, CFF through `Fonts/Cff/CffSubsetter.cs`, which empties unused glyphs and
  subroutines and keeps CFF), so text, widths and copy-paste don't change. Handled: Type 0 fonts with an Identity
  encoding (TrueType, CID-keyed or name-keyed CFF, OpenType) and simple TrueType fonts (their own cmap and glyph names
  stay, and every glyph a code may reach through them is kept). `Pdf/PdfFontUses.cs` reads which codes each font draws
  in the pages, forms, annotation appearances, patterns, soft masks and Type 3 glyphs, with a lexer of its own (PDFsharp's
  turns hex strings that start with FE FF into text). A font stays whole when its use can't be followed everywhere: in
  the interactive form's default resources (viewers type new values with them), set by a graphics state, listed in
  resources Filee didn't read, or in a content stream that didn't parse. Simple Type 1 and CFF fonts, Type 3 fonts and
  fonts with a CMap of their own stay as they are.
- **Object streams**: `Pdf/PdfObjectStreams.cs` packs the saved file's objects that aren't streams (pages, fonts,
  annotations, outlines) into deflated object streams with a cross-reference stream (PDF 1.5), which PDFsharp reads
  but doesn't write. Encrypted files stay as they are.
- **Unchanged**: text, vector drawings, links, bookmarks and form fields. The whole file is compressed as it
  is; a page range or single pages are first copied into new PDFs, as without compression (which leaves bookmarks and
  form fields behind), and so is a PDF locked only against changes.
- **Never bigger**: when nothing gets smaller (a PDF of text only, one compressed before), the PDF is written as it was
  and the toast (and `filee convert`) says that it couldn't be made smaller. Password-protected PDFs fail with the same
  message as the other PDF conversions.
- **Ghostscript** (optional, *Also try Ghostscript* in the preset): when it is installed, the PDF is also run through
  `pdfwrite` with `-dPDFSETTINGS=/screen`, `/ebook` or `/printer` (the same 72, 150 and 300 dpi) and
  `-dCompatibilityLevel=1.6`, and the smallest of the two results is kept; when Ghostscript fails, the built-in result
  stands. It is off by default: Ghostscript rewrites the whole file (fonts are subset again, structure and form fields
  may change), so it is the user's choice. Against Ghostscript's `/ebook` on PDFs generated in the tests, the built-in
  result is far smaller where there is much to gain (a font embedded whole: 0.71 of Ghostscript's size; the photo report
  of the tests: 0.02, where Ghostscript keeps its picture at 300 KB), and 2–12 % larger on PDFs that are already compact
  (Filee's own renderings), where Ghostscript writes the content streams again more tightly. The option stays for those.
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
- **Remove metadata** keeps the format. Images lose EXIF, XMP, IPTC, comments and the ICC profile, and a JPEG keeps
  its own quality. Video and audio are copied without global and per-stream tags, chapters and data tracks; an MKV's
  attachments (subtitle fonts) stay, with their file name and type. PDFs lose their document information and every
  XMP packet (`PdfSharpConverter.StripMetadata`); PDFsharp writes a new one with its own name and the save date, and
  that name (as producer, creator and in a comment) is blanked in place (`PdfScrub`). Pages, links, bookmarks and form
  fields stay.

## Removing the location or all metadata

The Metadata tool's *Remove location* and *Remove everything* are Filee's own code for JPEG, PNG, APNG, WebP, GIF, HEIC
and AVIF (`Metadata/MetadataCleaner`; edges with `RemovesOnly`), whether ExifTool is there or not. Other formats, and any
save that also changes a field, are ExifTool's (without it, see the next section). The file is told by its first bytes. A `CleanPlan` lists the parts of the
file the copy keeps and what goes between or over them; the copy is streamed from it, then planned again: it must have
nothing more to take out, no place, the same picture bytes and the same orientation, or there is no copy
(`error.metadata_refused`).

- **Remove location** overwrites blocks at their own length, so nothing in the file moves and whatever counts from a
  place in it stays right (MPF, a Motion Photo's video, a gain map, HEIF items, maker notes); only a PNG's text chunks
  are written anew. It takes
  - EXIF: the GPS directory with its values (zeros take their place) and SubjectLocation, in every directory of the
    block, also in XMP, IPTC and Photoshop resources kept inside it, and in an EXIF over several JPEG segments;
  - XMP: every property `PlaceNames` knows by name, whatever its namespace (GPS…, …Location…, …Altitude…, City, State,
    Country, CountryCode), a structure whole, and W3C's `geo:`; also in extended XMP, which gets its new digest;
  - IPTC: city, sub-location, province or state, country code and name, content location, with Photoshop's digest;
  - PNG: the same blocks in `eXIf`, `iTXt` and "Raw profile type …" texts, and a text whose own keyword names a place;
  - the second pictures of a JPEG (MPF, a gain map), cleaned as JPEGs of their own.
- **Remove everything** keeps the picture and, of the rest, the orientation (in EXIF, XMP or both, where it was), a whole
  colour profile, a JPEG's Adobe marker (and JFIF's where its colours depend on it), a PNG's `gAMA`, `sRGB`, `cHRM`,
  `cICP`, HDR and `sBIT` chunks (and `pHYs` for pixels that aren't square) and how an animation repeats. Comments and
  application segments between the scans of a progressive JPEG go too. A HEIC or AVIF keeps its items and its size, with
  the EXIF emptied down to the orientation (1 where it had none, or one outside 1 to 8: an EXIF must hold a field) and the XMP emptied; XMP of a depth or gain map loses only its place.
- **What stays**, as with ExifTool: a place in the maker notes, a C2PA manifest and other data only its maker can read,
  and in free text (Remove everything takes those); the video of a Motion Photo and other data after the picture (both
  leave them: the window says so and doesn't offer Remove everything; a conversion started without the window gets
  `notice.metadata_holds_more`). Bytes of an EXIF block that no directory points at, a thumbnail's own metadata and a
  picture kept as text in XMP aren't looked at by Remove location.
- **Refused** (and then left to ExifTool, when it is installed): segments, chunks, blocks or boxes that don't add up; for Remove location, EXIF, XMP or IPTC that can't be
  read to its end (Remove everything drops it), extended XMP with a part missing, GPS fields sharing bytes with others;
  for Remove everything, a critical PNG chunk or a HEIF box or item Filee doesn't know. Limits: 16 MB a block, packed or
  unpacked, 128 MB altogether, 200 levels of XML and no DTD.

## The common fields without ExifTool

When ExifTool is there, it shows and changes the fields: it knows far more of them. Without it the Metadata tool uses
Filee's own reader and writer (`Metadata/MetadataReader`, `MetadataWriter`), and the window says that the file may hold
more. Names, groups and printed values are the ones ExifTool gives ("ExifIFD:ExposureTime" "1/120", "GPS:GPSLatitude"
"45 deg 30' 6.12\""), so a saved preset works with either; `OwnFieldsMetadataTests` compares the two where an ExifTool
is there (CI's metadata job).

- **Shown**, for JPEG, PNG, APNG, WebP, GIF, HEIC, AVIF and TIFF:
  - EXIF: the first directory, the Exif and GPS directories, the interoperability index and the other pages' or the
    thumbnail's directory, by the table in `ExifNames` (Exif 3.0's fields with a printed form, TIFF 6.0's descriptive
    ones, Windows' title, comment, author, keywords, subject and rating);
  - XMP, also extended XMP and XMP kept in EXIF, a PNG's texts or Photoshop's resources: the properties in `XmpNames`,
    any other by the same naming rule but in the namespaces whose values ExifTool prints in words (`exif`, `tiff`, `crs`,
    …), and the parts of the history, the origin, the locations and the contact info;
  - IPTC's application record, a PNG's texts and date, a JPEG's or GIF's comment, the first facts of the file (type,
    size, colours, JFIF) and of its colour profile.
  - A tag Filee doesn't know, or can't print the same way, is left out, never shown under a made-up name: maker notes, C2PA,
    MPF, structures of other namespaces, a list of over 1,000 entries, a value over 1 MB, XMP over 4 MB.
- **Changed**, in JPEG, PNG, APNG and WebP: the fields `ExifTool.IsEditable` allows and Filee has a way back for, in the
  first, Exif and GPS directories, XMP, IPTC (JPEG only), a PNG's standard texts and date, a JPEG's comment. The others
  show a lock. Remove location or Remove everything in the same save is done first, by the cleaner. HEIC, AVIF, GIF and TIFF
  are read-only here.
  - *EXIF*: nothing that is there moves, as maker notes count from places of their own. A new value goes in the old
    one's place when it fits, otherwise to the block's end, as does a directory that gets longer; what they leave is
    overwritten with zeros. Refused: directories that don't add up or are pointed at twice, a value that shares its bytes
    with another, an EXIF over several segments.
  - *XMP*: the property is changed where it is, in the form it should have (other languages of a title stay); the packet
    keeps its length when it fits, otherwise it gets 2 KB of padding. Refused: a property that is there twice, a part of a
    structure.
  - *IPTC*: other resources stay byte for byte, the digest is made again where it was right, and text beyond Latin-1
    turns the block into UTF-8 with its other texts written again.
  - *The file*: the list of a JPEG's other pictures (MPF) gets their new places. Not changed at all, and shown read-only:
    a JPEG with maker notes and more pictures or a video behind the first (the notes may count to them), a file with
    unknown data after its picture, one with the same kind of block twice.
- **Checked**: the copy is read again. Every change reads as asked, every other field Filee reads is as it was, every
  EXIF entry (known or not) has the same value in the same place, every other XMP property and IPTC resource is the same,
  and every part of the file but the changed blocks holds the same bytes. Otherwise there is no copy
  (`error.metadata_refused`).
- Differences from ExifTool's writing: a new EXIF gets only the field and the version numbers the standard asks for, not a
  resolution; a value must be one of the printed words, whole; `XMP-exif` coordinates keep eight decimals of a minute.

### The document information of a PDF

`Metadata/PdfFields` on `Pdf/PdfRevision`, a strict reader of a PDF's cross-reference tables and streams (hybrid files
too) that writes incremental updates: the file stays byte for byte and the changed objects, a table or stream of the same
kind as its last one and a trailer go behind it. So earlier values can still be found in the file, as with ExifTool and as
the window says; the *Remove metadata* preset writes the PDF anew.

- **Shown**: title, author, subject, keywords, creator, producer, the two dates and trapped (`PDF:Title` …), other text
  entries of the document information (locked), version and page count, and the XMP packet by the rules above.
- **Changed**: those nine and the packet's properties. The information and the packet say the same thing twice, so a
  change of one goes into the other: title, author, subject and keywords (`dc:title`, `dc:creator`, `dc:description`,
  `pdf:Keywords`, and `dc:subject` where it held the same words), creator, producer, dates and trapped. A packet is made
  only when an XMP field is asked for, and then says all the information does. When both are asked for with different
  values, each is written as asked.
- **PDF/A-1, -2, -3** stay what they are: the identification is locked, the packet is written unpacked, values that would
  differ between the two are refused, and *Remove everything* leaves only the identification. **PDF/UA and PDF/X** keep a
  title: taking it out is refused.
- **Shown only**, and refused by a preset (it goes to ExifTool when there is one, otherwise
  `error.metadata_refused`): a signed PDF (a `/ByteRange` anywhere, `/SigFlags`, `/Perms`), an encrypted one, one whose
  cross-reference table is damaged (both read by PdfPig; none without its password), PDF/A-4, one that says an entry twice.
- **Checked**: the copy starts with the file's own bytes, every change and its twin read as asked, every other field as
  before.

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
- Only the page content comes along (as in any N-up): the values of filled form fields, link and comment
  annotations and bookmarks of the source are not on the sheets.

## PDF watermark, page numbers and password

A preset that writes PDF can finish every PDF it makes (`PdfOptions.Watermark`, `PageNumbers`, `Password`;
`Pdf/PdfFinishing.cs`, PDFsharp only). `JobQueue` runs it (`IPdfFinisher`) on each PDF a file became, whichever engine
wrote it (Filee, LibreOffice, Ghostscript …), and once on a merged PDF, so its pages are numbered through.

- **Watermark**: the text in light grey (22 % opacity), bold, along the page's diagonal over the content, at 70 % of
  the diagonal and at most a quarter of the short side high.
- **Page numbers**: "3 / 10", 9 pt dark grey, centred 10 mm above the bottom edge.
- Both go on the page as it is shown: centred in its crop box (the media box when it has none), the right way up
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
it writes a PDF/A-2b, PDF → PDF too. `JobQueue` runs the `IPdfArchiver`s after the finishing, on each PDF a file
became and once on a merged PDF, so the box means the same whichever engine wrote the PDF. They are tried in engine
order (PDFsharp before Ghostscript by default): one that refuses a PDF (`ConversionRefusedException`) hands it to the
next.

- **Already PDF/A**: the Filee renderer (below), LibreOffice (`SelectPdfVersion` 2) and SVG → PDF (Skia) write PDF/A
  themselves. A PDF whose catalog XMP has `pdfaid:part` is kept as it is, unless a watermark or page numbers were
  added since: then it is rewritten like any other.
- **Built in** (`PdfSharpConverter.ArchiveAsync` → `Pdf/PdfAConformance.cs`, `PdfAMetadata.cs`): the PDF is opened with
  PDFsharp and changed in place to keep the PDF/A-2b rules (ISO 19005-2), form fields staying fields:
  - one `GTS_PDFA1` output intent: a CMYK or RGB PDF/A intent the PDF already has for the device colours it draws in
    (a PDF/X file keeps its CMYK profile), else **sRGB made in code** (`SrgbProfile`, below); PDFsharp's page
    transparency groups get the intent's colour space;
  - the other device space made **device independent** (ISO 19005-2 6.2.4.3): device CMYK under an RGB intent (no CMYK
    intent of its own, or CMYK and RGB together) and device RGB under a CMYK one. Where an object names it (pictures,
    shadings, groups, colour space resources, bases and alternates) it names an ICCBased space instead, and every
    resource dictionary (and a page or form that draws in it without one) gets that space as `DefaultCMYK` or
    `DefaultRGB` for `k`/`K`/`rg`/`RG` and inline pictures. The CMYK profile is **made in code** (`CmykProfile`): an ICC
    2.1 input profile whose A2B0 table (7 points a channel, ~15 KB) is the plain conversion viewers use for device CMYK
    without a profile (R = (1 − C)(1 − K) …, then sRGB → Lab D50), so the PDF/A looks as the PDF did in pdf.js or
    PDFium; no profile file of unclear licence is shipped. Chosen over converting the colours to RGB because pictures
    (CMYK JPEGs) keep their data and nothing in the content has to be rewritten;
  - no encryption, no LZW (unpacked and deflated), no external stream data; graphics states lose `TR`, `TR2` (but
    `/Default`), `HT`, `HTO`, unknown `RI` and blend modes; pictures lose `Alternates`, `OPI`, `Interpolate`; forms
    lose `OPI`, `PS`, `Ref`;
  - annotations: 3D, sound, screen, movie, rich media, file attachments and hidden ones go; the rest print and keep
    only their normal appearance (a button's single stream becomes its one state, a state set outside buttons the
    state shown); popups lose flags PDF/A forbids. One **without an appearance gets one drawn** (`PdfAAppearances`) from
    its entries: shapes, lines, ink, text markup (QuadPoints), carets, notes, stamps, free text (in its DA font,
    wrapped), a link's visible border; check boxes and radio buttons get Off and on states with their MK mark as a
    path, text and choice fields their value in the field's DA font and quadding, push buttons their caption,
    signature fields an empty box. Text uses the form's DA font when it can encode it, else Helvetica, and is embedded
    like any font. Links, popups and annotations of no width and no height need none;
  - **fonts that aren't embedded are embedded** (`PdfAFonts`) from the installed fonts: by the PDF's name and its
    metric-compatible replacements (Helvetica → Arial → Liberation Sans, Times → Times New Roman → Liberation Serif,
    Courier → Courier New → Liberation Mono), in the style asked for, and only when the widths the PDF gives (or the
    standard font's own metrics) match the installed font's for the codes drawn. The program is a subset whose
    advances are the PDF's widths; simple fonts become symbolic TrueType fonts with a (3,0) cmap of their codes and a
    ToUnicode map, Identity-encoded Type 0 fonts CIDFontType2 with a CIDToGIDMap (CIDs through their ToUnicode map, or
    as glyph IDs for a TrueType CIDFont found by its own name). A CID font with a predefined Unicode CMap
    (`Uni*-UCS2-*`, `Uni*-UTF16-*`) becomes Identity-H / -V with its codes as CIDs, from an installed CJK font of its
    script, every code keeping the PDF's width and vertical metrics (W, W2) by the CID Adobe's CMap file gives it
    (the files PdfPig carries, found by name among its resources and checked by a test, so a PdfPig that moves them
    fails there; without one, only DW everywhere and printable ASCII). A font listed but never drawn is left as it is;
  - **TrueType fonts the PDF embedded itself are repaired** (`PdfAFontRepair`): widths that differ from the program
    go into the program's advances (the text keeps its places), encodings PDF/A forbids become a symbolic font with a
    (3,0) cmap of the glyphs the codes drew, codes and CIDs drawn that the program has no glyph for get an empty glyph
    of their width (not .notdef, 6.2.11.4.1 / 6.2.11.8), and fonts without ToUnicode get one (encoding names or the
    font's cmap). Type 1 (FontFile), CFF (Type1C), CID-keyed CFF (CIDFontType0C) and OpenType (FontFile3 /OpenType,
    TrueType or CFF outlines) programs get empty glyphs for the codes and CIDs they lack too (a code with no glyph name
    gets one through Differences), and their advances (hsbw / sbw, the CFF width, an OpenType program's hmtx) are set
    to the dictionary's widths where they differ (a glyph two codes draw with different widths keeps the first, the
    dictionary takes it for the other; a CFF width a subroutine gives is left as it is);
  - JavaScript, launch and the other forbidden actions (also in `/Next` chains, open actions, outlines), every `AA`,
    the actions of fields and widgets, XFA, `NeedAppearances`, embedded files, alternate presentations, `PresSteps`,
    `Requirements`, `Collection`, other `Perms` than UR3/DocMDP, XMP of pages and pictures; optional-content
    configurations get unique names, no `AS`, and an `Order` that lists every group; CIDFontType2 gets
    `CIDToGIDMap /Identity` when it has none; PDF 2.0 is written as 1.7.

  Saving: PDFsharp always replaces `/Metadata` with an XMP packet of its own (no `pdfaid`, dates that don't always
  match) and puts its name in the producer, and it can't be told not to (`SetPdfA` claims PDF/A-1a). So the PDF is
  saved by PDFsharp, then an **incremental update** (which PDF/A allows) writes the document information and the XMP
  packet again under their own object numbers: `pdfaid:part 2`, `conformance B`, title, author, subject, keywords,
  creator tool, producer and dates the same in both (text cleaned of what XML can't carry, so both always match),
  the trailer's `/ID` kept, `/Prev` to PDFsharp's table. Custom information entries and `Trapped` are dropped.

  It **refuses** (`pdfa.reason.*`, the PDF left as it is) a font drawn with that isn't embedded and has no installed
  match (a predefined CMap other than the Unicode ones included; the font's name goes into the notice), an annotation it
  can't draw an appearance for (text its font can't encode), XFA-only forms, PostScript
  XObjects, external stream data, LZW mixed with filters PDFsharp can't unpack, inline pictures with LZW or
  interpolation, content streams it can't read, a password-protected PDF, more than `MaxObjects` objects or more
  content tokens than `PdfFontUses` reads (`error.document_too_complex`), and more content bytes than it reads
  (`error.document_too_large`).

  **Not checked**: the document's own ICC-based colour spaces, JPEG 2000
  specifics, halftone details beyond dropping `HT`, the implementation limits (string, name and number sizes, `q`
  nesting), and content stream operators outside ISO 32000-1. Conformance is tested by an in-test checker of the
  PDF/A-2b clauses (`tests/Filee.Engines.Tests/PdfA2bChecks.cs`, numbered as veraPDF's published rule list): the file
  structure of every incremental update (cross-reference offsets, `/Prev`, object and stream syntax, stream lengths,
  the same file ID), one XMP stream with `pdfaid` 2 B of predefined schemas matching the document information,
  output intent and ICCBased profiles (header, class, colour space, required tags), device colours against the intent
  and the `Default` spaces of the resources content is drawn with, transparency groups, no encryption, JavaScript or
  LZW (inline pictures too), TrueType widths against the dictionary, symbolic/non-symbolic encodings and cmaps and
  `.notdef` for the codes drawn, ToUnicode streams, annotations, forms, actions and optional content. It runs on the
  renderer's PDFs, on PDFs the job queue converts, and on PDF/A made from existing PDFs; veraPDF isn't run.
- **sRGB profile** (`Pdf/SrgbProfile.cs`): built from the numbers of IEC 61966-2-1 rather than shipped: primaries
  and D65 adapted to D50 with the Bradford transform, the sRGB curve sampled at 1024 points shared by the three
  channels, an ICC version 2.1 display profile of about 2.3 KB with the description "sRGB IEC61966-2.1" and the
  copyright "No copyright, use freely". No one's profile file is copied, so there is no licence to carry; skcms
  (Skia) reads it as sRGB's gamut and curve.
- **Filee renderer** (`PdfPageWriter`, `PdfDocumentInfo.PdfA`): DOCX, HWP/HWPX, sheets, slides and drawings drawn by
  the renderer are written as PDF/A-2b directly: Skia's PDF/A mode, then the PDFsharp pass with `PdfAConformance` and
  `PdfAMetadata`, creator and producer "Filee". Fonts are already embedded and subset with ToUnicode maps, links get
  the print flag. Should the pass refuse, the plain PDF is written and the job queue's archivers try again.
- **Ghostscript** (`GhostscriptConverter.ConvertToPdfAAsync`), for what the built-in one refuses: `pdfwrite` with
  `-dPDFA=2 -dPDFACompatibilityPolicy=1 -sColorConversionStrategy=RGB`, after a small PostScript prelude (as
  Ghostscript's `PDFA_def.ps`) that adds the sRGB output intent; the profile is Magick.NET's sRGB, written into the
  prelude as a hex string so safe mode needn't read a file. Colours become RGB, fonts are embedded, what PDF/A forbids
  is left out (policy 1), form fields become page content, and a tagged PDF loses its tags (part B doesn't need them).
- **Annotations for Ghostscript** (`PdfPrintableAnnotations`): Ghostscript reads a copy in which visible annotations
  print, since PDF/A keeps only printing ones. PDF/A also wants an appearance stream on every annotation but links,
  popups and zero-size ones, which Ghostscript doesn't make (#1566): when a printing annotation has none, the prelude
  ends with `/PreserveAnnotTypes` set to Ghostscript's default types without that annotation's type, so annotations of
  that type are drawn into the page with their look and the rest (links included) stay annotations. This goes by type: a
  highlight with an appearance next to one without is drawn into the page too.
- **When none makes it PDF/A**: the PDF is left as it is, with `notice.pdfa_needs_ghostscript` and the built-in one's
  reason in brackets. A preset whose files are all PDFs is greyed out only when neither PDFsharp nor Ghostscript is
  among the engines.

## OpenDocument templates and flat files

An OpenDocument type comes in three forms (OpenDocument 1.3 Part 2 and Part 3): the package (`.odt`, `.ods`, `.odp`,
`.odg`), the template (`.ott`, `.ots`, `.otp`, `.otg`: the same package with the `-template` media type) and the flat
XML file (`.fodt`, `.fods`, `.fodp`, `.fodg`: one `office:document` with meta, settings, scripts, font faces, styles,
automatic styles, master styles and body, pictures as base64 `office:binary-data` and embedded objects as
`office:document`s inside `draw:object`). `OdfVariantConverter` (engine `odf-variants`, cost 2) turns each form into
the others of its type without LibreOffice and without reading the document into a model (`Odf/OdfVariants.cs`,
`Odf/OdfFlat.cs`), so macros, settings, thumbnails and everything the readers don't know stay:

- **Package ↔ template:** every part copied as it is through `DocumentPackage`, with the new media type in `mimetype`
  (first, stored) and on the manifest's root entry.
- **Package → flat file:** the parts put together; the automatic styles of `styles.xml` that have the family and name
  of one in `content.xml` are renamed (with the references in its automatic and master styles that can name a style of
  that family; an automatic style's parent is a common style and keeps its name) so both fit in one element; each
  picture, OLE object and embedded font an `xlink:href` names inside the package becomes `office:binary-data`, each
  object folder (`Object 1/`, a chart) an `office:document` with the media type from the manifest.
- **Flat file → package:** the reverse: `content.xml`, `styles.xml` (both with the automatic styles and font faces),
  `meta.xml`, `settings.xml`, a part under `Pictures/` per picture (one for a picture stored more than once, named by
  its signature: PNG, JPEG, GIF, BMP, TIFF, WebP, EMF, WMF, SVG), a part under `Fonts/` per embedded font
  (`svg:font-face-uri`), an `Object N/` folder per embedded document, and the manifest. Pictures that aren't base64
  are left out, as the readers leave them out; `office:binary-data` in an element that has no part in a package (an
  extension's) stays where it is.

The readers read every form: the ODT reader takes `.ott`, the spreadsheet reader `.ots`, the ODP / ODG reader the
templates and flat files itself; a `.fodt` or `.fods` is read as the package it splits into, in a temporary file
(`OdfVariants.AsPackage`; a template package when the flat file says it is a template), so FODT / OTT go to PDF through the Filee renderer, to DOCX, HWPX, PPTX, ODP and tables
through the writers, and FODS / OTS to PDF through sheet printing and to XLSX / CSV / TSV. The renderer and sheet
printing check a flat file as that package. Out: DOCX → ODT (ODT writer) → OTT / FODT, XLSX → ODS (spreadsheet engine)
→ OTS / FODS; the ODP writer writes OTP and FODP itself. All of it costs far less than LibreOffice's fallback, whose
FODT and template edges stay for the formats only it reads.

- **Hostile input:** a flat file is read through `SafeXml` within `DocumentLimits`' XML depth and element counts and
  at most four times what a package part may hold (256 MB, as the ODP / ODG reader reads one); a picture decodes to at
  most a part (64 MB), all pictures to at most the package size, in at most as many parts as a package may have,
  objects at most `MaxObjects` and eight deep. A package is read through `DocumentPackage` (part, package and inflate
  limits); the flat file made from it may hold at most what a flat file may be read with, so a picture used again and
  again can't make it grow without end. Sizes are refused with `error.document_too_large`, depth and counts of
  elements and objects with `error.document_too_complex`; another type's media type,
  damaged XML and encrypted packages are refused with their reason.
- Tests: `OdfVariantTests` (packages built in code by `OdtBuilder` / `OdpBuilder` / the ODS writer: round trips with
  text, pictures, styles and a chart object, the readers, routes, DOCX and PPTX conversions, hostile flat files and
  packages) and `OdfVariantFuzzTests` (mutated flat texts and spreadsheets, mutated packages turned flat).

Converting a flat file that says it is a template writes the form asked for (`.odt` a document, `.ott` a template).
Checked against Filee's own readers; not yet opened in LibreOffice by the tests.

## Mermaid flowcharts in Markdown

Code blocks marked `mermaid` that hold a flowchart are drawn by Filee itself (#2206, #1309; `Diagrams/`): no JavaScript, no
browser, nothing from the web.

- **Where**: Markdown → PDF (and pictures of its pages), DOCX, HWPX, ODT, RTF, PPTX, ODP, UDF and EPUB
  (`DocumentReaders.ReadAsync`), and → HTML (`MarkdownConverter`). The Filee renderer draws the chart's vectors with its text as
  text (`HImage.Drawing`, as SmartArt); the writers get a PNG of it at 220 dpi; the HTML page an inline `<svg>` of paths and
  `<text>`. It keeps its size, smaller only to fit 150 × 210 mm. Markup languages and TXT keep the code, and so do
  notebooks, translation and speaker notes.
- **Read** (`FlowchartParser`, after Mermaid's documentation of the syntax): `graph` / `flowchart` in all four directions; every
  bracket shape and `id@{ shape, label }`; chains and `A & B --> C & D`; solid, thick, dotted and invisible lines of any
  length, with arrow, circle, cross or no ends; labels in both ways; nested subgraphs, with a direction of their own and as
  the end of an edge; `classDef`, `class`, `:::`, `style`, `linkStyle`; `<br>`, bold, italic, underline and strikethrough, Markdown
  strings, entity codes; comments, directives and the front matter's title. Links (`click`), icons, themes and curve
  settings are passed over; the colours are Filee's unless the text sets them.
- **Laid out** (`FlowchartLayout`) in ranks, each subgraph on its own and then as one box: edges that close a circle turned
  round, places in every rank an edge passes (one as large as its label), sweeps and swaps against crossings, places by
  least squares, long edges pulled straight. Lines turn only in the gaps between ranks, so they never cross a node.
- **Stays the code block it was**: every other kind of diagram, a chart that isn't read to its end, more than 50,000
  characters, 500 nodes, 1,000 edges, 12 subgraphs inside each other or 20,000 parts, more than 10 seconds for one chart, and
  what comes after 200 charts or 30 seconds in one file.
- Tests: `MermaidFlowchartTests` (each piece of the syntax; no two boxes touch and no line crosses a node, on 150 random charts
  too; PDF, Word, HWPX, ODT, PPTX, EPUB and HTML; large, hostile and mutated charts). Compared with Mermaid's own pictures only
  by eye from its documentation: the same boxes and lines, not the same places.

## StarOffice and OpenOffice.org 1.x files

`.sxw` / `.stw` (text), `.sxc` / `.stc` (sheets), `.sxi` / `.sti` (presentations) and `.sxd` / `.std` (drawings), #2057:
what StarOffice 6 / 7 and OpenOffice.org 1.x saved before OpenDocument, which grew out of this XML. Four read-only
formats (`sxw`, `sxc`, `sxi`, `sxd`; a template has its document's format id) of the *Older formats* field, on the donuts
of ODT, ODS, ODP and ODG (settings v167). Neither LibreOffice nor Pandoc has an edge from them.

`Odf/StarOfficePackage.cs` turns the ZIP into the OpenDocument package it became and `Odf/StarOfficeXml.cs` its XML parts
into OpenDocument XML; Filee's OpenDocument readers read the result like the package of a flat file
(`OdfVariants.AsPackage`, the form `StarOffice`; the ODP / ODG reader tells such a package itself). So SXW goes wherever ODT
goes: PDF through the Filee renderer, DOCX, HWPX, RTF, PPTX, TXT, Markdown, HTML, EPUB, tables; SXC wherever ODS goes (sheet
printing, XLSX, CSV), SXI and SXD as ODP and ODG. `OdfVariantConverter` writes the translated package itself as ODT / OTT /
FODT, ODS / OTS / FODS and so on.

What the translation does, after the *OpenOffice.org XML File Format 1.0* reference and OpenDocument 1.3:

- **Namespaces** `http://openoffice.org/2000/…`, XSL-FO's and SVG's become OpenDocument's; lengths in `inch` become `in`.
- **`style:properties`**, one element with every property, is taken apart by the style's family (or by what holds it: a page
  master, a header, a list level) into `style:text-properties`, `-paragraph-`, `-table-cell-`, `-graphic-` … . Margins of a
  shape are its frame's in a text and its paragraphs' in a presentation, drawing or sheet. Underlines and strikethrough
  in one word (`bold-dot-dash`) become style, type and width; transparency becomes opacity; a page master a page layout; a
  tab's leader character a leader style; `break-inside`, `keep-with-next` and `vertical-align` take their new names and values.
- **Body**: the root's `office:class` names the element OpenDocument has inside `office:body`.
- **Text**: heading levels, ordered and unordered lists, footnotes and endnotes, tab stops, field values, a comment's or a
  change's author and date. **Tables**: cell values, formulas' prefix, `table:sub-table` (a table in a cell).
- **Frames**: a text box, picture or object with its own place and size gets a `draw:frame` around it; links to parts lose
  their `#`. **Charts** in objects: class, axis and legend names.
- Left out: macros and events, form controls, `settings.xml`, thumbnails. A chained text box isn't chained.
- **Untrusted input**: `DocumentPackage`'s limits; the parts' DTD line is passed over without being read
  (`XmlLimits.IgnoreDtd`: an entity it declares is an error where it is used); the tree is rebuilt with a stack of its own.
  Encrypted files, other media types and a sheet named `.sxw` are refused with the reason; a file that is OpenDocument
  inside is read as it is.
- Tests: `StarOfficeTests` (files built in code by `StarOfficeBuilder` with the XML OpenOffice.org 1.1 wrote, read back,
  drawn and converted, hostile and mutated ones). Not checked against files saved by the old programs, and embedded
  charts only by the names in the reference.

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
same code (`DocumentReaders`), so MHTML → DOCX / HWPX is one step and → PDF one (the Filee renderer), and TXT, Markdown, EPUB and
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
  backups work out of the box through all built-in and optional DOCX engines, DOC backups through the built-in
  [DOC reader](#doc-reader). A Word 6 / 95 document inside is left to LibreOffice, as a `.doc` of its kind is.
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
and opens the data donut.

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

## MIDI → MusicXML

The MIDI engine (`Music/MidiConverter.cs`, id `midi`, #382) reads Standard MIDI Files (`.mid`, `.midi`, SMF formats 0
and 1, plus RIFF-wrapped `RMID` containers) and writes uncompressed **MusicXML 4.0 partwise** (`.musicxml`) without
external tools or audio synthesis.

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

## Drawings (Visio, ODG)

Built in, no Visio or LibreOffice: `Drawings/DrawingConverter.cs` (id `drawing`, "Drawings (built-in)") reads a
drawing into the slide model (a slide per page) and draws it with the [slide renderer](#filee-renderer-slides): to PDF
(a page per drawing page), SVG and PNG (a file per page, `_p2`, …, with the PDF options' page range and resolution,
then the image options; a page picture over 200 million pixels is drawn at a lower resolution). Each format comes with
its reader, one line in `Drawings/DrawingFormats.cs`:

- **VSDX** (Visio 2013 and later, `Visio/`, written from [MS-VSDX]; format id `vsd`, which also covers the binary
  `.vsd`): pages in order over their background pages, with their layers (shapes on hidden layers, guides and
  non-printing shapes left out) and their size from the page sheet, scaled by the page and drawing scale; shapes with
  their transform (pin, local pin, angle, flips), Geometry sections (MoveTo, LineTo, ArcTo, EllipticalArcTo, Ellipse,
  the relative rows, NURBSTo, PolylineTo, SplineStart / SplineKnot; NoShow, NoFill and NoLine; inner sections cut
  holes), line (colour, weight, dash pattern, cap, transparency, a few basic arrowheads) and fill (solid, the 23
  two-colour patterns; gradient patterns as their foreground colour), text blocks with their Character and Paragraph
  rows, groups, connectors (the geometry they carry) and pictures (Foreign shapes: PNG, JPEG, GIF, BMP, TIFF, EMF,
  WMF). Cells, geometry and text are inherited from master shapes and style sheets; colours by index come from the
  document's colour table, fonts from its face names. Only stored values (`V`) are read; formulas aren't calculated.
- **ODG, OTG and FODG** (OpenDocument drawings, packaged, templates and flat): the [ODP / ODG reader](#odp--odg-reader).
- **XPS and OpenXPS** (`.xps`, `.oxps`, format id `xps`): not slides; the [XPS reader](#xps-and-openxps-reader) draws
  its pages straight into the page model (`DrawingFormat.ReadPages`, `IFixedPages`).
- **Excel chart templates** (`.crtx`, format id `crtx`, #1354): `ChartTemplate`, one page of Excel's default chart size
  (5 × 3 in) with the template's chart ([Charts](#charts)).
- **Interactive whiteboards and SMART Notebook** (`.iwb`, `.notebook`): [their own section](#interactive-whiteboards-iwb-smart-notebook).

### ODG output

`Drawings/DrawingConverter.Odg.cs` writes ODG without LibreOffice: `OdpWriter.WriteDrawing` is the
[ODP writer](#odp-writer) in drawing mode (`office:drawing`, the drawing media type, no notes pages, presentation
placeholders or styles), a page per slide of the model; OTG and FODG are that drawing turned into them
([forms engine](#opendocument-templates-and-flat-files)). Sources, each into the slide model:

- the drawing formats above that are read as slides (VSDX, whiteboards; ODG / OTG / FODG themselves go through the
  forms engine), with their checks;
- **SVG and SVGZ** (`Drawings/SvgDrawingReader.cs`, the whiteboards' `SvgSlideReader`): shapes, text and `data:`
  pictures stay editable, a page of the drawing's size; a file with what it doesn't draw (filters, masks, clip paths,
  markers, patterns, CSS style sheets, text on a path, linked pictures) is checked off: LibreOffice Draw where it is
  installed, else the vector engine's PDF rebuilt like a PDF page;
- **EMF and WMF**: the metafile as it is, one picture filling a page of its size (as Draw opens one);
- **mind maps**: each sheet as drawn ([Mind maps](#mind-maps)), on pages of the largest sheet's size;
- **slide decks** (PowerPoint, OpenDocument presentations) with the slide renderer's check, speaker notes left out;
- **PDF**: each page rebuilt by the [PDF slides engine](#pdf-reader) (editable text boxes, shapes, tables, pictures;
  pictures of the pages with *slides as pictures*), read back from its PPTX; slides of the first page's size. This
  edge alone isn't direct-only, so XPS, chart templates and documents reach ODG through their PDF.

Costs are the ODP writer's (8), below LibreOffice's fallback. Hostile input: the readers' limits (an SVG and an
unpacked SVGZ at most `MaxPartBytes`, `SafeXml`, `SvgSlideReader`'s limits; a metafile at most
`MetafileLimits.MaxFileBytes`) and the writer's. Tests: `OdgWriterTests` (each source built in code, read back by the
ODP / ODG reader and drawn, routes, the SVG check, hostile SVG and metafiles).

### EMF / WMF output

`Drawings/DrawingConverter.Metafile.cs` and `Drawings/DrawingMetafile.cs` write EMF and WMF without LibreOffice, with
Filee's own writers (`Metafiles/EmfWriter.cs`, `WmfWriter.cs`, written from [MS-EMF] and [MS-WMF]), from the same
sources as the drawing engine's other outputs: SVG / SVGZ (checked off to LibreOffice Draw like ODG output), the
slide-model drawing formats with their checks (VSDX, ODG / OTG / FODG, whiteboards) and mind maps. A file per page
(`_p1`, …) within the PDF options' page range; costs are the ODP writer's (8), direct only.

- **Size**: the drawing's size. EMF: a 1440 dpi reference device (1/20 point per unit), the picture frame in 0.01 mm;
  WMF: a placeable header, 1440 units per inch up to 22 inches a side, fewer for larger drawings so coordinates fit 16
  bits. Word, PowerPoint and LibreOffice insert them at the SVG's size.
- **Shapes**: EMF path brackets (lines, Béziers, closed figures, fill rules); WMF polygons (curves flattened, clips
  applied to the geometry). Pens with width, dashes, caps, joins and miter limit where the transform keeps the line's
  form (in WMF only round lines without dashes: GDI draws wide WMF pens no other way); other lines as their filled
  outline; arrowheads as the slide renderer draws them.
- **Fills**: solid; an axis-aligned linear gradient as an EMF GradientFill, other gradients as bands of solid colour
  drawn over each other (no seams in smoothing renderers); pictures as StretchDIBits (WMF StretchDIB), clipped to the
  shape. What has no metafile form (charts, tables, pattern fills, tiled or recoloured pictures, metafile pictures,
  shapes and groups with effects or in 3D) is
  the slide renderer's drawing as a picture at 288 dpi, its text still text.
- **Opacity**: EMF through AlphaBlend (a translucent fill is one pixel of its colour stretched over the shape at its
  opacity, clipped to it; translucent gradients and pictures with alpha are bitmaps). No EMF+: it would only repeat
  every drawing as a second copy. WMF has no alpha: translucent colours are mixed with white, pictures keep their
  opaque pixels through a mask.
- **Text**: laid out by the slide renderer, written as text where the glyphs stand one to one for the characters:
  EMF ExtTextOutW (Unicode, the font's face name, size, weight, italic, colour, each character's advance); WMF
  ExtTextOut in the first ANSI code page that holds the run (Western, Korean, Japanese, Chinese, Cyrillic, …), upright
  or turned. Shaped scripts (Arabic, Hebrew, Indic), squeezed text and, in WMF, clipped or skewed text or text no code
  page holds are written as glyph outlines.
- **Hostile input**: the readers' limits, and the writers stop at what the metafile renderer reads
  (`MetafileLimits`: records, file bytes, bitmap pixels) with `error.document_too_complex` / `_too_large`.
- Tests: `MetafileWriterTests` (SVG built in code → EMF / WMF read back by the metafile renderer at a few pixels and
  against the slide renderer's picture, record-level checks of headers, sizes, end record and object tables, text and
  its fallbacks, routes, limits). Windows' own GDI (`PlayEnhMetaFile`) and GDI+ play the files.

#### EMF ↔ WMF

`Metafiles/MetafileReplay.cs` plays one metafile's records ([renderer](#emf--wmf-renderer)) into the other format's
writer: `GdiPlayer` hands it each drawing instead of drawing on a canvas.

- **As it is:** fills, lines, gradient rectangles, clip regions, bitmaps with their pixels, and text in the font the file
  names (installed here or not), each character where the file puts it. A window, viewport or world transform is worked
  into the coordinates. A mask ANDed in and the picture ORed or XORed over it (how WMF draws a picture with transparent
  parts) is one picture with alpha in an EMF.
- **As pictures, at 288 dpi:** hatched and pattern brushes, gradient triangles, blits through a brush. An operation on what
  is under it (XOR pens, inverting, other ANDs and ORs) is a picture of the page after it, over the area it touches.
- **As outlines:** glyph numbers (`ETO_GLYPH_INDEX`), and the text the writers don't take (above).
- **Lost:** in a WMF, curves (polygons), Unicode text no code page holds (outlines) and translucency (mixed with white); in
  both, EMF+ records, comments and palettes. An EMF with only EMF+ records is checked off to LibreOffice Draw, and refused
  without it.
- **Hostile input:** `MetafileLimits` for what is read and for what is written. Path operations in a WMF (it has no clip
  paths) take 100 points and a million in squares per file; what is past that goes as a picture. Clips that are rectangles
  are cut in linear time.
- Tests: `MetafileReplayTests` (metafiles built record by record, both files drawn and compared) and `MetafileFuzzTests`.
  Not played by Windows' own GDI in these tests.

Its edges are `Checked` (`ICapabilityCheck`): a format's check names what its reader doesn't draw, and such a file
takes the route it would take without this engine, LibreOffice Draw. That is a binary `.vsd` (Visio 2003–2010, a
compound file: "binary Visio (VSD)") and an ODG with what the ODF reader names (charts, OLE objects, 3D, …). Without
LibreOffice the drawing engine's route is the only one left, and the VSDX reader refuses a binary `.vsd` with
`error.vsd_needs_libreoffice` ("Old binary Visio drawings (.vsd) are converted by LibreOffice. Install it in Settings →
Engines, or save the drawing as VSDX in Visio"). Neither engine is in the priority list, so both pay its penalty, and
the drawing engine wins the tie with LibreOffice's Draw edges as it is registered first.

- **Hostile input:** parts through `DocumentPackage`; `DocumentBudget` for shapes (counted every time one is drawn,
  a background page's shapes once per page on it), paragraphs and group nesting; pages up to `MaxPages`; master, style
  and background page chains up to 32 levels with loops cut; sections, rows and NURBS / polyline points capped for the
  whole drawing; numbers clamped and finite; pictures within `MaxPartBytes` and `MaxPicturePixels`. Refusals are
  `error.document_too_complex`, or `error.document_too_large` for pages and sizes. `VisioFuzzTests` and `OdfDrawFuzzTests` fuzz the readers, their checks and the
  renderer together.
- Tests: `VisioTests` (drawings built in code by `VsdxBuilder`, checked as model values and as pixels at 72 dpi),
  `OdfDrawTests`, `DrawingConverterTests`.

Not yet (VSDX): theme colours and effects stored as "Themed" (the inherited or default value is used), FillGradient
sections, shadows, rounding, the full arrowhead table, text backgrounds, formulas beyond stored values, and `.vsdm` /
`.vssx` / `.vstx`. The slide model has one size per deck, so pages of other sizes sit at the top left of the largest
page's size. Checked against drawings built from the specification, not against files Visio saved.

## Interactive whiteboards (IWB, SMART Notebook)

Built in (#1665), in `Whiteboard/`, read by the drawing engine (`DrawingFormats`, a slide per page) into the slide
model, so they become **PDF, SVG and PNG** (JPG and the other pictures from PNG) like the other drawings, and, through
`DrawingFormat.ReadSlides`, **ODP** (OdpWriter) and **PPTX, PPSX, POTX** and their macro-enabled kinds
([PptxDeckWriter](#decks-as-pptx)), shapes and text to edit in both. These edges are DirectOnly at the ODP writer's cost
(8). Presentations donut; settings v165 teaches existing libraries `.iwb` and `.notebook`.

For PowerPoint's formats the pages are read to be edited (`editable`): what an IWB file shows on every page and its
background are the slide master; a turned rectangle, ellipse, polygon or path is that shape and a turn, a rounded
rectangle or an ellipse PowerPoint's preset; the lines of one text element, each a `tspan` of its own set under the last,
are the paragraphs of one text box, as far apart as the board has them; links (`a`) to web and mail addresses and to other
pages of an IWB file, and an element's `desc` or `title` as its description, stay. The text is not a title or outline
placeholder: a whiteboard doesn't say which it is.


- **IWB** (`.iwb`, format id `iwb`; the Interactive Whiteboard Common File Format, IEC 62874, first published by
  Becta; SMART Notebook, ActivInspire and OpenBoard export it), `IwbReader`: a ZIP whose `content.xml` holds an `iwb`
  root with one `svg` (SVG Tiny 1.2 with SVG 1.2's `pageSet` / `page`, also written `pageset`) and `iwb:element`
  entries by id; elements marked `invisible="true"` aren't drawn. Each page of the pageSet is a slide (without one,
  the svg is one page); what the svg holds outside the pageSet is drawn on every page first. Slide size: the svg's
  width and height, else its viewBox (pixels at 96 dpi; 1024 × 768 when it names none), its viewBox fitted onto it; a
  page's own viewBox is fitted onto that size; `viewport-fill` is the background.
- **SMART Notebook** (`.notebook`, format id `notebook`), `SmartNotebookReader`: the same kind of ZIP with a page per
  SVG file (`page0.svg`, ...), in `imsmanifest.xml`'s order (by number without one); the deck takes the first page's
  size. Written from the packages SMART Notebook 10 and later save (SMART publishes no specification); not checked
  against a file SMART saved.
- **SVG** (`SvgSlideReader`, `SvgStyle`; Svg.Skia reads neither pageSet nor textArea, and the slide model keeps the
  shapes editable in ODP): svg (nested, viewBox, preserveAspectRatio), g / a (several drawn things become a group),
  switch, use (loops cut), rect (rounded), circle, ellipse, line, polyline, polygon, path, with their transforms
  baked into the outlines (turned, skewed, mirrored shapes keep their form); fill and stroke (colours, currentColor,
  opacities, fill-rule, width, dashes, caps, joins), linear and radial gradients (stops through xlink:href; a linear
  gradient turned with its shape; a radial one as an ellipse over the box from its centre); text / tspan (a text box
  per positioned run at its baseline, text-anchor, unwrapped, turned with its transform), textArea / tbreak (wrapped
  at its width, text-align, display-align), foreignObject XHTML text (paragraphs, line breaks, inline CSS); font
  family, size, weight, style, underline and line-through per run. Pictures: PNG, JPEG, GIF, BMP, WebP, EMF, WMF (what
  the slide renderer decodes), from the package or `data:` URIs, fitted by preserveAspectRatio (meet, slice, none); an SVG picture
  is read as more of the drawing (gzip too, a DOCTYPE without an internal subset dropped, nested 8 deep at most).
- **Left out**, named in the file's result (`SlideDeck.LeftOut` → `notice.renderer_left_out`): video ("videos"),
  audio, animation and foreignObject without text ("embedded objects"), pictures that can't be decoded or aren't in the
  package ("pictures"). Not drawn: filters, masks, clip paths, markers, patterns, CSS style sheets (`style=""` and
  presentation attributes are read), per-glyph positions (x / y lists beyond the first), text on a path's curve.
  Text widths for `text-anchor` and turning are estimated (0.55 em a character), baselines placed with Arial's ascent.
- **Hostile input:** the package through `DocumentPackage` (entries, part and package sizes, inflate ratio); hrefs are
  only names inside the package, resolved against their SVG's folder and never above the top (no URLs, `file:` or
  local paths); XML through SafeXml (no DTD, depth and element limits for all parts together); elements followed at
  most 256 deep, 50,000 uses followed, 2 million visited (each use expansion again), 10 million outline points, the document budget's
  objects and paragraphs, pages up to `MaxPages`; numbers clamped and finite, boxes beyond 1,000,000 pt dropped;
  pictures within `MaxPartBytes` and `MaxPicturePixels`; cancellation checked per element. Refusals are
  `error.document_too_complex`, or `error.document_too_large` for pages and sizes. `IwbFuzzTests` fuzzes the reader with the renderer, the PDF, the ODP writer and the PPTX writer.
- Tests: `IwbTests` (files built in code by `IwbBuilder`, checked as model values and as pixels at 96 dpi; PPTX validated with the Open XML
  SDK and compared with the board as pictures),
  `IwbSettingsTests`. **No real IWB or SMART Notebook file was tried** (#1665 has none attached).

## XPS and OpenXPS reader

Built in (#613), in `Xps/`, written from the XPS 1.0 specification and ECMA-388 (OpenXPS); both namespaces are read.
The [drawing engine](#drawings-visio-odg) converts `.xps` and `.oxps` (one format, id `xps`, documents donut) to PDF,
SVG and PNG, page by page: `XpsDocument` reads the package's page list once and each page when it is drawn
(`XpsPageReader` → `XpsPageWriter` → the page model `PageContent`), so pictures of a few pages don't read the rest.
PDF goes through `PdfPageWriter` (fonts subset, text mapped), PNG through `PageContent.Render`, SVG through the slide
output's SVG writer.

- **Package:** the fixed representation relationship of either spec (else the `.fdseq` part), its FixedDocuments and
  their PageContent list, LinkTargets, the title from the core properties. Part names are URIs (`%20`), resolved
  against the referring part and never outside the package; interleaved parts (`[0].piece` … `[n].last.piece`) are
  joined, and one with a gap is damage.
- **Elements:** Canvas, Path and Glyphs with RenderTransform, Clip, Opacity, OpacityMask (a DstIn layer),
  `RenderOptions.EdgeMode`, `FixedPage.NavigateUri` (URL links and links to link targets, which become named
  destinations), properties as attributes or property elements, `{StaticResource}` from FixedPage and Canvas
  resources (inline or a remote ResourceDictionary part), markup compatibility's AlternateContent (Fallback, else the
  first Choice).
- **Geometry:** the abbreviated syntax (F, M, L, H, V, C, Q, S, A, Z, relative forms) and PathGeometry with PathFigure
  (IsFilled, IsClosed), PolyLine, PolyBezier, PolyQuadraticBezier and Arc segments (IsStroked), with its Transform.
  Strokes: thickness, joins, miter limit, dash arrays and offsets, and flat, round, square and triangle caps, each end
  its own (Skia's cap when both ends share a flat, round or square one, else caps joined to a flat-ended outline).
- **Brushes:** SolidColorBrush (`#RRGGBB`, `#AARRGGBB`, scRGB, ContextColor through its grey, RGB or CMYK ICC profile,
  sampled once into a lattice by ImageMagick's Little CMS, through an N-channel (2CLR–8CLR, lut8 / lut16 / lutAtoB) or
  Named Color profile read by Filee (`XpsIccTransform`: named colours' PCS values, tints diluted towards white, inks
  multiplied), else by ECMA-388's rules for a colour without one),
  LinearGradientBrush and RadialGradientBrush (spread methods, stops outside 0–1 cut there), ImageBrush (PNG, JPEG,
  GIF, BMP by Skia, TIFF by ImageMagick, JPEG XR / HD Photo by Filee's own decoder, `JpegXr/`, written from ITU-T
  T.832; sized by the picture's resolution, 96 dpi when it has none; its own ICC profile, or a ColorConvertedBitmap's,
  brings it into sRGB; `TileMode` none draws the picture as it is, so a PDF keeps the JPEG) and VisualBrush (untiled:
  drawn as vector; tiled: tile by tile as vectors, flipped as TileMode says, up to 4,096 tiles and 100,000 elements,
  else one tile drawn into a picture of at most 1,024 pixels a side and repeated).
- **Glyphs:** embedded fonts, obfuscated `.odttf` ones restored (the first 32 bytes XORed with the GUID of the part
  name) and read by Filee's SFNT parser before Skia sees them; `Indices` (glyph, advance, offsets, cluster maps),
  `UnicodeString` (with the `{}` escape), BidiLevel (odd: right to left), IsSideways (each glyph turned about its top
  centre, vertical advances from vmtx or the OS/2 ascender and descender; still text in the PDF), StyleSimulations
  (bold and italic drawn synthetically; emboldened glyphs' own advances 2 % of the em wider, italics skewed by 20°,
  sideways ones about their top centre, M5.13 / M5.14), FontRenderingEmSize, OriginX / OriginY. A run with a solid colour whose clips are rectangles is a
  glyph item of the page model (the PDF writer subsets its font and maps its text); others are drawn by
  `XpsPainter` as text blobs of the whole font. A run whose font is missing or damaged (also: its glyphs can't be
  subset for the PDF) draws its text with an installed font.
- **Left out and named in the file's result** (`notice.renderer_left_out` with `.pictures` and `.fonts`): pictures
  that are damaged or too large, and embedded fonts that are missing or damaged (their runs drawn with another font).
  Not drawn: scRGB gradients interpolate in sRGB; print tickets, signatures, document structure and story fragments
  aren't read.
- **Hostile input:** parts through `DocumentPackage` (`DocumentLimits`: part and package sizes counted while
  unpacking, inflate ratio, XML depth and elements, joined pieces included); `XpsLimits`: pages (`MaxPages`), canvas
  and visual brush nesting (64, which also ends a visual brush that draws itself), elements (2 million), points of all
  paths and glyphs (40 million), one path's data (32 M characters), dash patterns (1,024 entries, longer ones are
  drawn solid), page sides cut at 200 inches; pictures within `MaxPartBytes` and `MaxPicturePixels` (read from the
  header before decoding; a JPEG XR picture also within 2^27 samples and the bits its size needs); ICC profiles
  within 4 MB, 64 per document (`XpsLimits.MaxProfileBytes`, `MaxProfiles`). Refusals are
  `error.document_too_complex`. `XpsFuzzTests` fuzzes the reader and the drawing together, `JpegXrFuzzTests` the
  JPEG XR decoder.
- Tests: `XpsTests` (packages built in code by `XpsBuilder`, checked as pixels at 96 dpi, one pixel per XPS unit, and
  as PDF text), `JpegXrDecoderTests` (pictures of Windows' own encoder in every overlap mode, 4:2:0 / 4:2:2 / 4:4:4,
  spatial and frequency order, tiles, planar and interleaved alpha, compared with Windows' decoding: exact except the
  chroma upsampling the spec leaves open), `XpsSettingsTests` (settings v155: existing documents donuts learn `.xps` and `.oxps`). Compared by eye
  with WPF's own rendering of documents its XPS writer saved (text in Latin, Korean, Japanese, Arabic and Hebrew,
  gradients, pictures at 96 and 192 dpi, dashes, transparency, clips, tiled image and visual brushes, opacity masks).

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
  `UnitScaleFactor` (centimetres per unit, 1 when missing). There is no preset option for another unit.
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
HWPX (and HWP, whose records the [HWP reader](#hwp-reader) writes out as HWPX first) can be written as DOCX, HTML or
EPUB without Hancom Office or LibreOffice. It reads files saved by 한글, by rhwp's `export-hwpx` (which made Filee's HWP →
HWPX up to 2.x) and by Filee itself:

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
  ellipses, lines, connectors, polygons, curves and arcs with outline and solid / gradient fill, text boxes
  (`hp:drawText`), groups.

Charts (`hp:chart`, whose `chartIDRef` names an OOXML chart part in the package; 한글 writes it in the `ooxmlchart`
case of an `hp:switch` with the OLE object in `hp:default`) are drawn by the [chart drawer](#charts) as a picture that
carries the chart; a chart part it doesn't draw (or that is missing or damaged) falls back to that OLE object.

Not kept (the model has no place for them; skipped and counted by the `Read(path, media, skipped)` overload):
OLE objects, charts the chart drawer doesn't draw, video, form controls, text art (its text is kept),
master pages, memos, character ratio, relative size and offset, paragraph borders, picture cropping and rotation.
Password-protected (encrypted) HWPX and DRM-wrapped files stop with a clear error.

Read for layout (the PDF), form controls are boxes with what they hold (`HwpxReader.Forms.cs`), in a group too: a list
box the rows its height shows, from `topIdx` on, the chosen one on grey; a scroll bar its two buttons and a thumb after
`min`, `max`, `page` and `value`. How 한글 prints these two wasn't compared.

**Limits.** Untrusted documents must not hang, exhaust the memory or crash Filee. The HWPX, DOCX, ODT, OFD and
HWP 5.0 readers and the layout engine share `Documents/DocumentLimits.cs`; a document that passes one stops with
`error.document_too_complex` and says which:

- the package (`Documents/DocumentPackage.cs`): at most 100,000 parts; a part may unpack to 64 MB, all parts together
  to 1 GB, counted while they unpack (a ZIP header can understate a size), and a part over 4 MB to no more than 200
  times its packed size; parts are found by name inside the package only, and extracted pictures get names Filee
  makes (`hwpx-media-1.png`), never the part's;
- XML (`Infrastructure/SafeXml.cs`, also used for KML and GPX): no DTD and no resolver, so no entity expands and
  nothing outside the package is read; at most 512 levels deep and 5,000,000 elements in a package;
- the document (`Documents/DocumentBudget.cs`): tables in tables, text boxes, notes, groups and fields nest at most 32
  levels; at most 1,000,000 paragraphs and 200,000 tables, pictures and drawing objects; table columns, spans and
  row spans are cut to the table (at most 16,384 columns); Word style chains are followed 20 styles deep;
- pictures (`Documents/PictureSize.cs`): one whose PNG, JPEG, GIF, BMP or WebP header claims more than
  16,384 × 16,384 pixels is left out before anything decodes it;
- layout (`Documents/LayoutGuard.cs`, for the layout engine): at most 20,000 pages, 64 empty pages in a row, ten minutes;
  cancellation and the time are checked per paragraph, and an object larger than the page is clipped and placed.

Embedded fonts (DOCX `word/fonts`, HWPX font files) are not read, OFD's only for its [pages](#ofd-pages-pdf-and-pictures); a reader that uses them must pass them
through Filee's SFNT parser (`Fonts/SfntFont.cs`) first. `DocumentHostileInputTests` holds ZIP bombs, deep nesting,
DTDs and huge pictures; `DocumentFuzzTests` changes packages written in code at random (attributes set to extreme
values, elements removed, repeated, renamed or nested, text and bytes damaged) and allows a reader only to read a
file or refuse it with `InvalidDataException` / `ConversionRefusedException`. It runs briefly with every test run and
for a few minutes per reader every night (`.github/workflows/fuzz.yml`); `FILEE_FUZZ_SEED` repeats a run.

## HWP reader

`Hwp/Binary` reads HWP 5.0 (binary 한글) documents without Hancom Office, written from Hancom's published
"한글 문서 파일 형식 5.0" document and checked against the HWPX 한글 itself saves for the same file. It does not map
HWP onto the document model itself: the records are written out as the OWPML package 한글 saves (`HwpToHwpx`), and
`HwpxReader` reads that, so both 한글 formats share every mapping, the stored line layout included. The same package
is Filee's HWP → HWPX conversion: the HWPX writer's `hwp → hwpx` edge costs 4. HWP → DOCX, HTML, EPUB and Markdown go
through the document model like any other format; HWP → PDF takes the Filee renderer.

- `Documents/CompoundFile.cs`: a read-only compound file (CFB) reader of Filee's own, shared with the
  [DOC reader](#doc-reader). Every sector number is checked against the file, every chain is walked at most once per
  sector and must be as long as its stream says, the directory tree is walked with a stack and visits each entry once,
  and stream sizes count against the package limits (a stream up to 64 MB, all of them 1 GB).
- `HwpFile.cs`: the FileHeader (signature, version, flags) and the streams, unpacked with raw deflate when the document
  is compressed (counted while they inflate, with the ZIP packages' ratio limit), split into records (tag, level,
  size; a record longer than its stream is damage). Password, DRM and certificate-encrypted documents, distribution
  documents (배포용, text in `ViewText`) and HWP 3.x files (not compound files) stop with a message; nothing is ever
  decrypted. An `.hwp` that is an HWPX package is read as HWPX. The title comes from `\005HwpSummaryInformation`.
- `HwpToHwpx.Header.cs`: DocInfo → `header.xml`: fonts per language (FACE_NAME counted by ID_MAPPINGS), border
  fills with their solid, gradient and picture fills, character shapes, tab definitions, numberings (7 levels, 10 in
  5.1 files; older files get 한글's three empty extra levels), bullets, paragraph shapes and styles. Paragraph margins,
  spacing and tab positions are stored doubled: `hp:case` gets the true value, `hp:default` the stored one, as 한글
  writes them.
- `HwpToHwpx.Body.cs`: paragraphs (text with its character, inline and extended controls, character shape runs,
  highlighter ranges, line segments copied field by field), section definitions with page, note shapes, page borders
  and master pages (separate parts like 한글's), columns, headers and footers, footnotes and endnotes, auto numbers,
  new numbers, page hiding and page number position, bookmarks, index marks, hidden comments, fields (`%hlk` and the
  others, with their command and name), 덧말 and 글자 겹침.
- `HwpToHwpx.Forms.cs`: form controls (push button, check box, radio button, combo box, edit box). The record under the
  control (tag 91) isn't in Hancom's document: the kind (`+pbt`, `+cbt`, `+rbt`, `+cob`, `+edt`) twice, the length of a text
  and the text, items like `TabOrder:int:1 ` in sets that say their length (`FormProperties.cs`). The layout was read off
  files another program wrote and agrees with the form templates 한글 comes with (nearly 900 controls of these five
  kinds). None of them has a list box or a scroll bar, and none of their combo boxes a list, so how HWP stores those is
  not known here: a control of another kind is counted as left out.
- `HwpToHwpx.Objects.cs`: tables (cells with spans, sizes, margins and borders, captions), drawing objects (lines,
  rectangles, ellipses, arcs, polygons, curves, text boxes, groups, 글맵시) with outline, fill and transformation
  matrices, pictures from `BinData` (crop against their original size), equations (script, size, colour, baseline)
  and OLE objects (kept in the package; the model leaves them out).

Where 한글's files differ from Hancom's document, what 한글 writes wins: border, outline and tab leader line types
count "none" first and dotted (2) before dashed (3); polygon, curve and rectangle points are interleaved (x, y)
pairs; a list header holds a 4-byte paragraph count; the note separator's length takes 4 bytes; a picture's original
size follows its effects; the newest paragraph shapes add the outline level (for ten levels) at the end. Files written
by rhwp (which made Filee's HWPX → HWP up to 2.x) are read too: its note shape layout, line spacing kinds kept only in the
older field, and pictures stored undeflated in a compressed file; its stored line layout is rhwp's estimate, so the
package marks it estimated
(`FileeLineSegments`) and the layout engine lays such paragraphs out itself.

Measured against the HWPX 한글 saves for the same document (the document model of both, read for layout): the 41
HWP files of the hwplib samples read the same apart from titles 한글 makes up for files without summary information
(it takes the first text) and a summary field whose stored result 한글 drops; 45 of 46 HWP files 한글 saved from HWPX
documents (the other is a distribution document, refused) and the 24 documents of the render feature matrix read the
same. The stored line layout differs only where 한글's own files leave it out: HWP files saved before 한글 laid the
document out (no PARA_LINE_SEG), and HWPX exports of files other programs edited, where 한글 drops what it considers
stale. `HwpReaderTests` reads HWP files made from HWPX written in code into the model of their source;
`DocumentHostileInputTests` and `DocumentFuzzTests` hold the hostile compound files and records.

Not read yet: charts without an OLE object, video and form objects (counted for the renderer's note), memos, change
tracking and the extended master pages (last page, any page) at a section's end. HWP → PDF takes the Filee renderer
(`HwpReader.ReadForLayout`). Video and form objects are not written into the
package; `HwpToHwpx.Write` returns their number, so the renderer's check and its note have them.

The format document asks that products made with it say so: "본 제품은 한글과컴퓨터의 한/글 문서 파일(.hwp) 공개 문서를
참고하여 개발하였습니다." (already in `HwpxReader.Header.cs`).


## HWP writer

`Hwp/Binary/HwpxToHwp*.cs` writes HWP 5.0 files without Hancom Office. It is the inverse of the
[HWP reader](#hwp-reader): the reader writes an HWP's records out as the HWPX package 한글 saves, the writer turns an
HWPX package (written by the HWPX writer, or saved by 한글) back into those records, field by field. So HWPX → HWP keeps
what the document model can't hold (stored line layouts, master pages, drawing objects the model leaves out), and
anything → HWP is anything → HWPX writer → HWP writer. Writing from the package rather than from the document model was
chosen because the package is the one form both 한글 formats share in Filee: every mapping already exists, in one
direction, in `HwpToHwpx`, and an HWPX that 한글 saved goes to HWP without losing what the model drops.

- `CompoundFileWriter.cs`: the compound file (CFB version 3, 512-byte sectors, as 한글 saves): streams under 4096
  bytes in 64-byte mini sectors, larger ones in regular sectors, the FAT's sectors listed in the header (109) and in
  DIFAT sectors beyond that, and each storage's members as a red-black tree in CFB's name order.
- `HwpxToHwp.cs`: the streams 한글 writes: `FileHeader` (version 5.1.1.0, compressed), `DocInfo`, one
  `BodyText/SectionN` per section part, `BinData` (pictures from the package, compressed), `\005HwpSummaryInformation`
  (the title), `PrvText` and `PrvImage` (the package's preview), `DocOptions/_LinkDoc` and `Scripts`. Compressed
  streams are raw deflate followed by the CRC-32 and length of what they hold, as in 한글's files.
- `HwpxToHwp.Header.cs`: `header.xml` → DocInfo: fonts per language, border fills (solid, gradient and picture fills),
  character shapes, tab definitions, numberings (ten levels), bullets, paragraph shapes, styles, memo shapes,
  compatibility and change-tracking settings. Ids are mapped onto record numbers in id order, so a package with gaps
  in its ids still refers to the right items.
- `HwpxToHwp.Body.cs`: paragraphs (text with its character, inline and extended controls, character shape runs,
  highlighter ranges, line segments), section definitions with page, note shapes, page borders and master pages,
  columns, headers and footers, notes, numbers, page controls, bookmarks, index marks, hidden comments, fields, 덧말
  and 글자 겹침.
- `HwpxToHwp.Objects.cs`: tables, drawing objects (lines, rectangles, ellipses, arcs, polygons, curves, connectors,
  text boxes, groups, 글맵시, OLE objects), pictures and equations.
- `HwpxToHwp.Forms.cs`: form controls, the inverse of the above; list boxes, scroll bars and a combo box's list are not
  written (see there).

Values 한글 writes and the HWPX doesn't hold come from the HWP 한글 saves for the same HWPX: the last paragraph of a list
is marked in its character count, a paragraph of nothing but its end has no text record, a tab control is filled with
spaces, a field end keeps the field's id without its `%`, list headers hold a four-byte paragraph count, cells repeat
their width after the border fill, the paragraph shape's second attribute word has bit 3 set, a border fill's
diagonal counts line types without "none". Stored line layouts are copied, their text positions moved past what is
left out (tracked deleted text, charts and other objects the writer doesn't write); a package that marks its lines as
an estimate (`FileeLineSegments`) gets none, and 한글 lays such paragraphs out itself, as it does for the HWP files it
saves without layout. The tab kind is stored as HWPX numbers it (1 = left), which also corrected the HWP reader.

The writer's edge (`hwpx → hwp` in the HWPX writer engine) costs 4, like `hwp → hwpx`. No other engine writes HWP.

`HwpWriterTests` writes the rich DOCX, the 24 render feature documents and a hand-made 한글-style package (stored
lines, a group, a caption, an OLE object, fields, notes, 덧말, 글자 겹침, tracked changes) as HWP and reads them
back with the HWP reader into the model of their HWPX (read and read for layout); HWP → HWPX → HWP gives the records
back; another program that reads HWP opens every file where the tests have it (`Rhwp.cs` in the test project). The
compound file writer is checked with streams on both sides of the mini stream cutoff, a directory of several sectors and a 20 MB stream that needs DIFAT sectors.

## HWP text, Markdown and HTML

`Hwp/HwpTextConverter.cs` (engine id `hwp-text`) writes HWP and HWPX as plain text, Markdown or one HTML page with
managed code only, so it works on every platform Filee runs on (Windows, Linux and macOS, x64 and ARM64). The
[HWP reader](#hwp-reader) or [HWPX reader](#hwpx-reader) reads the document model (with their limits for hostile
files); the e-book writers write it out:

- **TXT** (`PlainTextWriter`, UTF-8 with a byte order mark): paragraphs separated by an empty line; list items with the
  number or bullet 한글 shows ("1.", "가)", "●") and a tab after it, indented by level; table rows as tab-separated
  cells; a text box on lines of its own; footnotes and endnotes as `[1]` with their text after a `----` line at the
  end; equations as their script. Headers and footers are left out, as are tracked deletions; a page number field in
  the text writes the page counted from the sections and page breaks (plain text has no pages to lay out).
- **Markdown** (`MarkdownWriter`): headings (outline paragraphs and heading styles), bold / italic / strikeout /
  super- and subscript, lists (numbered ones as `1.`, nested by level), pipe tables, links, footnotes (`[^1]`), and
  pictures in a `<name>_files` folder next to the Markdown file (`MarkdownPictures`: `img0001.png`, formats editors
  don't show become PNG or JPEG). No title block: the text starts with the document. *Leave out pictures* (the
  preset's document options) leaves every picture out and makes no folder.
- **HTML** (`XhtmlWriter`): one page with the embedded style sheet, pictures inlined as `data:` URIs, the title from
  the document's summary (else its first heading, else the file name) and the language guessed from its text.

The edges cost what Unhwp's did (TXT and Markdown 10, HTML 14) and the engine took Unhwp's place in the engine order
(settings schema 200 renames `unhwp` to `hwp-text`), so every route keeps its cost.

**RTF, Word and ODT → TXT** (#1204) go through the same engine: the RTF, DOCX, [DOC](#doc-reader) and
ODT readers read the document model and `PlainTextWriter.WriteLines` writes it as Word and LibreOffice save plain
text. Each paragraph and each line break is a line, an empty paragraph an empty line (a paragraph that holds only a
page break too), and the text's own leading spaces, runs of spaces and tabs stay; the paragraph's indentation isn't
added. A list number or bullet is followed by a tab, or by the space or nothing a Word list level asks for (`w:suff`),
as Word and LibreOffice write it. Table rows are tab-separated cells (a table in a cell joins the cell's text), notes
come at the end as above. A PAGE or NUMPAGES field writes the number the file showed when it was saved (Word's field
result, the text of ODT's `text:page-number`, RTF's `\fldrslt`), else the count from the page breaks. These edges are
direct only (a TXT step in another route would lose the formatting) and cost 15: with any engine order's penalty
(0 to 9) that stays below LibreOffice's fallback edge (25), so they win wherever LibreOffice stands in the list. The DOC reader checks each file: a Word 6.0 / 95 file
goes to LibreOffice. Without them the cheapest route went through the Filee renderer's PDF and its text, which
wrapped long lines and lost the indentation and the empty lines.

**RTF, Word and ODT → Markdown** take the same one step (also cost 15, direct only) with `MarkdownWriter`, as HWP
does: equations come out as TeX math (`$…$`, `$$…$$` for one alone on its line, also when tabs centre it). The route
before went through the HWPX writer, which gave the equations back as 한글 equation script, or through Pandoc.

Unhwp (a native Rust library through NuGet) did this before. It needed the Visual C++ runtime next to Filee.exe and
had no Linux or Windows ARM64 build of its own (Filee built one, #236). Measured before it was removed,
on the 30 documents generated in code by the tests (the rich DOCX of `DocumentFuzzTests` written as HWPX, the 24
documents of the render feature matrix, the hand-made 한글-style package of `HwpxReaderTests`, a text and a Markdown
document written as HWPX, and three HWP files built by `HwpBuilder`):

- the text equals Unhwp's (whitespace-normalised) for 22 of them, among them all three HWP files, every script (Korean,
  Chinese, Japanese, Arabic, Hebrew, Hindi, Gujarati, Thai, Lao, Khmer, Myanmar, mixed right-to-left), tables, tabs,
  columns and line spacing;
- for 27, all of Unhwp's text is in Filee's in the same order (counted per character, without whitespace); Filee adds
  what Unhwp leaves out: list numbers and bullets, equations, note markers and the text after a text box in the
  same paragraph;
- the other three lose only text Filee leaves out on purpose: headers, footers and page numbers (Unhwp writes the
  footer once, and an automatic page number as "- -"), the deleted text of tracked changes, and notes moved from where
  they are referenced to the end. In one of them Unhwp skipped the body text of the first page, which Filee keeps.

Unhwp's Markdown had no lists (items became plain paragraphs, the second level a `#` heading) and made headings of
endnotes; Filee's keeps the headings, lists, tables and pictures of the document.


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
- **AZW3 and MOBI output** (`Ebooks/Mobi/MobiWriter.cs`, `MobiIndexWriter.cs`, from the same format description):
  the chapters are the XHTML the EPUB writer makes. **AZW3** is KF8: each chapter is a skeleton (the page without the
  inside of `<body aid="0">`) and fragments of about 8 KB cut between top-level elements, listed in the SKEL and FRAG
  indexes; links become `kindle:pos:fid:…:off:…`, pictures `kindle:embed:…` (JPEG, PNG; others converted), the style
  sheet is flow 1 in the FDST record; the NCX index holds the two highest heading levels, nested; EXTH has title,
  authors, publisher, description, language, cover and a 330-pixel thumbnail, document type EBOK. **MOBI** is the
  same KF8 part behind a MOBI 6 part for Kindles and apps from before 2011 (one HTML document with
  `<mbp:pagebreak/>`, `filepos=` links, `recindex` pictures, a contents page the guide points at), joined by a
  BOUNDARY record and EXTH 121, the way KindleGen made .mobi files; the pictures are stored once, before the
  boundary. Text records are 4,096 bytes, PalmDOC-compressed, with the multibyte overlap entry. Books written by Filee
  read back with `MobiReader` into the same document model as the EPUB written from the same book (both parts of a
  MOBI are checked). They are not checked against Kindle Previewer in the tests; a book from each should be opened
  there before a release. No RESC or DATP record is written. The edges cost 19 (`EbookConverter.KindleCost`): in the
  default engine order the built-in writer wins over calibre's EPUB → AZW3 / MOBI (19 + 9 against 20 + 9); ranked
  first, calibre writes them instead.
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
- **Older formats** (`Ebooks/Legacy`, `Ebooks/Chm`, written from the formats' public descriptions), so calibre is
  needed only for LIT and LRF (reading and writing):
  - **CHM** (Compiled HTML Help): the ITSF header, the ITSP directory and its PMGL listing chunks, files stored or in
    the LZX section. The LZX decoder is Filee's own (`Chm/LzxDecoder.cs`): verbatim, aligned offset and uncompressed
    blocks, pretree deltas, repeat offsets, 16-bit realignment after each 32 KB frame, the reset interval and window
    size of the section's ControlData, Intel E8 translation. #SYSTEM gives the title, the language and the contents
    file; pages are read in the contents file's order (the default topic first, then every page, when there is
    none), and pages without a charset are decoded in the code page of the book's language (CP949 for a Korean help
    file).
  - **PDB**: PalmDOC (TEXtREAd) through the MOBI reader's PalmDOC code, zTXT (one zlib stream over the records), and
    MOBI books saved as .pdb. eReader books are refused with a message (most are sold with DRM); Plucker, iSilo and
    other Palm types are refused with their name.
  - **PML** (Palm Markup Language): chapters (`\x`, `\Xn`), page breaks, alignment, indents, bold / italic /
    underline / strike-through / super- and subscript, `\a` and `\U` characters, pictures (next to the file or in
    its `_img` folder), links, anchors, footnotes and sidebars.
  - **TCR** (Psion): the 256-entry dictionary and its codes. **RB** (Rocket eBook): the table of contents, zlib
    chunks, the info page (title, author, body page); encrypted books are refused as DRM. **SNB** (Shanda Bambook):
    the file table and block tail (zlib), the bzip2 text blocks (Filee's own bzip2 decoder), the book, contents and
    chapter XML.
  - **OEB** (Open eBook 1.x): a loose .opf with its files, or a zipped .oeb. The book is copied into the work folder
    first, only files inside the package's folder are read, then the package is read like an EPUB's (OEB 1
    documents and capitalised Dublin Core names included).
  - Limits: a PDB, PML or TCR file of more than 64 MB, a book of more than 1 GB, text that unpacks beyond 64 MB, a
    compressed section (CHM LZX, zTXT, SNB) that unpacks to more than 200 times its size past 4 MB, more than
    100,000 entries and parts larger than 64 MB are refused with `error.document_too_complex`; damage (offsets
    outside the file, trees with too many codes, matches before the start of the data, records out of order) is
    `InvalidDataException`. `DocumentFuzzTests` fuzzes the CHM, PDB, TCR, RB and SNB readers and the LZX decoder on
    its own. Test inputs are written in code, CHM's LZX section too (`LzxEncoder`, a test-only compressor).
  - **Writers** (cost 19 like AZW3 and MOBI: they win in the default engine order, calibre's EPUB → them wins once
    calibre is ranked first). Text is Windows-1252 when every character fits, else UTF-8 (PDB, TCR, the RB info page).
    **PDB** is PalmDOC: the plain text in 4 KB PalmDOC-compressed records, the 16-byte header, the title as the
    database name and a bookmark record (name and byte offset) per heading of the top three levels. **TCR**: a
    dictionary of every byte the text uses plus pairs merged by frequency on a sample of up to 512 KB, the text coded
    by longest match. **PML**: ASCII with `\aNNN` / `\UXXXX` characters, chapters `\x` and `\X1`-`\X4`, bold / italic /
    underline / strike-through / super- and subscript, centred and right-aligned paragraphs, list markers, links and
    anchors, footnotes in `<footnote>` blocks, page breaks, rules; pictures as PNG in the `<name>_img` folder, reserved
    through the output allocator like Markdown's picture folder. **RB**: the XhtmlWriter page (no style sheet,
    non-ASCII as character references) in 4 KB zlib chunks, the info page (TITLE, AUTHOR, BODY) and the pictures as
    PNG. **SNB**: book.snbf, toc.snbf and a chapter file per top-level heading (paragraphs and pictures: SNB has no
    styles), the text stream in 32 KB bzip2 blocks (Filee's own encoder), the binary stream, the file table and the
    block tail. Each writer stays within the limits its reader applies (64 MB of text, 65,535 Palm records, 10,000 RB
    files, 100,000 SNB files, 1 GB), checks for cancellation and writes through a temporary file, so a failed or
    cancelled conversion leaves nothing behind. `LegacyEbookWriterTests` reads every format back with Filee's readers
    and checks the headers, records, dictionaries and blocks.
  ZIP → CBZ and RAR → CBR copy the archive byte for byte under the comic extension (#1482), only as a route of their
  own (`DirectOnly`); an archive with no picture or a password-protected entry is refused. Filee never writes RAR.
- Books with DRM (Adobe, Apple, Kindle) are refused with a clear message; Filee does not remove DRM. KFX and
  Topaz books are recognised and refused too.

## Calibre

calibre's `ebook-convert` (GPL-3.0) is an optional download for the formats Filee does not read or write itself:
LIT and LRF → EPUB, and EPUB → LIT and LRF. CHM, PDB, PML, RB, SNB, TCR and OEB are read, and MOBI, AZW3, PDB, PML,
RB, SNB and TCR written, by the built-in engine (see [E-books](#e-books)); calibre keeps its edges for them, below
the built-in ones. EPUB is the hub, so for example FB2 → LIT is FB2 → EPUB (built in) → LIT (calibre). Its edges
cost 20, so built-in routes always win where they exist.

calibre's other outputs (LIT, LRF) are kept: they cost nothing while calibre isn't installed, and nothing built in
writes them.

calibre also makes the PDFs of LIT and LRF, the formats only it reads, straight from the book (one `ebook-convert` run:
A4 with `--paper-size a4`, page numbers with `--pdf-page-numbers`, calibre's margins and font sizes; the preset's PDF
options are ignored). Every other e-book → PDF is the Filee renderer's, whatever calibre's place in Settings → *Engines*.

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
in the right order. Without it these files are the [Filee renderer](#filee-renderer-pdf-output)'s, which follows less of a page's CSS
(#1403).

- **Download**: Windows only for now, WeasyPrint's own "onedir" build (`weasyprint-windows-onedir.zip`, pinned in
  `engines.json`): `weasyprint.exe` with an `_internal` folder holding Python, Pango, HarfBuzz, Fontconfig, ... The
  folder with `weasyprint.exe` becomes `engines/weasyprint`, with WeasyPrint's `LICENSE` moved into it. It is found only
  as Filee's download or a copy the user picked in Settings → *Engines*, never on the PATH, so the Engines page doesn't
  report one found there either (`EngineEnvironment.NeverFromSystem`). Linux and macOS follow in a separate change once
  WeasyPrint publishes a self-contained build for them; until then they keep the routes below.
- **Routes**: one edge, HTML → PDF, cost 1, used only in routes that start from HTML, Markdown, EML, MSG or MHTML
  (`ConversionEdge.Sources`). So a page goes straight to WeasyPrint, Markdown through Markdig's page (Markdown → HTML
  → PDF, 9 + 10 at the end of the engine order) and an e-mail or a saved web page through its page (19 + 10), all
  cheaper than the Filee renderer's edges for these files (30) and LibreOffice (37). A Word document, an e-book or a PDF
  never goes through a page to reach it. Without WeasyPrint installed the edge isn't planned and every route stays as it was. → PNG, JPG,
  ... of such a file go through WeasyPrint's PDF and PDFium. A source with text that needs shaping takes it too.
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

HWP ↔ HWPX is built in both ways: the [HWP reader](#hwp-reader) writes the package from the records and the
[HWP writer](#hwp-writer) the records from the package. Anything → HWP goes through the HWPX writer and then the HWP writer.

HWP / HWPX → PDF is the [Filee renderer](#filee-renderer-pdf-output)'s.

External engines run with fixed time limits: LibreOffice 3 minutes, Ghostscript 5, Pandoc 2 and calibre 10; WeasyPrint 5
minutes without output, 30 in all.

## Archives

Folders can be packed directly as ZIP, 7Z, TAR, TAR.GZ, TAR.BZ2 or TAR.XZ. The Folders donut offers the existing
ZIP preset (one archive per folder) and One ZIP (one archive containing all selected files/folders), alongside ISO.
Other container formats can be added from the palette; single-file GZ/BZ2/XZ are not offered for folders.
Folder contents are stored under the selected folder's name, retaining Unicode names and empty directories.
7Z stages directory inputs through the same link-skipping copy used for renamed items, so nested symbolic links
and junctions cannot add files outside the selected tree. Custom folder donut layouts are preserved on upgrade.

The archive engine (`Archives/ArchiveConverter.cs`, id `archive`) reads and writes every format in-process
(`Archives/ArchiveExtractor.cs`, `Archives/ArchivePacker.cs`); no other program is asked. An archive that needs something
Filee doesn't read (a method, an encryption, a file system) is refused with `error.archive_unsupported` and the feature as
the detail; a damaged one fails with a "damaged" error that says where. Both, like the refusals for a password, paths
leaving the folder, bombs and entry floods, are final.

7-Zip used to be an optional engine for the rare variants and for archives another reader gave up on. Filee reads those
variants itself now, so the package is gone from Settings → *Engines*; an update deletes `engines/7zip`, and settings step
220 forgets a copy the user had picked. 7-Zip stays in the tests as an independent reader and writer
(`SevenZipProgram`, `build/fetch-engines.ps1 -Only 7zip`). What it read and Filee doesn't is under *Not supported* below.

| Format | Read | Write |
|---|---|---|
| ZIP, JAR, WBPZ, SKILL, ZXP, NUPKG, SNUPKG, APKS, XAPK, APKM, AAB | .NET (System.IO.Compression) when every entry is stored or Deflate, else SharpCompress (MIT: Deflate64, BZip2, LZMA, PPMd and the old methods); encrypted ones by Filee (`ZipEncrypted`: ZipCrypto and WinZip AES); names without the UTF-8 flag as UTF-8 when valid, else the system's OEM code page (CP949 on Korean Windows) | in-process (System.IO.Compression): UTF-8 names with the language-encoding flag, times, empty folders |
| Minecraft MCPACK, MCADDON, MCWORLD, MCTEMPLATE; Modrinth MRPACK | as ZIP (they are ZIPs) | ZIP in-process, with the marker file at the top (see below) |
| 7Z | Filee (`SevenZipReader`: Copy, LZMA, LZMA2, BCJ, BCJ2, ARM64, ARM, ARMT, PPC, SPARC, IA64, RISC-V, Swap2, Swap4, Delta, Deflate, Deflate64, BZip2, PPMd, AES; solid blocks decoded once, see below); another method by SharpCompress, else it is named in the error | in-process (Filee's `SevenZipWriter`, LZMA2): UTF-16 names, times, attributes, empty folders |
| RAR 4 / 5 | SharpCompress (only unpacks, under the unRAR terms, see THIRD-PARTY-NOTICES), with the other volumes (`.part2.rar`, `.r00`); encrypted ones decrypted by Filee first (`RarLocks`) | — |
| TAR | Filee (`TarArchiveReader`: ustar, PAX, GNU, V7; sparse files in all four forms GNU tar writes) | in-process (System.Formats.Tar, PAX: UTF-8 names, times) |
| TAR.GZ, TAR.BZ2, TAR.XZ, TAR.Z, TAR.LZ, TAR.ZST, TAR.7Z | in two stages: the outer layer as below, then the TAR | TAR.GZ, TAR.BZ2 and TAR.XZ in-process |
| GZ | .NET's gzip decoder (CRC-32 checked) | in-process (GZipStream); one file only |
| BZ2 | SharpCompress | in-process (Filee's `Bzip2Writer`); one file only |
| XZ | Filee (`XzReader`) | in-process (Filee's `XzWriter`); one file only |
| LZMA (`.lzma`) | Filee (`LzmaRawReader`) | — |
| ZST (Zstandard, #1646) | SharpCompress through `ZstdReader`: frames one after another, skippable frames passed over; not starting with a frame is "not an archive"; windows over 128 MiB (`zstd --long=28` and up) only when they take no more than half of the PC's memory | — (rule 5 of [FORMAT-RULES](FORMAT-RULES.md): a new output only developers make waits while that field is on by default) |
| Z (Unix compress) | Filee (`UnixCompressStream`: LZW, 9–16-bit codes, block mode with table clears) | — |
| LZ (lzip) | Filee: members found from the end, each LZMA stream decoded by SharpCompress, CRC-32 and sizes checked (data longer than the trailer states is refused) | — |
| CPIO | Filee (`CpioReader`: newc, crc with its byte sum checked, odc, old binary in either byte order; newc hard link groups become copies) | — |
| DEB (ar) | Filee (`ArReader`: GNU and BSD long names, symbol tables skipped): unpacks to `debian-binary`, `control.tar.*`, `data.tar.*` | — |
| RPM | Filee (`RpmReader`): the payload (gzip, bzip2, xz, LZMA, zstd or plain) becomes `<name>.cpio`, unpacked in the next stage | — |
| ISO | Filee (`IsoReader`: ISO 9660 with Rock Ridge names, else Joliet, else the plain names; multi-extent files); discs with UDF (Windows install discs, DVD and Blu-ray data discs, UDF 1.02 to 2.60) by DiscUtils.Udf through `DiskImageReader`, and when that fails by the ISO 9660 part of a bridge disc; boot images (El Torito) go to a `[BOOT]` folder; a disc image named `.udf` too (Extract only; a `.udf` that is a ZIP is a UYAP document, see [UYAP reader](#uyap-reader)) | — |
| Split archives (.001, .7z.001, .zip.001, .tar.001) | the volumes read as one stream (`SplitVolumes`): 7z by Filee's reader, ZIP and RAR by SharpCompress, TAR by .NET | — |
| ALZ (ALZip) | Filee: store, deflate and ALZip's bzip2 variant | — |
| EGG (ALZip) | Filee: store, deflate, bzip2, LZMA (SharpCompress's decoder); several blocks per file | — |
| CAB | Filee (`CabReader`: stored, MSZIP, LZX, Quantum; cabinet sets, from any of their cabinets) | — |
| LHA / LZH | Filee (`LhaReader`: -lh0-, -lh1-, -lh4- to -lh7-, -lzs-, -lz4-, -lz5-, -pm0-) | — |
| ARJ | Filee (`ArjReader`: methods 0–4; volumes `.arj`, `.a01`, …, from the first one) | — |
| GMA (Garry's Mod addon) | Filee: versions 1–3, CRCs checked, an `addon.json` written beside the files | Filee, as gmad does (see below) |
| BSP (Source engine map), its packed files | Filee copies the pakfile lump (a ZIP) out and unpacks it like any ZIP | — |
| VPK (Valve pak) | Filee: versions 1 and 2, `_dir.vpk` with its `_000.vpk` … parts, CRCs checked; a PS Vita `.vpk` (a ZIP) like any ZIP | — |
| MSI (Windows Installer) | Filee reads the package's tables (real names and folders) and its CABs (`CabReader`); nothing is run | — |
| EXE made with NSIS (setup programs, #1369) | Filee (`NsisReader`, see [NSIS installers](#nsis-installers)), to a folder, ZIP, 7Z or a TAR; any other program is refused with `error.exe_not_installer`; nothing is run | — |
| IMG (raw disk images; `.squashfs`, `.sqfs`, `.sfs`, `.snap`, `.appimage`) | Filee (`DiskImageReader`): GPT, Apple partition map or MBR with extended partitions (`DiskImagePartitions`), a folder `<number> <label>` per volume when there are several; FAT12/16/32 by Filee's own reader (`DiskImageFat`: long names and the lowercase flags), exFAT by Filee's own reader (`DiskImageExFat`), ext2/3/4 by Filee's own reader (`DiskImageExt`: extent trees, block maps, holes and unwritten extents, inline data, hashed folders; the journal is not replayed), NTFS, HFS+ / HFSX and APFS by Filee's own readers (`DiskImageNtfs`, `DiskImageHfsPlus`, `DiskImageApfs`, see [Disk images](#disk-images)), classic HFS and SquashFS by Filee's own readers (`DiskImageHfs`, `DiskImageSquashFs`), ISO 9660 in a partition, UDF by DiscUtils; an Android sparse image is read as its disk (`SparseImageStream`); a CD or DVD image named .img goes to the disc readers; volumes with features Filee doesn't read (ext compression, NTFS deduplication, sealed APFS volumes and Fusion drives) are refused with the feature named; BitLocker, LUKS and encrypted APFS volumes and NTFS volumes with an encrypted (EFS) file are refused as encrypted | — |
| DMG | Filee: `UdifDisk` reads the UDIF blocks (raw, zero fill and ignore, ADC, zlib, bzip2, LZFSE, LZMA as .xz) once `UdifCheck` has checked the trailer and block tables (an XML list, or the resource fork of DMGs older than Mac OS X 10.2), then the disk inside as for IMG (HFS+ and APFS by Filee's own readers); encrypted DMGs are refused | — |

- **Extract** (target `folder`): the archive is unpacked into a hidden folder next to the result and moved into place
  when complete. When the archive holds exactly one top folder, its content becomes the result folder (`photos.zip`
  with `photos/…` gives `photos/…`, not `photos/photos/…`). Name conflicts follow the preset: `name (2)`, overwrite
  (files are merged into the existing folder; refused before anything moves when that folder, or any folder in it that
  would receive files, is a link or junction) or skip. Inside one archive, names that clash on Windows ("A.txt" and
  "a.txt") become `a_1.txt`.
- **Setup programs** (`.exe`, #1369): the format `exe` stays an image format read as the program's icon, on the images
  donut; the archive engine adds direct edges to a folder, ZIP, 7Z and the TARs. An NSIS installer is told by its
  first header (`NsisReader.IsInstaller`), whatever its stub is. Files for the program folder are at the top of the
  result, the others in a folder named after their variable (`$PLUGINSDIR`, `$SYSDIR`, `$APPDATA`), so a driver or a
  colour profile meant for a Windows folder is there too. A name that leaves the folder (`..`, a drive, a share) stops
  the whole installer. Inno Setup, InstallShield, WiX bundles and self-extracting archives are not read.
- **Archive → archive** unpacks into the job's temp folder and packs everything into the target. `Preset.Archive.Level`
  maps to Store / Fastest / Optimal / SmallestSize for ZIP and GZ, and to the levels of Filee's own 7Z, XZ and BZ2
  encoders (bzip2 has no stored blocks: Store packs as Fast).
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
  loads addons as folders or GMA). A PS Vita package has the same extension but is a ZIP: it is unpacked like one.
  Like every in-process reader, both GMA and VPK go through the shared listing checks (`ArchiveSafety.CheckListing`:
  entry count, name lengths, the bomb ratio, for a VPK against the directory file and its parts together).
- **Source engine maps** (`.bsp`, #1526, the Games field; `Archives/Bsp.cs`): the custom textures, models and sounds
  packed into a map (by VBSP, VIDE or bspzip) are a ZIP stored as lump 40, the pakfile. Filee finds it in the lump
  directory (offset, length, version, code; Left 4 Dead 2's version, offset, length order is used when only that one
  points inside the file), copies it to the work folder and unpacks it like any ZIP, so a map extracts or converts to any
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
  real file names and folder layout, and unpacks embedded or neighbouring CAB archives with its own `CabReader`, sets
  whose files go on in the next cabinet too. Nothing is run.
- **Compress into one archive** (`Archive.CombineIntoOne`, the "One ZIP" preset): `JobQueue` hands all dropped files,
  of any type and unconverted, to `IFileCombiner` (implemented by this engine). The archive is named after the first
  file with the output pattern; files with the same name become `name (2).ext`.
- **Passwords** (#1791): an encrypted ZIP, 7Z or RAR throws `ArchivePasswordException`. In a
  job the user started, the app asks for the password (`WindowService.AskArchivePasswordAsync`, one window at a time)
  and tries again, asking again while it is wrong; Cancel fails the file as before, cancelling the job while it asks
  cancels the file. The folder name a failed try took is freed, so the retry unpacks into `name`, not `name (2)`, and
  Skip doesn't skip it. The password that worked is kept on the job (`ConversionJob.ArchivePassword`) and tried first
  on its next archives, then cleared when the job ends: never on the
  preset, in history, a message or the log. Watched folders don't ask. The CLI takes `--password <password>`
  (`--password -` reads it from the input). Filee decrypts in-process (see
  [Encrypted archives](#encrypted-archives)).
- **Safety** (`Archives/ArchiveSafety.cs`, the same for every reader): every archive is listed first and checked
  before anything is written. Encrypted entries or archives stop with "password-protected" unless a password opens them (above); entries (or hard links)
  with `..`, a drive or a leading slash stop the job ("points outside the target folder", nothing is written);
  symbolic links, devices and FIFOs are never unpacked, hard links inside the archive become copies, and any link
  left afterwards is deleted; archives with more than 1,000,000 entries or more data than the drive has free are
  refused (a listing without sizes still needs the 64 MB reserve). A **decompression bomb** — more than 1 GiB that is also more than 10,000 times the archive's size — is
  refused from the listing (lying headers, ZIPs whose entries share one stream) or, for streams that declare no size
  (.gz, .bz2, .xz, .Z), as soon as that much has come out (`UnpackBudget`, which also looks at the free space again
  every 256 MB). Sizes are checked against what each entry declares, CRC-32s by Filee for ZIP, 7z, lzip, ALZ, EGG, ARJ and
  the cpio byte sum, CAB checksums and LHA's CRC-16 (gzip, xz and bzip2 by their decoders); LZMA dictionaries over 1 GiB are refused before the decoder allocates them. ISO
  folders that point back at a folder already read (a loop), extents past the end of the image, trees deeper than 64
  folders and folder listings over 16 MB are refused as damage. Disk images: partition tables are checked against the
  disk (EBR chains that come back, more than 1,024 GPT entries), FAT chains are read only as far as a file's size
  needs and folder chains may not loop or pass the format's 65,536 entries, DMG block lists over 16 MB or nested over 32
  levels, chunk buffers over 64 MB and runs outside the file or their table are refused before a block is read, a
  chunk never unpacks past its run, and DiscUtils itself only reads through
  a window with a budget per call (256 MB, plus the file being copied) and a stack check, so structures that lead in
  circles end as damage instead of running on. NTFS, HFS+ and APFS volumes: records, nodes, run lists and extents are
  checked against the volume; at most 8,000,000 NTFS file records and 4 GB of HFS+ catalog are read; folders deeper than
  128, folders that loop and trees whose nodes come back are damage.
- **Single compressed streams** (GZ, BZ2, XZ, LZMA, Z, ZST, and the first stage of TAR.GZ, TAR.BZ2, TAR.XZ, TAR.Z, TAR.ZST) state
  no size (bzip2) or one their author chose (gzip, modulo 4 GiB), so the listing can't be trusted: the in-process
  decoders stop once one passes the room on the drive less a tenth of the free space (`ArchiveSafety.StreamLimit`,
  "unpacks to more than …, but only … is free") and delete what was written.
- **Mark of the Web** (Windows): unpacked files get the archive's `Zone.Identifier` stream, so a ZIP a browser saved
  still gives SmartScreen prompts and Office's macro block once unpacked. It is copied after unpacking
  (`Core/Platform/MarkOfTheWeb`). A drive without NTFS streams (FAT32, exFAT) gets none, and that never fails the job.
- **Not supported** (the user gets an error that names the feature, or "encrypted"):
  - encrypted ARJ, ALZ and EGG archives and disk images, split (multi-volume) ALZ and EGG, solid EGG, EGG entries
    compressed with ESTsoft's own AZO method, LHA methods -lh2-, -lh3-, -pm1- and -pm2-,
    NTFS deduplication, macOS' LZBITMAP compression, APFS Fusion drives, LZO / TAR.LZO (lzop; no format of Filee's).
    7-Zip read none of these either;
  - what 7-Zip read and Filee gave up with it: PKWARE's strong ZIP encryption, encrypted RARs older than 2.9 (their
    cipher has no public description), sealed APFS volumes (the macOS system volume), SquashFS packed with
    LZO or older than 4.0, UDF discs that use what DiscUtils.Udf lacks (virtual and sparable partitions, extended
    allocation descriptors), CramFS, the raw partitions of a disk without a file system Filee knows, and archives that
    break their format's rules in a way Filee's reader refuses and 7-Zip lets pass (data that fails its check was an error
    with 7-Zip too);
  - not tried with 7-Zip: a later part of a multi-volume TAR on its own, disks of macOS 10.12, ext2 compression;
  - writing RAR, ALZ or EGG.
- The ALZ and EGG readers are Filee's own code, written from the format descriptions of unalz (zlib licence), the
  `unalz` Rust crate, EggDotNet and unegg (MIT). ALZip's bzip2 has no `BZh` header, starts every block with `DLZ\x01`
  instead of the block magic, CRC and randomised bit, and ends with `DLZ\x02` (`Archives/Bzip2Decoder.cs`). The .Z,
  ar, cpio, RPM and ISO readers are written from the formats' own descriptions (compress(1), ar(5), cpio(5), rpm.org's
  file format, ECMA-119, Joliet, IEEE P1281 / P1282).
- Tests: `ArchiveTests.cs` (conversions, Extract, the ALZ / EGG / lzip readers; inputs 7-Zip encrypts for real are
  added when it is there), `ArchiveInProcessTests.cs` (every in-process format built in
  code by `ArchiveFormatBuilders.cs` — 7z, xz, RAR 4 / 5 with stored entries, ISO, cpio, ar, RPM, .Z — and the hostile
  inputs: traversal, links, passwords, bombs with lowered limits, entry floods, ISO loops, damaged data),
  `DiskImageTests.cs` (FAT, exFAT, ext2/3/4, UDF, partition tables and DMGs built in code by `DiskImageBuilders.cs` and
  DiscUtils.Fat, compared with 7-Zip where it is there (`SevenZipProgram`; not exFAT); UDF discs written by Windows' IMAPI2 and HFS+ and APFS DMGs by macOS' hdiutil (zlib, bzip2, LZFSE, LZMA and raw) where those exist; loops,
  bombs, damaged tables, encrypted volumes), `NtfsTests.cs`, `HfsPlusTests.cs`, `HfsTests.cs`, `SquashFsTests.cs` and `ApfsTests.cs` (volumes built in code by
  `NtfsBuilder.cs`, `HfsPlusBuilder.cs`, `HfsBuilder.cs`, `SquashFsBuilder` and `ApfsBuilder.cs`, compared with 7-Zip where it reads them, times included; one
  damaged field at a time), `LzfseTests.cs` (LZFSE streams of every block kind written by
  `LzfseBuilders.cs`, damaged ones, ADC chunks), `ArchiveFuzzTests.cs` (`Category=Fuzz`: mutated ar, cpio, RPM, ISO, .Z,
  lzip, ALZ, EGG, 7z, xz, LZMA, LZFSE, CAB, LHA, ARJ, FAT / exFAT / NTFS / HFS / HFS+ / APFS / ext / SquashFS / MBR / GPT images, UDF discs and DMGs must unpack or be refused
  with `InvalidDataException`) and `ArchiveSpeedTests.cs` (`Category=Benchmark`, only with
  `FILEE_ARCHIVE_BENCHMARK=1`: the in-process readers next to 7-Zip).

### Filee's own 7z, xz, bzip2, CAB, LHA and ARJ code

Written from the formats' own descriptions (7zFormat.txt, the .xz file format 1.2.1, lzma-specification.txt, the
bzip2 format, [MS-CAB], the LHA and ARJ header layouts), not from other projects' code:

- **7z reading** (`SevenZipReader.cs`, `SevenZipCoders.cs`): the signature header, packed (encoded) headers, pack,
  unpack and substream info, names, empty files and folders, times and attributes; files are unpacked in their order,
  so a solid block is decoded once from start to end. Coders: Copy, LZMA and LZMA2 (Filee's decoder, `Archives/Lzma`),
  BCJ, BCJ2, the branch filters for ARM64, ARM, ARM Thumb, PowerPC, SPARC, IA-64 and RISC-V (7-Zip picks ARM64, ARMT
  or RISC-V itself for programs built for those processors), Swap2, Swap4 and Delta (written there), Deflate (.NET), BZip2,
  PPMd and Deflate64 (SharpCompress; PPMd takes two to seven times as long as 7-Zip). File and folder CRCs are checked and
  every coder's output must have the size the header names. AES (an encrypted folder or header) needs the password
  ([below](#encrypted-archives)). A method Filee doesn't decode is found
  before anything is written and the archive goes to SharpCompress (slowly for a solid one: it decodes the block again for
  every file), else the error names the method. Headers over 512 MiB, more files than the
  entry limit, counts the header has no room for, packed streams outside the file, dictionaries over 1.5 GiB and
  folders that would unpack past the bomb ratio are refused before anything is decoded.
- **xz and LZMA reading** (`Lzma/XzReader.cs`, `LzmaRawReader`): stream and block headers, padding, the CRC32, CRC64
  and SHA-256 checks, the index checked against the blocks, concatenated streams; the LZMA2 filter, alone or
  behind delta and branch filters. The dictionary size is checked before anything is allocated, and the window grows
  with the output. RPM payloads in xz or LZMA go through the same code.
- **7z and xz writing** (`SevenZipWriter.cs`, `XzWriter.cs`, `Lzma/`): Filee's own LZMA2 encoder (hash chains and
  greedy parsing at Fast, binary trees and price-based optimal parsing at Normal and Maximum; dictionaries of 4, 16
  and 64 MiB, smaller for smaller input). 7z: solid blocks of 16 times the dictionary, the Copy coder and a folder per
  file for Store (as 7-Zip's `-mx0`), UTF-16 names, times and attributes, the header packed with LZMA when that is
  smaller. xz: one stream with a CRC64 check and one LZMA2 block. At Normal the results are about 1 % larger than
  7-Zip's `-mx5`; the encoder runs on one thread, so a large folder takes longer than with 7-Zip.
- **bzip2 writing** (`Bzip2Writer.cs`, `Bzip2BlockEncoder.cs`, `Bzip2Sort.cs`): "BZh9" streams of 900,000-byte
  blocks, for .bz2 and .tar.bz2 (the TAR is compressed while it is written). The first run-length step and the block
  CRC on the way in; per block the Burrows-Wheeler transform (the block turned to its smallest rotation, whose
  suffix array, by induced sorting, orders the rotations: linear in the block size for any data), move-to-front with
  RUNA / RUNB zero runs, and two to six Huffman tables (17 bits at most) chosen per group of 50 symbols and refined
  once at Fast, four times at Normal, six at Maximum. Blocks are encoded on up to four threads (half the logical
  processors) and written in order; each block in flight holds about 20 MB while it is sorted. On a 30 MB mixed sample
  (text, CSV, x86 code, noise) Normal is 0.1 % larger than 7-Zip's `-mx5` and took 1.7 times as long as 7-Zip with
  all its threads (2.5 s against 1.5 s; one thread each: 5.3 s against 7.8 s, the PC busy); `-mx9` (7-Zip tries
  splitting blocks) is 2.5 % smaller and six times slower than Filee's Maximum. Every output unpacks with Filee's own
  decoder, SharpCompress and 7-Zip (`Bzip2WriterTests`, with a round-trip fuzz target).
- **CAB** (`CabReader.cs`): folders and data blocks with their reserve areas and checksums; stored, MSZIP (Filee's
  inflater, keeping the 32 KB history from block to block) and LZX (the CHM reader's decoder, windows 2^15–2^21);
  a folder is decoded once and shared out to its files. A cabinet of a set is read with the others beside it (by the
  names in their headers, a bare file name only, with the same set id and the next number): a folder that goes on in the
  next cabinet is one, its cut data block joined. A set with a cabinet missing is refused. Quantum
  (`QuantumDecoder.cs`, written from the public description) has windows of 2^10–2^21. An LZX block that isn't a 32 KB
  frame is damage, as Windows sees it too. No real Quantum cabinet was at hand (today's
  `makecab` writes none): the tests' own encoder makes them, and 7-Zip reads its cabinets too.
- **LHA / LZH** (`LhaReader.cs`): header levels 0–3 with the extended headers for names, folders, Windows and Unix
  times, 64-bit sizes and Unix modes, header sums and the data's CRC-16; methods -lh0- and -lz4- (stored) and -lh4- to
  -lh7-, and the older -lh1-, -lzs- and -lz5- (`LhaOldDecoders.cs`; 7-Zip reads none of them, so the tests'
  encoders, written from the same descriptions, are the only check) and -pm0-. Symbolic links are skipped; names are UTF-8 when
  valid, else the OEM code page.
- **ARJ** (`ArjReader.cs`): main and local headers with their CRC-32, methods 0 (stored), 1–3 (the LHA reader's
  decoder) and 4 ("fastest"); encrypted entries and other methods are refused. The volumes
  of an archive (`.arj`, `.a01`, …) are read from the first one; a missing one is named.
- **TAR** (`TarArchiveReader.cs`): old V7, ustar, GNU and PAX headers. Sparse files get their holes back as zeros: GNU's old
  header type `S`, and the PAX forms 0.0, 0.1 and 1.0 (which used to come out as their packed data). Names, maps, header
  chains and sizes have limits.
- Every reader lists and checks the whole archive first (`ArchiveSafety.CheckListing`) and writes through the same
  entry paths and `UnpackBudget` as the others. Tests: `SevenZipReaderTests` (also 7-Zip's own archives with every
  coder chain, when 7-Zip is there), `SevenZipWriterTests`, `Bzip2WriterTests`, `LzmaTests` (also `xz` and 7-Zip on Filee's files, when
  installed), `ArchiveLongTailTests` (CAB, cabinet sets, LHA and ARJ built in code by `ArchiveFormatBuilders`, cross-checked with
  7-Zip, Windows `makecab` and Bandizip where they are installed) and the 7z, xz, LZMA, CAB, LHA and ARJ targets of
  `ArchiveFuzzTests`.

### Encrypted archives

Filee's own code, written from the formats' descriptions (APPNOTE.TXT, WinZip's AES description, 7zFormat.txt, the
RAR 5.0 technical note), on .NET's AES, SHA, HMAC and PBKDF2. `ArchiveLock` holds the password while an archive is
unpacked:

- **ZIP** (`ZipEncrypted.cs`): ZipCrypto and WinZip AES (AE-1 and AE-2; 128, 192 and 256 bits; the authentication code is
  checked), over stored, Deflate, Deflate64, BZip2, LZMA, PPMd, zstd and xz data, beside plain entries, in ZIP64 and
  split ZIPs (`.z01`, `.zip.001`). The password is tried as UTF-8, then in the system's code pages (CP949 on Korean
  Windows).
- **7Z** (`SevenZipAes.cs`): AES-256 before any other coder, encrypted names (`-mhe`) too. With a method
  Filee doesn't decode, SharpCompress gets the password.
- **RAR 4 and 5** (`RarLocks.cs`): files and names, volumes, RAR 5's keyed checksums. SharpCompress unpacks, but sees a
  plain archive: Filee rewrites the headers and decrypts the data while it is read. SharpCompress's own decryption isn't
  used: it corrupts stored files whose size is no multiple of 16, takes only ASCII passwords for RAR 4, and unpacks
  garbage for a wrong RAR 4 password. RAR 4's hash changes passwords of 28 characters and more while it
  runs; Filee does the same (`RarSha1.cs`). RAR before 2.9 has other ciphers and is refused.
- **Wrong or damaged**: ZIP AES and RAR 5 check the password itself, ZipCrypto one byte of it, 7Z and RAR 4 nothing. The
  password counts as wrong when data doesn't unpack or match its checksum, until something encrypted did; from then on
  that is damage.
- **Limits**: a key takes at most 2^24 rounds, the keys of one archive 2^30 together; more is refused before any is made.
  Making a key can be cancelled. Codes and check values are compared in constant time.
- ARJ, ALZ and EGG archives and disk images that are encrypted are refused without asking. Filee writes no encrypted archives.
- Tests: `ArchiveEncryptionTests` (archives built by `EncryptedArchiveBuilders`, which 7-Zip checks where it is
  there; what 7-Zip encrypts with every method; FIPS 180 and SP 800-38A vectors), `ArchivePasswordTests` (the
  queue), and encrypted ZIP, 7Z and RAR targets in `ArchiveFuzzTests`.

### Speed next to 7-Zip

`ArchiveSpeedTests` (100 MB in 100 files, two thirds text and one third noise, archives written by 7-Zip 26.02 at
`-mx5`; best of two runs, unpacking with the engine's listing first and both TAR stages; Windows 11, 8 logical
processors, the PC busy with other builds, so the numbers move by ±30 %). The 7z and TAR.XZ rows were measured with
SharpCompress's decoders, before Filee's own (see below):

| Archive | Size | Filee in-process | 7-Zip | In-process / 7-Zip |
|---|---:|---:|---:|---:|
| ZIP (Deflate) | 41 MB | 3.51 s | 3.71 s | 0.95× |
| 7z (LZMA2, solid) | 34 MB | 41.68 s | 1.49 s | 27.94× |
| TAR | 100 MB | 0.82 s | 1.20 s | 0.68× |
| TAR.GZ | 41 MB | 2.39 s | 2.40 s | 1.00× |
| TAR.BZ2 | 39 MB | 40.89 s | 11.83 s | 3.46× |
| TAR.XZ | 34 MB | 2.47 s | 1.72 s | 1.44× |

ZIP, TAR and TAR.GZ are as fast as 7-Zip or faster (no process start, one pass less), XZ is close. SharpCompress's
bzip2 decoder is single-threaded where 7-Zip decodes blocks in parallel (Filee's own `Bzip2Decoder` is slower still).
A solid 7z was the outlier: SharpCompress 1.0 decodes the block from its start again for every file, so the time grows
with the square of the file count. Filee's own 7z reader decodes each block once: a solid 7z of 100 files (27.9 MB)
written by 7-Zip at `-mx5` unpacked in 1.17 s, 7-Zip 0.81 s and SharpCompress 44.3 s (best of two, the PC busy).
Filee's LZMA decoder takes about twice 7-Zip's CPU time (1.9–2.3× on a 33.6 MB .xz, single-threaded), so 7-Zip is
still faster. SharpCompress remains for PPMd, Deflate64 and BZip2, and for 7z methods Filee doesn't know.

### Disk images

UDF comes from LTRData's DiscUtils (`LTRData.DiscUtils.Udf`, MIT, the same packages as the `LTRData.DiscUtils.Iso9660`
and `.Udf` that write ISOs; the original DiscUtils 0.16.13 packages ship the same assembly names, so the two can't be
mixed). The UDIF block layer of DMG is Filee's own (`DiskImageUdif.cs`): raw,
zero fill (type 0, which hdiutil writes into its HFS+ disks beside type 2, "ignore") and ignore runs, ADC (Filee's
own), zlib (.NET), bzip2 (Filee's decoder; SharpCompress for randomised blocks), LZMA (Apple's tools write .xz
streams; Filee's XzReader) and LZFSE (`LzfseDecoder.cs`, Filee's own, written from the format of Apple's open-source
reference: raw, LZVN and FSE blocks with full or compressed headers), decoded a chunk at a time with 64 MB of decoded
chunks kept. The tests' LZFSE writer (`LzfseBuilders.cs`) and the decoder were checked against Apple's reference
library both ways while they were written. FAT is
Filee's own (`Archives/DiskImageFat.cs`, from Microsoft's FAT specification) because `DiscUtils.Fat` reads only 8.3
names in capitals; the tests use `DiscUtils.Fat` as an independent FAT writer. The partition tables
(`DiskImagePartitions.cs`: MBR and EBRs, GPT from the UEFI specification, Apple partition map) and the checks of the DMG
trailer and block tables (`DiskImageGuards.cs`) are Filee's own too, so nothing reaches DiscUtils unchecked.

NTFS, HFS+ and APFS are Filee's own readers too, written from the formats' public descriptions (Microsoft's file table
structures, [MS-FSCC] and [MS-XCA]; Apple's TN1150 and Apple File System Reference). Each reads its volume's table or tree
once in order (NTFS and HFS+ build the folders from every file's own parent, so no folder index is trusted); runs and
extents are looked up as a file is read. None replays a journal, and none reads snapshots.

- **NTFS** (`DiskImageNtfs.cs`, `Lznt1.cs`): resident files, runs, holes, valid lengths, LZNT1 compression, attribute lists
  (the file table's own too), hard links as files, long names (the 8.3 one only when there is no other), the changed time.
  Left out: the system's own files, deleted records, alternate data streams, symbolic links, junctions, app links and
  sockets, and cloud files that are not on the disk. A file whose folder is gone goes to `found.000`. An encrypted (EFS)
  file refuses the image, and so does deduplication. Files Windows packed in place (CompactOS, `compact /exe`; `WofStream.cs`:
  XPRESS in pieces of 4, 8 and 16 KB, LZX of 32 KB) are read; 7-Zip gives them as holes, so the test's LZX was checked as
  part of a Windows image, and its XPRESS comes from Windows' own compressor.
- **HFS+ and HFSX** (`DiskImageHfsPlus.cs`): extents past a fork's eighth, hard links and folder links (inside the volume
  only), names composed (NFC). Left out: symbolic links, devices, resource forks, the journal and the hidden link folders.
  The tests use `DiscUtils.HfsPlus` as an independent reader.
- **APFS** (`DiskImageApfs.cs`): the newest valid checkpoint, every volume (a folder each when there are several), hashed
  and plain names, holes, cloned files, hard links. Left out: symbolic links, devices, the system's private files, and files
  whose content is only in iCloud. Encrypted volumes, sealed system volumes, Fusion drives and disks of macOS
  10.12 are refused.
- **HFS** (`DiskImageHfs.cs`, from *Inside Macintosh: Files*): Mac floppies, CDs and disks from before HFS+; the catalog and
  extents trees, names in Mac OS Roman. An HFS volume that only wraps an HFS+ one is read as that. Left out: resource
  forks. 7-Zip reads only the HFS+ volume in a wrapper, not classic HFS, so that part is checked
  against the tests' own builder alone; no old disk was at hand.
- **SquashFS** (`DiskImageSquashFs.cs`, from the kernel's description): version 4.0 with zlib, LZMA, XZ, LZ4 (a decoder of
  Filee's own) or zstd blocks, fragments, blocks of zeros, both kinds of inode. Of an AppImage the image right behind the
  program is read, where its ELF header says the program ends. Left out: symbolic links, devices, extended attributes. 7-Zip
  agrees on the tests' images except LZ4, which it doesn't open: those blocks are checked against the reference library's.
  No image of `mksquashfs` and no real Snap or AppImage was at hand.
- **Android sparse images** (`SparseImageStream.cs`): read as the disk they stand for. `super.img`, whose partitions are
  Android's logical ones, is refused.
- **Files macOS keeps compressed** (`DiskImageDecmpfs.cs`, on both): zlib, LZVN, LZFSE and stored, in the extended attribute
  or in 64 KB chunks in the resource fork.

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

### Where it is still picked

With LibreOffice installed, the Filee renderer on and no other optional engine (Pandoc takes some of these when it is
installed). `LibreOfficeTableTests` works this out from the edges of every format and fails when it changes;
`FILEE_LIBREOFFICE_TABLE` names a file to write the whole table to (every pair of formats with its routes).

| Conversion | Built-in route | Why LibreOffice |
|---|---|---|
| Pages, Numbers, Keynote, WordPerfect, Lotus Word Pro, AbiWord, StarWriter / StarCalc / StarImpress / StarDraw, ClarisWorks, MacWrite, T602, Pocket Word, WPS Spreadsheets and Presentation, Publisher, CorelDRAW, CGM → anything | none | Filee has no reader |
| Word 6.0 / 95 and Works (`.doc`, `.dot`, `.wps`), PowerPoint 95 (`.ppt`), binary Visio (`.vsd`) → anything | none: the check finds them in the file | Filee has no reader |
| anything → DOC, PPT | none | no writer |
| pages of documents, sheets, decks, PDFs and pictures → EMF, WMF | none: the metafile writers take a drawing, not the PDF another step made | drawn from the PDF's ODG |
| PLT, embroidery, palettes, Gerber, Canvas, Excalidraw → EMF, WMF, OTG, FODG; PDF, comics, Canvas → ODP, OTP | none | a step further than the built-in edges lead (they are direct only) |
| EML, MSG, data files, maps → slides | none | too many steps through HTML |
| Word, ODT, RTF, sheets, data and maps → HTML | HWPX writer, then HTML | costs less than the two steps |
| EMF, WMF → SVG, SVGZ, DXF; PLT, embroidery, palettes, Gerber, Canvas, Excalidraw → ODG | through a PDF | costs less than the way through a PDF, which draws the text as outlines |
| ODP → PPTX, PPTX and PPT → ODP, drawings and SVG → ODG, EMF, WMF, PDF: only a file the check names something in | yes; it names what it leaves out | content the built-in route would lose |
| Word documents, ODT, PPTX, ODP and their variants → PDF: only a file the Filee renderer's check names something in, and that LibreOffice doesn't fail on | yes, with a notice | the same |
| XLSX, XLSB, XLS, ODS → PDF: only a workbook `SheetCapabilities` names something in | yes, with a notice | the same |

Nothing in the settings chooses LibreOffice for a PDF: installed, it gets the files Filee's own check names something in
(OLE objects, ActiveX controls, SmartArt without its drawing, ...), and every other file stays with
Filee. Up to 2.x three switches (Settings → Engines → LibreOffice → *Settings*: presentations, Word documents,
spreadsheets → PDF) sent every file of a kind there; what an older settings file still says of them is ignored.

### How it is run

- Each parallel worker gets its own profile under `%APPDATA%\Filee\libreoffice-profiles` (LibreOffice silently
  fails when two conversions share a profile).
- LibreOffice doesn't open HWP or HWPX: Filee reads them itself ([HWP reader](#hwp-reader), [HWPX
  reader](#hwpx-reader)) and writes DOCX, ODT, RTF, HWPX, TXT, Markdown, HTML and EPUB with its own writers; PDF is the
  Filee renderer's, and RTF with the [RTF writer](#rtf-writer). Until settings
  schema 201 LibreOffice opened HWP with the H2Orestart extension (GPL, Java) and a Java runtime downloaded with it
  (about 50 MB, 130 MB on disk); Filee removes the copies an earlier version installed (`EngineInstaller.RemoveRetired`,
  at start-up), and whoever had *Use LibreOffice for HWP·HWPX → PDF* on gets the Filee renderer instead.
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
- When LibreOffice can't load an Office Open XML or OpenDocument file ("source file could not be loaded"), Filee
  converts once more from a copy in the job folder with the same parts in a plainly written ZIP (`PackageRepacker`):
  LibreOffice 26.2 refuses some valid containers, e.g. uncompressed entries with data descriptors (Tencent Docs, #141).
- It is the only reader of rarer formats, converted to PDF and to the editable formats of their kind: Word 6.0 / 95
  and Microsoft Works documents (a `.doc`, `.dot` or `.wps` the [DOC reader](#doc-reader) names as such), WordPerfect,
  Lotus Word Pro, AbiWord, Apple Pages, StarWriter, ClarisWorks / AppleWorks (`.cwk`), MacWrite (`.mcw`), T602
  (`.602`) and Pocket Word (`.psw`) (→ DOCX, ODT, DOC, RTF, TXT, HTML, and on to OTT and FODT); WPS Spreadsheets (ET), Apple Numbers and StarCalc (→ XLSX, ODS, XLS, XLT, CSV, HTML, and on to OTS and FODS); XLSB too, where the built-in reader has no route (→ XLS, XLT) and for a workbook with what the print engine doesn't draw; Apple
  Keynote, WPS Presentation (DPS), StarImpress / StarDraw and PowerPoint 95 and older PPT (→ PPTX, ODP, OTP, PPT);
  Publisher, CorelDRAW, binary Visio (`.vsd`) and CGM (→ ODG, SVG, PNG, EMF, WMF). VSDX, ODP, OTP, FODP, ODG, OTG and FODG
  are read by Filee itself (FODT, OTT, FODS and OTS too, by the text and spreadsheet readers) ([Drawings](#drawings-visio-odg), [ODP / ODG reader](#odp--odg-reader)); LibreOffice keeps
  them when their check names what Filee doesn't draw yet (charts, OLE objects, 3D), and converts them to the editable
  formats (ODP → PPTX, ODG → EMF, …). The `--convert-to`
  filter follows the application that opens the file (checked against LibreOffice's filter registry): Publisher,
  CorelDRAW and Visio open in Draw, CGM in Impress, and "SDA" files in Draw (.sda) or Impress (.sdd). ClarisWorks
  files can also be spreadsheets or drawings; Filee treats them as text documents, the common case. SVG, PNG, EMF
  and WMF export the first page.
- XLS and XLT (`MS Excel 97 Vorlage/Template`) are written by the built-in spreadsheet engine; LibreOffice writes them
  from what only it reads. Its FODT and template filters (`OpenDocument Text Flat XML`, `writer8_template`, `calc8_template`,
  `impress8_template`) stay as edges, but the [forms engine](#opendocument-templates-and-flat-files) costs less.
- SVG opens in Draw only for EMF and WMF, and for ODG when the [drawing engine](#odg-output) checks it off; the vector
  engine keeps SVG → PDF and images. PDF opens in Draw
- XLSB opens in Calc like XLS and XLSX (at the fallback cost; also to OTS, XLS, XLT): Calc never writes XLSB.
  (`draw_pdf_import`) only for SVG and ODG: Draw's SVG export draws every page of a PDF on top of each other, so Filee
  first copies the first page of the preset's page range into a PDF of its own (PDFsharp). EPS and PS reach SVG
  through Ghostscript's PDF; Draw would only show their preview picture.
- Checked with LibreOffice 26.2.6 (`LibreOfficeFormatTests`): FODT, FODS, FODP, FODG, T602 and SVG inputs, the
  template and FODT outputs, XLT read back by the spreadsheet engine, EMF / WMF headers and the one-page PDF → SVG.
  ClarisWorks, MacWrite and Pocket Word are binary formats without sample files in the repository: only their
  filters (`ClarisWorks`, `MacWrite`, `PocketWord File`, all opening in Writer) were checked in the registry.

## Lightweight markup languages

The markup languages that are cheap to own are read and written in-process, without Pandoc. Each has a reader into
the document model in `Hwp/Hwpx/Markup/`, registered in `DocumentReaders` (so the HWPX, DOCX and ODT writers and the
Filee renderer take it: → HWPX, DOCX, ODT, PDF), and a writer from the model. `Text/MarkupConverter.cs` (engine
`markup`) offers every built-in reader's format → each of these languages, and each of them → Markdown
(`MarkdownWriter`, pictures in a `<name>_files` folder), HTML (one page, pictures embedded) and TXT. Its edges cost 8
like the DOCX writer's, below Pandoc's (10 out of a markup language, 11 into one), so the built-in route wins
wherever both exist. LaTeX, AsciiDoc, Typst and man pages (macro and scripting languages) are written here too, from
every built-in reader's format ([below](#latex-asciidoc-typst-and-man-pages)); Pandoc keeps reading them, slides
(PPTX), and RTF and EPUB written straight from a markup language.

What the readers share (`MarkupBlocks`): code blocks are shaded paragraphs as the Markdown and HTML readers make them
(a blank line inside one is an empty shaded run, so a block stays one block), quotes are indented 2000 HWPUNIT per
level, and everything built counts against `DocumentLimits` through a `DocumentBudget` (paragraphs, objects,
nesting), so a small file can't grow into millions of paragraphs.

### Jupyter notebooks

`NotebookReader` reads nbformat 4 (and the older 3, `worksheets`) with `System.Text.Json`, nested at most 64 levels:

- markdown cells through `MarkdownReader` (Markdig), their attachments (`attachment:plot.png`) written to the job's
  media folder and linked as pictures; code and raw cells as code blocks, one per cell; the notebook's
  `metadata.title` is the title;
- the outputs of a code cell follow it indented by `NotebookReader.OutputIndent` (800 HWPUNIT): streams, results and
  errors as code (terminal colour codes removed from tracebacks), PNG, JPEG, GIF and SVG results as pictures (a result
  with a picture is shown as the picture), Markdown results through `MarkdownReader` and HTML results (data frames)
  through `HtmlReader`, else the plain text;
- outputs are where notebooks get big: an output keeps its first 2,000 lines and 200,000 characters and says what was
  left out, all text outputs together stop after 8,000,000 characters with one notice, a picture of more than 32 MB
  or one whose header claims more pixels than `MaxPicturePixels` is left out, and a notebook over 256 MB is refused.
  A cell of more lines than paragraphs are left is refused before it is parsed. JSON that is damaged, not UTF-8 or
  not shaped like a notebook is `InvalidDataException`.

`NotebookWriter` writes nbformat 4.5: code blocks become code cells, the blocks between them markdown cells
(`MarkdownWriter`, a new cell at each heading) with their pictures attached as base64 PNG or JPEG, so the notebook is
one file. What the reader took for a cell's outputs (indented code and pictures right after it) is written back as
outputs (a stdout stream, display data), so notebook → model → notebook keeps cells and outputs; an HTML table result
comes back as a Markdown table in a markdown cell, an error as a stream. The notebook names no kernel.

`tests/Filee.Engines.Tests/NotebookTests.cs` builds the notebooks in code and checks the model, the round trip
(written twice, the same file), the routes with Pandoc assumed installed, DOCX / HWPX / PDF / HTML / Markdown with
Pandoc absent (PDF by the Filee renderer) and the hostile inputs; `DocumentFuzzTests` mutates a notebook's JSON tree
and text (`JsonFuzzer`, `TextFuzzer`).

### OPML

`OpmlReader` reads OPML 1.0 and 2.0 as Pandoc does: each outline is a heading one level below its parent's (past 9
the level stays 9), its `_note` Markdown under it (`MarkdownReader`). An outline of type `link` links its text to
its `url`; a feed in a subscription list (`rss`) links its text to the site (`htmlUrl`) and gets a line with the
feed's address. Text with tags or entities (OPML allows HTML there) is read by `HtmlReader`; `head/title` is the
title. The XML goes through `SafeXml`: no DTD is read (a document with one is refused, so no entity expands and
nothing outside the file is fetched), at most 512 levels and the element limit. `OpmlWriter` writes OPML 2.0 back:
each heading an outline inside the one of the heading above it, the blocks between two headings its `_note` in
Markdown (pictures linked into `<name>_files`), a heading that is one link an outline of type `link`, formatted
heading text as HTML, text before the first heading an outline without text.

### Textile and MediaWiki

Both are read line by line into blocks and inline by inline into runs (`MarkupInlines`): a closing marker is looked
up in a list of the places it can close, made once per paragraph, so a paragraph of a million openers costs
n log n, and emphasis nested more than 8–12 levels is text. Lists nest at most 9 levels; tables, quotes and notes
count against the nesting depth (32), so a page of tables in tables is refused rather than overflowing the stack;
tables are cut at `MaxTableColumns`.

- `TextileReader`: h1.–h6., p., bq., bc. / pre. (code), notextile., ###. (comments, left out), fnN. footnotes (only
  `[N]` with a definition is a reference), the extended `..` forms, `*` / `#` lists (nested, mixed), definition lists,
  tables (`|_.` header cells, `\N` / `/N` spans; the attributes in `()`, `{}`, `[]` are skipped). A line break inside
  a paragraph is a line break, as Textile renders it. Inline: `*strong*`, `**bold**`, `_em_`, `__italic__`,
  `-deleted-`, `+inserted+`, `^sup^`, `~sub~`, `@code@`, `%span%`, `??citation??`, `"links":url`, `["links":url]`,
  `!pictures!` (local files), `==notextile==`, `[*intraword*]`, HTML entities and `<br>`; other tags are dropped.
  Glyphs (smart quotes, dashes, `(c)`) are not replaced: the text stays as written.
- `TextileWriter` writes the same dialect: a character that would open or close markup where it stands becomes an
  HTML entity (`&#42;`), a paragraph that starts like a block signature, list or table gets its first character as
  one, code with blank lines is `bc..` closed by an empty `###.` comment, links are `["text":url]`. Textile has no
  title.
- `MediaWikiReader`: `= headings =`, paragraphs (a single line break is a space), lists (`*`, `#`, mixed; `;` terms,
  `:` indents and continuations), `----`, lines starting with a space and `<pre>` / `<syntaxhighlight>` / `<source>` as
  code, `<blockquote>`, tables (`{|`, `|+` caption, `|-`, `!` / `!!` header cells, `|` / `||`, `colspan` /
  `rowspan`, tables in cells), `''` / `'''` / `'''''` as the wiki toggles them, `[[internal links|text]]` with link
  trails, `[external links text]`, bare URLs, `[[File:…]]` pictures (local files), `<ref>` footnotes (named ones
  reused), `<nowiki>`, the formatting tags and entities. **Templates are not expanded**: `{{…}}` (and parser
  functions) stay in the text as written, nested calls included. Comments, categories, magic words (`__TOC__`) and
  `<references />` are left out.
- `MediaWikiWriter` writes `= headings =`, `<blockquote>`, `*` / `#` lists (`*:` for an item's further paragraphs),
  `<pre>` code, `{| class="wikitable"` tables (a cell with a table, list or code gets its blocks on the lines after
  it), `'''bold'''`, `''italic''`, the `<s>` `<u>` `<sup>` `<sub>` `<code>` tags, `[external links]`,
  `[[relative links|text]]`, `[[File:…]]` pictures and `<ref>` notes with `<references />`. Characters the wiki would
  read as markup are entities. The wiki has no title.

### reStructuredText and Org

Both go through the same machinery as Textile and MediaWiki (`MarkupInlines`, `MarkupTextWriter`); their nesting is
by indentation (reST) or by `#+BEGIN_` blocks and indentation (Org), and each nested quote, list or directive counts
against the nesting depth.

- `RstReader` reads what documents use, as docutils does: section titles by their adornment style (levels in the
  order the styles first appear; a first title in a style of its own is the document's title), paragraphs, `::`
  literal blocks, block quotes, bullet and enumerated lists (`1.`, `a)`, `(iv)`, `#.`), definition and field lists,
  line blocks, doctest blocks, transitions, grid tables with column and row spans (a border under a cell that spans
  rows may start with `|`), simple tables, the `list-table` and `csv-table` directives, `code-block` / `code`,
  `image`, `figure`, the admonitions, `math`, `topic`, `sidebar`, `rubric`; directives that hold no text (`contents`,
  `toctree`, `raw`, `include`, ...) and comments are left out, unknown ones keep their content. Footnotes (`[#]_`,
  `[#label]_`, `[1]_`), hyperlink targets for `` `named`_ `` references and substitutions (`replace::`, `image::`)
  are resolved. Inline: `**strong**`, `*emphasis*`, ``` ``literals`` ```, interpreted text (italic, as docutils
  shows a title reference), the roles `:sub:` `:sup:` `:code:` `:literal:` `:emphasis:` `:strong:` `:math:` (others
  keep their text), `` `links <url>`__ ``, standalone URLs and backslash escapes, with reST's rules for where inline
  markup may start and end.
- `RstWriter` writes the title over- and underlined with `=`, section titles underlined `= - ~ ^ " ' ` : .` by level
  (as wide as the title, East Asian characters counting two columns), line blocks for paragraphs with line breaks,
  indented quotes, lists with their nested lists indented under the item, `::` literal blocks, grid tables with their
  spans, `[#]_` footnotes and pictures as `|imageN|` substitutions. reST has no underline or strike-through (that text
  stays plain) and no nested inline markup (bold and italic at once is bold). Markup characters in text are escaped
  with a backslash, and inline markup next to a letter is set off with `\ ` (an escaped space, which is nothing).
- `OrgReader`: headlines (TODO keywords and priorities stay text, tags and planning lines go), paragraphs, lists by
  indentation (check boxes as ☐ / ☑, `term :: description`), `#+BEGIN_SRC` / `EXAMPLE` / `QUOTE` / `VERSE` /
  `CENTER`, `: ` fixed-width lines, tables (`|---+---|` under the header rows), `-----` rules, footnotes (`[fn:N]` and
  inline `[fn::text]`), `#+TITLE`; drawers, comments and other keywords are left out. Inline: `*bold*`, `/italic/`,
  `_underline_`, `+strike+`, `=verbatim=`, `~code~` with Org's rules for where emphasis may start and end,
  `[[links][text]]`, `[[file:pictures]]`, bare URLs, `x^{sup}` / `x_{sub}`, `\\` line ends.
- `OrgWriter` writes the same; a character that would read as markup where it stands gets a zero-width space next
  to it, as Org's manual suggests (the reader takes them out again), and code lines starting with `*` or `#+` get
  Org's `,`. Merged table cells keep their text in the first position.

### DocBook

`DocBookReader` reads DocBook 5 and the element names of 4.x through `SafeXml` (depth and element limits; no DTD is
ever processed). A DocBook 4 document's DOCTYPE that only names the OASIS DTD is left out before the XML is read; one
with an internal subset (entity declarations, the billion-laughs and external-entity attacks) is refused, and so is
any entity only the DTD would have defined (`&nbsp;`), with a message saying so.

- Sections (book, article, chapter, appendix, preface, part, section, sect1–sect5, simplesect, refsect...) become
  headings one level deeper each; the root's title is the document's; `bridgehead` is a heading of its own; ids
  become bookmarks where a link points at them.
- Blocks: para / simpara (split around the lists and tables DocBook lets stand in a para), formalpara, blockquote
  with its attribution, programlisting / screen / synopsis (code), literallayout (lines; `monospaced` as code),
  itemizedlist / orderedlist (numeration, startingnumber), variablelist, simplelist, procedure (steps as a numbered
  list), the admonitions, example, figure, sidebar, epigraph, equation; unknown elements keep their text.
- Tables in CALS form (tgroup, colspec, namest / nameend, colname, morerows, thead) and HTML form (tr, td, th,
  colspan, rowspan); `cols` is cut at `MaxTableColumns`.
- Inline: emphasis (roles bold, strong, underline, strikethrough), literal and the code-like elements (command,
  filename, option, ...), superscript, subscript, quote, citetitle, firstterm, trademark, footnote, link
  (`xlink:href`, `linkend`), ulink, xref, email, anchor and inlinemediaobject; indexterm and remark are left out.

`DocBookWriter` writes an article in the DocBook 5 namespace (Pandoc's docbook5 writer's shape): headings as nested
sections, para (literallayout for line breaks), blockquote, itemizedlist / orderedlist with numeration and nested
lists inside the items, programlisting, CALS informaltable with colspecs, spans and a thead, mediaobject /
inlinemediaobject pictures (linked into `<name>_files`), footnotes, links, anchors and emphasis roles.

`OpmlTests`, `TextileTests`, `MediaWikiTests`, `RstTests`, `OrgTests` and `DocBookTests` build their pages in code and check the model, the round trip
(format → model → format → model gives the same `MarkupShape`, and text that looks like markup stays text), DOCX /
HWPX / PDF / HTML / Markdown with Pandoc absent and the hostile inputs (DTDs and entity expansion, nesting, a
million openers, wide and long tables); `DocumentFuzzTests` mutates each.

### LaTeX, AsciiDoc, Typst and man pages

Written, not read (`MarkupConverter.WriteOnly`, cost 8 like the other writers, below Pandoc's 11): `LatexWriter`,
`AsciiDocWriter`, `TypstWriter` and `ManWriter` in `Hwp/Hwpx/Markup/`, on the walk the other text markup writers
share (`MarkupTextWriter`: `Nesting.Limit` first, the table grid and text caps of `MarkupWriteBudget`, cancellation
between blocks). The result is written through a temporary file beside it.

- **LaTeX**: a whole article for pdfLaTeX, XeLaTeX or LuaLaTeX (`iftex`: fontenc / inputenc or fontspec; xeCJK or
  luatexja when there is CJK text, which needs XeLaTeX or LuaLaTeX). The preamble loads only what the body uses:
  amsmath / amssymb, graphicx (pictures no wider than the text), longtable / array / multirow, ulem, hyperref.
  Unnumbered `\section` … `\subparagraph`, `quote`, itemize / enumerate to LaTeX's four levels (numbers as item
  labels), `verbatim` (typewriter lines in table cells or when the code holds `\end{verbatim}`), longtable (tabular
  in a cell) with p columns, `\multicolumn`, `\multirow` and `\cline` rules that leave merged cells open, header
  rows repeated, `\href`, `\includegraphics`, `\footnote`. Every special character is escaped (`\ { } $ & # _ % ~
  ^`, brackets braced so `\` and `\item` don't take them as options, `< > | "` and backticks, the `--` `''`
  ligatures).
- **AsciiDoc** (Asciidoctor): `= Title`, `:stem: latexmath` when there are equations, `==` sections, `+` line
  breaks, `____` quotes, `*` / `.` lists (`[start=N]`), `----` listings (callouts and preprocessor directives
  defused), `|===` tables with `2.3+|` spans and `a|` cells holding blocks (one nested `!===` level), roles for
  underline and strike, `link:++…++[…]`, `image:`, `footnote:[…]`. Text that would format, substitute, link or start a
  block goes into `++passthroughs++`, `{plus}` / `{vbar}`, or gets `{empty}` at the line start.
- **Typst** (0.11 or later): `#set document`, `=` headings, `\` line breaks, `#quote`, `-` / `N.` lists, raw blocks,
  `#table` with `table.header` and `table.cell(colspan:, rowspan:)`, `#strong` `#emph` `#underline` `#strike`
  `#super` `#sub` `#highlight`, `#link`, `#image`, `#footnote`; every markup character escaped.
- **man**: `.TH`, `.SH` / `.SS`, `.PP`, `.RS` / `.RE`, `.IP` items, `.EX` / `.EE`, tbl tables (`s` and `^` for
  merged cells, `T{ … T}` cells), fonts `\fB \fI \f(CR`, links as text and `<URL>`, footnotes under NOTES. ASCII
  only (`\e`, `\-`, `\(dq`, `\(aq`, `\[uXXXX]`); a line that would be a request gets `\&`. No pictures.
- Equations: TeX (`$…$`, `\[…\]`; a source that is a display environment of its own as it is) in LaTeX, Markdown and
  AsciiDoc, from the equation's TeX source or written from its tree by `Hwp/Hwpx/TexMathWriter.cs` (Word math, 한글
  equations, MathML: symbols by the commands `LatexMath` reads, amsmath environments, `\text` for words);
  `Hwp/Hwpx/TypstMathWriter.cs` writes Typst's own math (`frac(a, b)`, `x_(i)^(2)`, `mat(…)`, `cases(…)`, Unicode
  symbols, escaped syntax). man pages get the linear text. A tree deeper than 256 levels keeps its text.

`MacroMarkupWriterTests` builds one model in code with all of the above and checks each language's text and
structure (balanced braces and environments, requests, brackets), the routes and cancellation; `TexMathWriterTests`
reads TeX, writes it back and reads it again to the same tree, and reads Markdown written from Word and 한글 equations
back as the same equations; `MarkupWriterLimitTests` puts the four writers through its hostile models.

### Mind maps

`MindMapReader` (#1543, #1004, #2375) reads FreeMind / Freeplane (`.mm`), XMind (`.xmind`) and MindManager (`.mmap`,
templates `.mmat`) maps. **→ PDF, SVG, PNG** the map is drawn (`MindMaps/`, through the drawing converter, below); everywhere else it is an **outline**: its topics
become the document's structure, so every document writer takes it (DOCX, ODT, HWPX, slides) and `MarkupConverter`
writes it as Markdown, HTML, TXT and OPML. All are read only (`Writable: false`, rule 5 of
[FORMAT-RULES](FORMAT-RULES.md)) and sit on the documents donut (settings v158, MindManager v168).

- The central topic is heading 1 and the document's title, its main topics heading 2, their subtopics heading 3;
  deeper topics are bulleted lists, a level deeper per topic (past nine levels they stay at the ninth). Into OPML every
  topic is a heading instead (one level per topic, past 9 at 9), so the outline keeps the whole tree.
- A topic's notes (and Freeplane's details, first) follow it as paragraphs, a list item's as its continuation;
  headings inside a note become plain paragraphs, so they don't take a place in the outline. Freeplane attributes
  follow as `name: value` lines, XMind labels as `Labels: a, b`.
- Icons and markers with an obvious symbol come before the topic's text: priorities as ① … ⑨, done ✓, cancel ×, a
  task under way ◑, star ★, arrows, `?`, `!`, ⚠ (symbols the bundled CJK fonts have). Others are left out.
- Links to the web, mail and files stay links; a link to another topic (`#ID`, XMind's `xmind:#id`) points at a
  bookmark on that topic; other schemes (`javascript:`, ...) and links to no topic keep only the text.
- FreeMind / Freeplane: `<map>` with nested `<node>` elements; the text is `TEXT` (or `LOCALIZED_TEXT`, or the
  rich text `richcontent TYPE="NODE"` as HTML, with its pictures after the line), notes and details are HTML or
  Freeplane's plain text / Markdown. A `.mm` that isn't XML is Objective-C++ source, read as plain text.
- XMind: `content.json` (XMind Zen, 2020 and later: sheets, `rootTopic`, children attached, detached, summary and
  callout, `notes.realHTML` or `notes.plain`, `href`, `labels`, `markers`, `image`) wins over `content.xml` (XMind 8
  and before, which newer files keep only as a stub saying to update XMind). A topic's picture (`xap:resources/…`,
  `xap:attachments/…`) is unpacked and follows the topic. Each sheet after the first starts a new page; an untitled
  central topic takes the sheet's title. A file saved with a password (`encryption-data` or `encryptionData` in its
  manifest) is refused with `error.xmind_password`, one that isn't an XMind map (not a ZIP, no content, content that
  can't be read, a JSON string escaping half a surrogate pair) with `error.xmind_not_xmind`, and a map with nothing to
  draw with `error.xmind_empty`, as 2.x refused them.
- MindManager (`Markup/MindMapReader.MindManager.cs`, `MindMaps/MindManagerStyles.cs`): the package's `Document.xml`
  (`ap:Map`; its schema travels in the file's own `xsd/` folder). Floating topics (`ap:FloatingTopics` of the central
  topic) follow the branches in the order of their arrows, from the ones no arrow points to on; a flowchart is a map of
  floating topics whose central topic is empty, which is left out, so each of them is a heading 1. Every arrow is a line
  under its topic (`→ Pay (Yes)`), as are dates, resources, properties, a topic's table (`a | b`), attachments' names and
  the names of icons without a symbol; notes (XHTML) and comments follow as notes, tags as `Labels: a, b`, what shapes
  behind the topics say comes last. Refused: a package whose `Document.xml` is encrypted
  (`error.mindmanager_password`), a file that isn't a map or can't be read (`error.mindmanager_not_map`, whose text names
  a password too: how MindManager protects a file isn't known here) and a map without topics
  (`error.mindmanager_empty`). Not read: pictures in notes, charts, slides and formulas.
- Freeplane's external pictures (`hook NAME="ExternalObject"`) follow their topic too, read only from inside the
  map's folder (`DocumentFiles`). Not in the outline: the map's layout, colours, relationships, boundaries, arrow links
  and clouds (the drawing has them); not read at all: XMind's audio notes.
- Untrusted input: the `.mm` and `content.xml` go through `SafeXml` (no DTD, depth and element limits), the package
  through `DocumentPackage` (part, package and inflate limits), `content.json` is checked for nesting deeper than
  three JSON levels per allowed topic level before `JsonDocument` reads it, and both trees are walked with a stack of
  their own rather than by recursion. Paragraphs and pictures count against `DocumentLimits`.

**The drawn map** (`MindMaps/MindMapDrawing.cs`, `MindMapPages`, a fixed-page format of `Drawings/DrawingFormats.cs` at
cost 0, so it wins over the Filee renderer's outline → PDF; a `.mm` that isn't XML, Objective-C++ source, becomes
pages of its text laid out by the Filee renderer):

- A page per sheet, sized to its map with a 30 pt margin; a map wider or taller than PDF's 200 inches (14,400 pt) is
  scaled down to fit. Pictures go on from the page (resolution lowered past 200 million pixels), SVG as outlines.
- Layout: the central topic in the middle; main topics half on the right (the first ones) and half on the left
  (XMind's map structures and any structure Filee doesn't know, bottom to top on the left for the clockwise one;
  FreeMind's `POSITION` where set), all on the right for XMind's logic, tree, fishbone and timeline structures (all
  left for the `.left` ones). Each topic's subtopics are stacked beside it and centred on it, every subtree in a band of
  its own, so no two topics overlap. XMind's org charts go down: each topic centred over the row of its subtopics,
  joined by elbows, as 2.x drew them.
- Topics: the text (rich text keeps its formatting) wrapped at 260 / 220 / 200 pt by level, markers' symbols before
  it, an XMind equation (an extension whose provider names math; its TeX through `LatexMath`) under it, then its
  labels and its web link (clickable in a PDF) on smaller lines, the picture above it, and a small sheet beside it when
  the topic has a note (as the apps and 2.7.0 mark it; the note's text is in the outline). Shapes: rounded, rectangle, ellipse, diamond, hexagon, parallelogram, stadium, underline (FreeMind's fork)
  or none. The file's look: XMind's topic styles and the sheet's theme (`content.json` `style.properties` / `theme`,
  `content.xml` with `styles.xml`, its theme's default styles), fill, text colour, border, font, size, bold, italic,
  shape, line colour, width and kind (curve, straight, elbow), `multi-line-colors`; FreeMind's `COLOR`,
  `BACKGROUND_COLOR`, `STYLE`, `font` and `edge` (inherited down the branch). What it leaves out: a colour per main
  branch, the main topics boxed in a tint of it, subtopics underlined in it, a dark central topic.
- Folded branches (FreeMind `FOLDED`, XMind `branch: folded`) are drawn folded: the subtopics hidden, their count in
  a circle; a relationship to a hidden topic ends at its folded one.
- XMind relationships and FreeMind / Freeplane arrow links: curves bowed away from the central topic with their
  arrowheads (dashed for XMind) and title, placed on the curve where it covers no topic; the control points the files
  keep belong to the apps' own layout and aren't used. XMind boundaries around a range of subtopics or a whole branch
  (dashed, tinted, the title in a tab), summaries (a brace and the summary topic beyond it), floating topics where the
  file puts them or in rows below the map when that would cover it; FreeMind / Freeplane clouds behind a branch. Room
  is kept in the bands for clouds and boundaries.
- MindManager maps (`MindMapDrawing.Places.cs`) keep more of the file's own drawing, so a **flowchart** looks as it does
  in the app (checked against a reporter's screenshot of MindManager 26, #2375):
  - Floating topics stand at their `ap:Offset` (millimetres from the central topic's centre to the topic's), never moved
    for each other; one that would cover a branch Filee laid out itself goes straight up or down until it is free.
  - Boxes are sized as MindManager does: the text wraps at the topic's width (a word is never broken for it), margins and
    padding from the file, a diamond 1.3 times as wide as high around its content, a capsule its height wider, or the
    file's fixed size. Shapes include the flowchart ones (data, database, predefined process, document, octagon, circle).
  - Look: the topic's own values, its named style, then the defaults of its place (central, main, subtopics by level,
    floating, callout, sticky note, org chart).
  - Icons before the text (`MindMapIcons.cs`): progress, priorities 1 to 9 and 37 stock icons drawn by Filee, the map's
    own ones from their files (`.ico` as PNG); any other stock icon is written under the topic by name. Dates, resources,
    properties and table rows stand there too, a picture on the side of the text the file names.
  - Arrows between floating topics leave and reach the side their handle names, in right angles, straight, angled or
    curved, with the file's heads, dash, width and colour and the topics on them at the middle of the line; arrows to the
    branches of an ordinary map take the drawing's own curve.
  - `ap:BackgroundObjects` lie behind: boxes, circles, dividers, texts, pictures, swimlanes and tables with their titles,
    arrows, stars and the like. Their `ap:Position` is taken as the centre, as a topic's is; no file with one was seen.
  - Vertical growth is an org chart, `Left` / `Right` growth one side, a main topic's offset names its side otherwise.
  - Not drawn: line jumps, automatic routing around topics, shadows, 3D looks and background pictures.
- Untrusted input: the reader's limits, then at most 20,000 topics and 20,000 relationships, boundaries and summaries
  drawn (`DocumentLimits`' error; relationships past that are refused while reading); the tree is walked with stacks
  of its own; numbers in styles are kept to 0–400 pt and colours to `#rgb` / `#rrggbb` / `#rrggbbaa`.
- Not drawn yet: Freeplane's map styles (`MapStyle` hook, `STYLE_REF`), XMind's fishbone, timeline and matrix
  structures (drawn as logic to the right), tapered branches, notes (2.x put a small mark on a topic with notes) and
  audio notes, and XMind's own control
  points.

`MindMapTests` builds a Freeplane map, an XMind Zen and an XMind 8 package in code and checks the outline, notes,
links, bookmarks, symbols, pictures and sheets, the routes, the conversions to DOCX / HWPX / HTML / Markdown / PDF /
TXT / OPML without Pandoc and the hostile inputs (DTDs, a hundred thousand levels of nesting in XML and JSON, too
many topics, an oversized part, a ZIP bomb); `MindMapFuzzTests` mutates the map, the packages and `content.json`.
`MindManagerTests` (maps written by `MindManagerMaps`) checks the flowchart's places, sizes, icons and arrows, an ordinary
map with notes, tags, tables, a boundary, a summary and swimlanes, both outlines, the routes (the same as XMind's) and the
refusals.
`MindMapDrawingTests` builds styled Freeplane, XMind Zen and XMind 8 maps and checks the layout (sides, no overlaps,
wrapping, folding, the page size and its cap), the colours and shapes, clouds, arrow links, relationships, boundaries,
summaries, floating topics, pictures and equations, the routes and the PDF / PNG / SVG conversions, and the hostile maps
(too many topics or relationships, absurd numbers, deep nesting).

## Pandoc

`Office/PandocConverter.cs` runs Pandoc for the markup languages Filee doesn't read itself: LaTeX, AsciiDoc
(`.adoc`, `.asciidoc`), Typst (`.typ`) and man pages (`.man`) — macro and scripting languages (Filee writes them
itself, [above](#latex-asciidoc-typst-and-man-pages): Pandoc reads them and converts between them). Pandoc 3.12 also
reads and writes reStructuredText, Org (`.org`), MediaWiki (`.mediawiki`, `.wiki`), DocBook (`.dbk`, `.docbook`;
written as DocBook 5), Jupyter notebooks (`.ipynb`), Textile (`.textile`) and OPML (`.opml`), but Filee reads and
writes those itself ([above](#lightweight-markup-languages)) and its routes win; Pandoc's stay for RTF and EPUB
written straight from them, and as the only way between them and LaTeX, AsciiDoc, Typst or man.

- Each converts to and from Markdown, HTML, DOCX and ODT and into each other, and to RTF, EPUB and TXT. Through
  Pandoc's JSON AST they are also read by the HWPX writer, so they reach HWPX and HWP, and PDF by the Filee renderer.
  There is no PDF through Pandoc itself (that would need a TeX or Typst engine).
- Edges into a markup language cost 11, one more than into Markdown, so a route with a Pandoc step in the middle
  (an e-mail's HTML → ? → RTF) stays on Markdown.
- Markdown, reStructuredText, Org, AsciiDoc, Typst, MediaWiki, Textile and notebooks → **PPTX** with Pandoc's
  PowerPoint writer (a slide per heading). These edges cost 20: with LibreOffice's cheap PPTX → PDF, Markdown → PPTX
  → PDF would otherwise beat Markdown → HWPX → PDF. The built-in [PPTX writer](#pptx-writer) costs less (8) and takes
  Markdown always and the markup languages once Pandoc is installed (Pandoc's AST feeds it), so Pandoc's slides are
  left for a planner that only assumes Pandoc (what a download would enable).
- Extensions that mean other things are not claimed: man pages only as `.man` (`.1` … `.9` are also rotated logs,
  `app.log.1`), DocBook as `.dbk` / `.docbook`, never every `.xml`.
- DocBook, man pages, OPML, Typst, HTML and LaTeX are written with `--standalone` (a root element, a `.TH` header,
  a preamble), the text formats extract pictures into `<name>_files` next to the result (Markdown with *Leave out
  pictures* gets none: a Lua filter drops them).
- Pictures are linked relative to the result (`<name>_files/media/…`; Pandoc runs in the result's folder), so both can
  be moved together. EMF and WMF pictures, common in Word documents, become PNG (drawn by the [metafile
  renderer](#emf--wmf-renderer); one that can't be drawn stays).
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
| ASS / SSA | `Dialogue:` lines in the order of the `Format:` line; `\i \b \u \c`, bold/italic/underline styles, `\N`; drawings (`\p1`) and comments left out, shadow layers merged | ASS v4.00+ for 1920 × 1080, one "Default" style, override codes (SSA is read only) |
| WebVTT | NOTE / STYLE / REGION blocks skipped, cue settings ignored, `<i> <b> <u>`, the colour classes (`<c.yellow>`), entities; voices and timestamps dropped | UTF-8, the basic colour classes, text escaped |
| SAMI (SMI) | hand-made HTML: unquoted attributes, unclosed `<SYNC>` / `<P>`, `&nbsp` with or without `;`; of several languages (KRCC, ENCC, …) the one with the most lines | one class from the text's language (KRCC for Korean), `&nbsp;` where the screen goes blank, UTF-8 with BOM |
| LRC | `[mm:ss.xx]` (several per line), `[ti:]`, `[offset:]`, enhanced word times dropped; a line lasts until the next one | plain text, lines joined, an empty time line where the screen goes blank |
| KRC (`.krc`, read only, #1296) | KuGou Music lyrics: after the `krc1` header, zlib data behind the fixed XOR layer every KuGou file shares (packing, no key or account), unpacked to at most 16 MB of text. One cue per `[start,duration]` line (milliseconds), so it lasts as long as the file says; the word times (`<offset,duration,0>`) are dropped. `[ti:]` and `[offset:]` as in LRC; other tags, and the translations in `[language:]`, are skipped. A file without the header, or whose packed text doesn't unpack, fails with a clear message | — |
| TTML / DFXP | TTML 1 and the 2006 DFXP namespace; times relative to their parents; clock, frames (`ttp:frameRate`), ticks and offset times; spans and referenced styles | TTML 1 with a bottom region and tts: spans |
| MicroDVD (.sub) | `{frame}{frame}text` with the rate of a `{1}{1}25` first line (else 23.976), `\|` between lines, `{y:i}` / `{c:$BBGGRR}`; VobSub `.sub` (pictures) and SubViewer fail with a clear message | 23.976 fps, first line states it, plain text, `{Y:i}` for all-italic cues |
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

Built in (#346), in `Djvu/`, written from the DjVu v3 specification (engine id `djvu`, format id `djvu` for `.djvu`
and `.djv`, and `.iw4` / `.iw44` for standalone IW44 pictures, documents donut; settings v166 teaches existing
libraries the two picture extensions). `DjvuConverter` turns a DjVu document into **PDF** (every page) and into **PNG, JPG and
TIFF** pictures of its pages (the PDF options' page range, each page at its own resolution, then the image options;
TIFF holds every page in one file). Other targets (DOCX, TXT, …) go on from the PDF.

- **Container:** IFF85 (`AT&T`, then a FORM chunk). One page (`FORM:DJVU`) or a multi-page document (`FORM:DJVM`):
  the `DIRM` directory (versions 0 and 1, its BZZ tables of sizes, flags, ids, names and titles) lists the components
  — pages, included files (`FORM:DJVI`) and thumbnails (skipped) — and `NAVM` holds the bookmarks. A **bundled**
  document has the components at offsets in the file. An **indirect** one names them as separate files next to its
  index file: each is read only from below the index file's folder (a name with `..`, a drive, a root, a `:`, a
  Windows device name, or a path through a symbolic link or junction counts as missing), with the same limits as a
  bundled document. A missing page or included file (or one outside that folder) refuses the document with
  `error.djvu_indirect`, which says a page file is missing or can't be opened and to keep the files together in one
  folder; missing thumbnails don't matter. A file cut short keeps the chunks it still holds.
- **Page:** `INFO` (size, resolution 25–6000 dpi, else 300; rotation → the PDF page's `/Rotate`, the picture turned),
  `INCL` (followed depth first, each file once, so include loops end), the mask `Sjbz` with its shared dictionary
  `Djbz` (in the page or an included file; a dictionary may build on another; decoded once per file and kept for the
  next pages) or the G4 mask `Smmr` (whole or in stripes, black and white possibly swapped), the background `BG44` (or
  `BGjp`), foreground colours `FG44` (or `FGjp`) or the palette `FGbz` (colours and a colour per shape), hidden text
  `TXTz` / `TXTa` (a zone above the line level without smaller zones — a page whose text has only its page zone — is
  cut into its text's lines, stacked evenly down its box), and the annotations `ANTa` / `ANTz` (the page's and its
  included files', the page's own first): hyperlinks, the initial zoom and display mode, the viewer's background colour
  and metadata. A standalone IW44 picture (`FORM:PM44` in colour, `FORM:BM44` in grey) reads as a one-page document at
  100 dpi whose page is the picture.
- **Decoders:** the ZP-coder (the specification's probability table), BZZ (block sort transform, move-to-front with
  the specification's rank estimator), JB2 (all record types: new shapes coded directly, refinements against library
  shapes, copies, non-mark data, comments, dictionary requests and number-coder resets), IW44 (luminance and
  chrominance maps of 32 × 32 blocks, all bands and slices over several chunks, chrominance at half resolution or
  starting late, the backward lifting transform, the YCbCr transform; grey pictures) and CCITT G4 (`CcittG4`, written
  from ITU-T T.6 and T.4's code tables; also the PDF writer's encoder).
- **Links and bookmarks:** a `(maparea url comment area …)` annotation with a `rect`, `oval`, `text` or `poly` area
  (a polygon by its bounding box; lines aren't links) becomes a PDF link annotation. `#…` URLs go to a page — by its
  id, name or title in the directory, its number from 1, or `#+n` / `#-n` pages from the link's page; other URLs only
  when they are `http`, `https`, `ftp` or `mailto` addresses (a URI action), so `javascript:`, `file:`, relative files
  and the like are no links. The bookmarks become the PDF outline (the first level open, at most 32 levels; deeper
  ones go in at the 32nd); a bookmark Filee can't follow keeps its title without an action.
- **Initial view and metadata** (the first page's annotations): `(zoom dN)` becomes the PDF's open action at N %
  (`/XYZ`), `width` `/FitH`, `page` and `stretch` `/Fit`, `one2one` the zoom that shows one page pixel per pixel of a
  96 dpi screen; `(metadata (Title …) (Author …) (Subject …) (Keywords …))` fills the document information. The display
  mode (`color`, `bw`, `fore`, `back`) and `(background #RRGGBB)` — the colour of the viewer around the page — have
  no PDF counterpart and are read but not written (the PDF keeps every layer).
- **Composition:** the background scaled up to the page (bilinear, by the reduction its size gives), then each mask
  pixel in its foreground colour (the FG44 picture, the shape's palette colour, or black); white without a background.
- **PDF:** the layers stay layers (`DjvuPdfWriter`), so a scanned book stays small: the background as a JPEG at its
  own resolution, the mask as 1-bit image masks painted in their colour — one per palette colour, or the FG44 picture
  shown through the mask (explicit masking). Each mask is coded the smallest of three ways: **JBIG2** (`Jbig2Encoder`,
  written from ITU-T T.88: the mask's JB2 shapes become a symbol dictionary and an immediate text region places them,
  all MQ-coded — symbol heights and widths, generic template 0 bitmaps, strips of four rows, symbol ids), **CCITT G4**
  (`/CCITTFaxDecode`, `/K -1`), or **Flate** (finely dithered pictures neither packs well). A text page's mask is
  about the DjVu file's own size: the DjVu 3 specification (472 KB) went from 6.0 MB to 1.45 MB, a 115-page scanned
  book (732 KB) from 13.9 MB to 1.5 MB. The masks draw exactly as before (checked pixel for pixel with PDFtoImage).
  Pages whose masks build on the same shared dictionary (`Djbz`) refer to one **`/JBIG2Globals`** stream holding its
  shapes (`Jbig2Globals`, `Jbig2SharedShapes`): every shape has its symbol id when a page first builds on the
  dictionary, and the stream, written last, holds the bitmaps of the shapes the pages drew — shapes they only refined
  stay empty symbols of no width. The JBIG2 masks alone went from 446 KB to 319 KB for the DjVu 3 specification and
  from 972 KB to 480 KB for the 115-page book. Every JBIG2 mask of 14 sample documents was decoded by pdf.js 2.10 (an
  independent decoder, offline) and by Filee's own decoder and matched the page's mask bit for bit. A page with more
  than 64 palette colours is one JPEG. The hidden
  text's lines and words become an invisible text layer (the OCR layer's glyphless font, `Ocr/OcrTextLayer.cs`), so
  the PDF can be searched and its text copied in any script.
- **Limits** (`DjvuLimits`; pages, components, bytes and pixels refused with `error.document_too_large`, the rest
  with `error.document_too_complex`): 20,000 pages and 40,000 components; 64 MB per
  chunk and per BZZ stream; 150 million pixels per page; 64 million pixels per IW44 picture and 10,000 slices;
  2 million shapes, 4 million placed shapes and 400 million shape pixels per mask (counted before a shape is
  allocated); 20 million number-coder cells; 2 million text zones; 65,535 palette colours; 1 million parts (brackets,
  words, strings) of one page's annotations. Annotations nested more than 64 deep or not balanced count as damage and
  leave the page without links. Decoding is iterative (no recursion over files, zones, annotations or bookmarks) and
  checks cancellation.
- **Left out:** JPEG 2000 layers (`BG2k`, `FG2k`) and JPEG layers Skia can't decode are counted as pictures left out
  in the file's result. The DjVu v3 specification doesn't define `BG2k` / `FG2k`, and no DjVu encoder Filee knows
  writes them (none of the sample documents has one), so they stay a name only. Not read: highlights and borders of
  the annotations, and thumbnails (`TH44`; PDF viewers draw their own).
- **EPS / PostScript:** DjVu → EPS goes through the PDF; the PostScript writer decodes the JBIG2 masks with Filee's
  JBIG2 decoder and writes them as image masks of their bits (see [PDF → PostScript and EPS](#pdf--postscript-and-eps)), so a DjVu page
  stays vector-sharp and small instead of becoming a picture of the page.
- Tests (`DjvuTests.cs`, `DjvuFuzzTests.cs`) build every file in code: `DjvuBuilder.cs` has encoders for each piece
  (ZP-coder, BZZ, JB2, IW44 with the forward transform, text zones, palettes, bookmarks, annotations, Smmr masks, the
  bundled directory and indirect documents). The PDF's JBIG2, G4 and Flate masks are drawn back with PDFtoImage
  (pdfium's own decoders) and compared with the page. `Jbig2Tests.cs` checks Filee's JBIG2 decoder on Jbig2Encoder's
  masks (also with shared globals), generic regions of every template, MMR, refinement and striped pages, and hostile
  streams; the fuzz tests also mutate JBIG2 streams.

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
  | NUT | FFV1 lossless video + 16-bit PCM audio |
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

  Read only (FFmpeg's decoders): APE (Monkey's Audio), Musepack (MPC), TAK, DSF and DFF (DSD), DTS, Speex (SPX) and the
  formats above. No encoder for them is in the build, or (DTS) only an experimental one.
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
  (`MediaEncoding.Remuxable`: H.264/HEVC + AAC, ALAC, AC-3, E-AC-3 or MP3 for MP4/M4V/MOV, also ProRes and PCM for
  MOV; H.264/HEVC/VP9/AV1 with most audio for MKV; VP8/VP9/AV1 + Opus/Vorbis for WebM; H.264/HEVC for TS/M2TS),
  the streams are copied (`-c copy`). An iPhone MOV becomes an MP4 in seconds, frame for frame, with 10-bit HDR
  (HLG, Dolby Vision's HLG base), rotation and colour tags kept. HEVC gets the `hvc1` tag Apple players need. Video
  is copied only in a pixel format players decode (4:2:0, 8 or 10 bits; ProRes as it is) and when no scaling down
  is needed; audio only when no bitrate or other channel count is set. Quality *Small* always re-encodes (the user
  asked for a smaller file); *High* and *Balanced* only set how a stream that has to be encoded is encoded. A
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
  10, 10-bit AV1 Main) with their colour tags when the encoder passes a 10-bit test encode, otherwise x265 / SVT-AV1
  encode them. AV1 gets no `-profile:v` (every encoder picks Main; `av1_nvenc` has no such option) and no tag (`av01`
  in MP4/M4V, as written to MKV and WebM). HEVC keeps the `hvc1` tag in MP4/M4V/MOV. GOP length and B-frames are
  left to each encoder's defaults, as for H.264 and HEVC. When a hardware encode fails anyway (a picture too large for
  the chip, a driver error), the partial output is deleted and the file is encoded again — first without the graphics
  chip's decoder, keeping the encoder, when the chip was decoding it too, and with x264/x265/SVT-AV1 if that fails as
  well; that is logged, not shown as a failure.

  On NVIDIA the **decoding is on the chip too** (`HardwareVideo.GpuFrames`): `-hwaccel cuda -hwaccel_output_format
  cuda` before the input hands NVDEC's pictures straight to NVENC, and `scale_cuda` scales them there, so the CPU
  neither decodes nor copies them (1080p HEVC converts about three times faster, and the cores stay free for
  everything else). A phone's rotation note is turned with `transpose_cuda` and the tag dropped (`-display_rotation
  0`), so no player turns the picture again. Where something in between needs system memory the usual path stays — a
  crop (`crop_cuda` would be needed), 4:2:2 / 4:4:4, anamorphic pictures, a 180° note (this FFmpeg has no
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
