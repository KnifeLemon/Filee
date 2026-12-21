# Conversion engines

Verto is a personal fork of [Filee](https://github.com/KnifeLemon/Filee) by Myeonggu Kim (KnifeLemon),
trimmed to documents, PDFs, images, spreadsheets, and Markdown on Windows. This page lists the engines
that actually ship in Verto. The upstream engine catalogue, covering the many formats Verto removed
(video, audio, archives, ebooks, CAD, OCR, and more), lives in the
[Filee repository](https://github.com/KnifeLemon/Filee/blob/main/docs/ENGINES.md).

Every converter is registered in one place, `EngineRegistry.CreateAll`
(`src/Filee.Engines/EngineRegistry.cs`). The route planner chains converters automatically, so one engine
can unlock several conversions through a bridge format. Settings, Engines shows each engine's status and
lets the priority be changed; higher wins when two engines can do the same conversion.

| Engine | How it gets there | Handles |
|---|---|---|
| ImageMagick (Magick.NET) | built in (library) | PNG, JPG, WEBP, GIF, TIFF, SVG input, PSD, HEIC as input, and the other common image formats, converted between each other and to PDF |
| Windows Imaging Component | part of Windows | Image formats Windows itself decodes, as a fallback next to ImageMagick |
| Vector (Svg.Skia) | built in (library) | SVG to PNG and PDF, and tracing a raster image to SVG |
| ICNS | built in | Images to and from `.icns` |
| PDFsharp | built in (library) | Images to PDF, merge, split, page ranges, compression, PDF finishing |
| PDFium | built in (library) | PDF pages to images |
| PDF text (PdfPig) | built in (library) | PDF to TXT and Markdown, in reading order, no OCR |
| PDF tables | built in | Tables drawn with lines in a PDF to XLSX, ODS, CSV |
| Document tables | built in | Tables in DOCX and HTML to XLSX, ODS, CSV |
| rhwp | bundled at build time (`engines/rhwp`, pinned in `engines.json`) | HWPX to PDF and images; the rendering step behind DOCX, XLSX, CSV, and Markdown to PDF |
| HWPX bridge | built in | DOCX, XLSX, XLS, ODS, CSV, TSV, TXT, Markdown, and PDF written as HWPX, so rhwp can render them |
| DOCX writer | built in | PDF, Markdown, TXT, spreadsheets, and HWPX written as DOCX |
| Unhwp | built in (library) | HWP and HWPX read as TXT, Markdown, and HTML |
| Office Open XML | built in | DOCM and DOTX to and from DOCX, and the macro-free spreadsheet variants, macros removed |
| Spreadsheets | built in (library) | XLSX, XLS, ODS, CSV, TSV converted between each other; XLS is read-only, the spreadsheet target is XLSX |
| Markdown (Markdig) | built in (library) | Markdown to HTML and TXT, and on to PDF and DOCX through the bridges |
| AI background removal (RMBG-1.4) | model downloaded once, only with explicit consent | Photo background removal, offline on the CPU through ONNX Runtime. Never planned as a step of an ordinary image conversion |
| Word accuracy (Microsoft Word COM) | the Word already installed on the PC, only while the setting is on | DOCX to PDF with Word's own layout. Macros disabled, read-only temporary copy, automatic fallback to rhwp |

Notes:

- **No optional engine downloads.** Unlike upstream Filee, Verto offers nothing to install from
  Settings, Engines. Ghostscript, when present on the PC, only enables PDF/A output; nothing else
  depends on it.
- **rhwp is the one bundled external engine.** It is fetched at build time by
  `build/fetch-engines.ps1 -Only rhwp`, pinned by URL and SHA-256 in
  `src/Filee.Engines/Infrastructure/engines.json`, with the Microsoft C++ runtime next to it.
- **RMBG-1.4 is not bundled and not MIT.** The model is downloaded by the user from BRIA's Hugging Face
  repository after an explicit consent prompt, verified by SHA-256, and used offline under BRIA's
  non-commercial licence. See [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md). The plain
  remove-background preset for signatures, stamps, and logos does not use the model.
- **Word is the only system program ever used**, and only opt-in. Everything else is built in or bundled,
  so a conversion behaves the same on every PC.
- Licences for every component are in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md). PDFsharp stays
  on 6.2.x: 6.5 and later are AGPL-3.0-only, and the dependabot guard in `.github/dependabot.yml` keeps
  it there.
