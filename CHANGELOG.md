# Changelog

Verto is a personal fork of [Filee](https://github.com/KnifeLemon/Filee) by Myeonggu Kim (KnifeLemon) and
the Filee contributors, maintained by Juan Pablo Putra Kuganda for his own use. Verto has its own version
numbering, starting at 1.0. The upstream Filee changelog, which describes Filee releases and many formats
Verto does not have, lives in the [Filee repository](https://github.com/KnifeLemon/Filee/blob/main/CHANGELOG.md)
and is not repeated here.

## 1.0

First Verto release. A heavily trimmed fork of Filee for Windows, keeping only the formats its owner uses:
documents, PDFs, images, spreadsheets, and Markdown, all converted offline on the PC itself.

- Removed roughly 207,500 lines of unused code and features: video, audio, archives, ebooks, CAD, 3D,
  fonts, subtitles, OCR, translation, AI upscaling, email, and more. The upstream update check is off, so
  Verto never offers a Filee update.
- **Word accuracy mode** (optional, off by default): DOCX to PDF through the Microsoft Word already
  installed on the PC, with macros disabled and the original file untouched. Falls back to the built-in
  rhwp engine when Word is missing or fails.
- **AI background removal** with RMBG-1.4 (BRIA), running offline on the CPU. The model is not bundled;
  it is downloaded once, only after explicit consent in the app, verified by SHA-256, and stays under
  BRIA's non-commercial licence.
- **Per-user installer** (`Install-Verto.ps1` in the release bundle): no admin for a normal install,
  Start Menu shortcut, Send To entry, Explorer context menu, and its own uninstall entry. The Windows 11
  top-level menu is an optional extra step with one UAC prompt.
- Own data folders (`%APPDATA%\Verto`, `%LOCALAPPDATA%\Verto`), separate from Filee. Settings, presets,
  and the RMBG model are copied over from the old Juanvert folders on first run when they exist.
- Orange `#FF4D00` interface and the Verto V logo. Internal project and assembly names still say `Filee.*`
  on purpose, so the fork's history stays traceable; that does not make Verto a Filee product.

Verto is not affiliated with or endorsed by Filee or KnifeLemon. For the full converter with far more
formats, use [Filee itself](https://github.com/KnifeLemon/Filee).
