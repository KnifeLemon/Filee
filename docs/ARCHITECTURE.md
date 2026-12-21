# Architecture

Verto is a personal fork of [Filee](https://github.com/KnifeLemon/Filee) by Myeonggu Kim (KnifeLemon),
trimmed to documents, PDFs, images, spreadsheets, and Markdown on Windows. This page describes the fork as
it stands. The much larger upstream architecture document, covering formats and platforms Verto removed,
lives in the [Filee repository](https://github.com/KnifeLemon/Filee/blob/main/docs/ARCHITECTURE.md).

Internal project, assembly, and namespace names still say `Filee.*` on purpose, so the fork's history
stays traceable against upstream.

```
Explorer menu / Send To / drag onto the window / donut gesture
        |
        v
Filee.App (Avalonia UI)
  RadialWindow/DonutMenu   format donut, preset slices
  MainWindow               settings, presets, history
  ConversionService        starts jobs, shows progress and results
  UserDataStore            JSON in %APPDATA%\Verto
        |
        v
Filee.Core (no UI, no OS code)
  RoutePlanner             cheapest chain of converter edges (Dijkstra, max 3 hops)
  JobQueue                 runs steps with per-engine concurrency limits
  FormatRegistry, Preset, OutputPathResolver, settings model
        |
        v
Filee.Engines (the converters, registered in EngineRegistry.CreateAll)
  Magick, PdfSharp, Pdfium, PdfText, PdfTables, DocumentTables
  Rhwp + Hwpx bridge, DocxWriter, Unhwp, Ooxml, Spreadsheet, Markdown
  Wic, Vector (SVG), Icns
  Rmbg (AI background removal), WordCom (optional Word accuracy mode)
```

## Flow of a conversion

1. **Trigger.** Files arrive from the Explorer context menu, Send To, a drag onto the main window, the
   donut gesture, a watch folder, or the `verto` command line. The drop is always reported as Copy, so
   Explorer never deletes the source files.
2. **Pick.** The donut shows the presets that can run for the dropped files; slices that cannot run say why.
3. **Plan.** `RoutePlanner` finds the cheapest chain of converter edges from the source format to the
   target, at most 3 hops. Engine priority in Settings breaks ties. Two kinds of edges are special:
   the Word accuracy edges are only planned while that setting is on, and the AI background-removal edges
   are only planned for their own preset, never as a step of an ordinary image conversion.
4. **Run.** `JobQueue` runs the steps. Intermediate files live in a work folder only the user can open;
   final outputs are named by `OutputPathResolver` (pattern, folder, conflict policy). The source file is
   never overwritten and never modified. A failed or cancelled conversion deletes only what it began
   writing at a path that was its alone.
5. **Report.** Progress and results appear in the toast window and under Recent conversions. Failures say
   what happened in plain language; the log keeps the detail.

## Data and folders

- Settings, presets, and history: `%APPDATA%\Verto`. Logs, caches, and the downloaded RMBG-1.4 model:
  `%LOCALAPPDATA%\Verto`. Nothing is shared with an installed Filee.
- On first run, settings, presets, and the RMBG model are copied from the old Juanvert folders when they
  exist, without deleting them, so the model does not need a second download.
- `VERTO_DATA_DIR` redirects all of it to one folder, for trying a build next to an installed copy.
- The app itself installs per user to `%LocalAppData%\Programs\Verto`. See
  [VERTO-INSTALLER.md](VERTO-INSTALLER.md).

## Downloads and updates

Verto does not check for updates and has no update channel. Conversions run offline. The only downloads
that exist are:

- **rhwp**, fetched at build time by `build/fetch-engines.ps1 -Only rhwp`, pinned by URL and SHA-256 in
  `src/Filee.Engines/Infrastructure/engines.json`, and bundled next to the app.
- **RMBG-1.4**, the optional background-removal model, downloaded once from Hugging Face after explicit
  consent in the app, verified by SHA-256, then used offline. It is not bundled and not MIT; see
  [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md).

No optional engine downloads are offered in the app. Software installed on the system is not used, with
one opt-in exception: Microsoft Word, only while Word accuracy mode is on, opening a read-only temporary
copy with macros disabled and falling back to rhwp on any failure.

## Scope rule

If a format is not documents, PDFs, images, spreadsheets, or Markdown, it is out of scope and its code
was removed, not merely hidden. Adding a converter inside the scope is described in
[ADDING-A-CONVERTER.md](ADDING-A-CONVERTER.md); the engine list is in [ENGINES.md](ENGINES.md).
