# Contributing

Verto is a **personal fork** of [Filee](https://github.com/KnifeLemon/Filee) by Myeonggu Kim (KnifeLemon),
maintained by Juan Pablo Putra Kuganda for his own use. It is trimmed to documents, PDFs, images,
spreadsheets, and Markdown on Windows. Feature requests are not accepted, and formats or platforms outside
that scope will not be added back. If you need the full converter, use
[Filee itself](https://github.com/KnifeLemon/Filee), and please send general improvements there, where
they help everyone.

Bug reports about Verto itself are welcome as issues. Security problems go through
[SECURITY.md](SECURITY.md), not a public issue.

## Build

Requirements: .NET SDK 10 (see `global.json`) and PowerShell 7.

```powershell
git clone https://github.com/juanKuganda/Verto.git
cd Verto
pwsh build/fetch-engines.ps1 -Only rhwp
dotnet build Filee.slnx -c Release
dotnet test tests/Filee.Core.Tests/Filee.Core.Tests.csproj -c Release --no-build
dotnet test tests/Filee.Engines.Tests/Filee.Engines.Tests.csproj -c Release --no-build
```

Internal project, assembly, and namespace names still say `Filee.*`. That is deliberate, so the fork's
history stays traceable against upstream; do not rename them in a pull request.

To try a build next to an installed Verto, set `VERTO_DATA_DIR` to an empty folder first. Settings, logs,
and downloaded models then live there, and the copy registers no startup entry or Explorer menu.

## Where things live

- `src/Filee.Core`: domain rules (routes, presets, output names, settings). No UI or OS code here.
- `src/Filee.Engines`: the converters. Registered in one place, `EngineRegistry.CreateAll`.
  See [docs/ENGINES.md](docs/ENGINES.md) and [docs/ADDING-A-CONVERTER.md](docs/ADDING-A-CONVERTER.md).
- `src/Filee.App`: the Avalonia UI (Views plus ViewModels).
- `docs/ARCHITECTURE.md`: how a conversion flows through the app.
- `docs/VERTO-INSTALLER.md`: the per-user installer and the Windows 11 Explorer menu.

## Rules that matter here

- `dotnet format` must pass; `.editorconfig` has the rules. Code comments are in English.
- UI strings live in `src/Filee.App/Assets/i18n/*.json`, never hard-coded. A new key goes into every
  language file in the same change; a test checks they match.
- Never modify a conversion's input file, and never write outside the output paths the allocator hands out.
- No new downloads at runtime. The one exception that exists is the RMBG-1.4 model, downloaded once after
  explicit consent and verified by SHA-256. The rhwp engine is fetched at build time, pinned by URL and
  SHA-256 in `src/Filee.Engines/Infrastructure/engines.json`.
- A new third-party component gets a line in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), and the MIT
  attribution to Myeonggu Kim (KnifeLemon) and the Filee contributors in [LICENSE](LICENSE) stays as it is.
- Keep changes small and scoped, with a test where the behaviour is testable. Screenshots for UI changes.

## Releasing (maintainer)

Bump `<Version>` and `<InformationalVersion>` together in `Directory.Build.props`, add a `CHANGELOG.md`
section, then build the public bundle with one command:

```powershell
pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1 -DryRun
pwsh -ExecutionPolicy Bypass -File build/verto-release.ps1
```

That produces `Releases/Verto-<version>-win-x64.zip` plus its `.sha256` file. Verto builds are not
code-signed, so SmartScreen may warn on a downloaded bundle; that is a known limit, stated in the README.
There is no update channel: a new version is a new bundle, installed over the old one by the installer.
