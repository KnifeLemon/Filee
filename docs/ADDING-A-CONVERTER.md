# Adding a converter

Verto is a personal fork of [Filee](https://github.com/KnifeLemon/Filee) by Myeonggu Kim (KnifeLemon),
scoped to documents, PDFs, images, spreadsheets, and Markdown on Windows. A converter outside that scope
does not belong here; upstream Filee is the place for it. Inside the scope, a converter is one class
implementing `IConverter` (`src/Filee.Core/Conversion/IConverter.cs`). The route planner combines
converters automatically, so a new edge can unlock several conversions at once through a bridge format.

## 1. New format? Register it

Add one line to `FormatRegistry.Known` (`src/Filee.Core/Formats/FormatRegistry.cs`), in one of the
categories Verto keeps. If the format needs a grade or field row to pass `FormatFieldsTests`, add that too,
and keep it inside the scope categories.

## 2. Write the converter

Create `src/Filee.Engines/<Area>/<Name>Converter.cs`:

```csharp
// One line saying what this converter does and with which library.

using Filee.Core.Conversion;

namespace Filee.Engines.Documents;

public sealed class ExampleConverter : IConverter
{
    public string Id => "example";                  // stable, used in settings
    public string DisplayName => "Example";
    public int MaxParallelism => 0;                  // 0 = one per CPU core; 1 for non thread-safe engines

    public IReadOnlyList<ConversionEdge> Edges { get; } =
    [
        new("docx", "pdf"),                          // cost 10 = normal; higher for lossy or slow paths
    ];

    public EngineStatus GetStatus() => EngineStatus.Available();

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken ct) =>
        Task.Run<IReadOnlyList<string>>(() =>
        {
            var output = step.Output.Allocate("pdf");     // null = skip (file exists + "skip" policy)
            if (output is null)
                return [];
            Example.Convert(step.InputPath, output);      // honour ct in long loops
            progress?.Report(1);
            return [output];
        }, ct);
}
```

Rules:

- Never modify `step.InputPath`. Write outputs only to paths from `step.Output.Allocate(...)`; for several
  outputs from one input, pass a suffix such as `Allocate("png", $"_p{page}")`. Scratch files go to
  `step.WorkDirectory`, which is deleted after the job.
- Prefer a library over an external program. Verto bundles exactly one external engine, rhwp, fetched at
  build time and pinned by URL and SHA-256 in `src/Filee.Engines/Infrastructure/engines.json`. No optional
  engine downloads are offered in the app, and programs installed on the system are not used. The single
  existing exception is Microsoft Word in the opt-in Word accuracy mode; do not add another one lightly.
- If an external program is ever unavoidable, run it with `ProcessRunner.RunAsync` (timeout, cancellation,
  no shell) and find it with `EngineEnvironment.FindBundled("<folder>")` only, never from `PATH`.
- Return `EngineStatus.Unavailable("engine.reason.not_installed")` when a dependency is missing, so the UI
  can grey out the affected slices with a reason. Report a version with
  `EngineStatus.Available(version: ...)` and add an `engine.<id>.description` text to **every**
  `src/Filee.App/Assets/i18n/*.json` file; a test checks the language files match.
- A new NuGet package gets its version in `Directory.Packages.props`, a line in
  [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md), and a dependabot ignore rule in
  `.github/dependabot.yml` if a future version would break a licence or compatibility pin, the way
  PDFsharp is held on 6.2.x.

## 3. Register it

Add one line to `EngineRegistry.CreateAll` (`src/Filee.Engines/EngineRegistry.cs`). If it should be
preferred over existing engines by default, add its id to `AppSettings.EnginePriority` as well. An engine
that must never become an ordinary route step, the way AI background removal is fenced off, needs its
edges flagged and the planner taught to skip them; look at how the RMBG edges are handled before copying
the pattern.

## 4. Test it

Add a test to `tests/Filee.Engines.Tests`. Generate the input files in the test (see `EngineFixture`) so
the test runs anywhere without sample documents, and skip when the engine is not available:

```csharp
[Fact]
public async Task Docx_to_pdf()
{
    var job = await fx.ConvertAsync([MakeDocx()], new Preset { TargetFormat = "pdf" });
    Assert.Equal(JobState.Completed, job.State);
}
```

Then run the Core and Engines suites, and check the new route appears on the donut for a real file.
