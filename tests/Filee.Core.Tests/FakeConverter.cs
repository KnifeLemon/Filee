using System.Collections.Concurrent;
using Filee.Core.Conversion;

namespace Filee.Core.Tests;

/// <summary>Test double: "converts" by writing the input name and target format into the output file.</summary>
internal sealed class FakeConverter(string id, params ConversionEdge[] edges) : IConverter
{
    public string Id => id;
    public string DisplayName => id;
    public IReadOnlyList<ConversionEdge> Edges => edges;
    public int MaxParallelism { get; set; }
    public bool Available { get; set; } = true;

    /// <summary>Number of output files per input (simulates multi-page outputs).</summary>
    public int OutputsPerInput { get; set; } = 1;

    public bool Throw { get; set; }

    /// <summary>Also writes a "_files" picture folder beside the output (Markdown), not counted as an output.</summary>
    public bool PictureFolder { get; set; }

    /// <summary>The picture folder is taken from the allocator (MarkdownPictures) rather than just written (Pandoc).</summary>
    public bool ReservesPictureFolder { get; set; } = true;

    /// <summary>What output i holds, instead of the input name and target (to make outputs of given sizes).</summary>
    public Func<int, string>? Content { get; set; }

    /// <summary>Returns a folder at the output's name instead of writing a file (a folder of video frames).</summary>
    public bool OutputIsFolder { get; set; }

    /// <summary>Thrown instead of converting, when set.</summary>
    public Exception? Failure { get; set; }

    /// <summary>Thrown instead of converting to one format, when set.</summary>
    public (string To, Exception Failure)? FailureTo { get; set; }

    /// <summary>A notice this test engine leaves on the file (<see cref="ConversionStep.Notice"/>), when set.</summary>
    public string? Notice { get; set; }

    /// <summary>Converts only once this task is done, when set: keeps a job running while a test queues more.</summary>
    public Task? Gate { get; set; }

    /// <summary>Document fonts this test engine reports before writing.</summary>
    public IReadOnlyList<string> FontsToReport { get; set; } = [];
    public ConcurrentQueue<string?> OriginalSources { get; } = new();

    /// <summary>The preset each step was given.</summary>
    public ConcurrentQueue<Filee.Core.Presets.Preset> Presets { get; } = new();

    public EngineStatus GetStatus() => Available ? EngineStatus.Available() : EngineStatus.Unavailable("engine.reason.not_installed");

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
        Gate is { } gate ? ConvertAfterAsync(gate, step, progress, cancellationToken) : Task.FromResult(Convert(step, progress));

    private async Task<IReadOnlyList<string>> ConvertAfterAsync(Task gate, ConversionStep step, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return Convert(step, progress);
    }

    private IReadOnlyList<string> Convert(ConversionStep step, IProgress<double>? progress)
    {
        OriginalSources.Enqueue(step.OriginalSourcePath);
        Presets.Enqueue(step.Preset);
        if (Throw)
            throw new InvalidOperationException("boom");
        if (Failure is not null)
            throw Failure;
        if (FailureTo is { } to && to.To == step.To)
            throw to.Failure;
        if (FontsToReport.Count > 0)
            step.MissingFonts?.Invoke(FontsToReport);
        if (Notice is not null)
            step.Notice?.Invoke(Notice);

        var written = new List<string>();
        for (var i = 0; i < OutputsPerInput; i++)
        {
            var path = step.Output.Allocate(step.To, OutputsPerInput > 1 ? $"_p{i + 1}" : null);
            if (path is null)
                continue;
            if (OutputIsFolder)
            {
                Directory.CreateDirectory(path);
                written.Add(path);
                continue;
            }
            File.WriteAllText(path, Content?.Invoke(i) ?? $"{Path.GetFileName(step.InputPath)}→{step.To} by {id}");
            written.Add(path);
            if (PictureFolder)
            {
                var folder = ReservesPictureFolder
                    ? step.Output.Allocate("", "_files")!
                    : Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + "_files");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "img0001.png"), "picture");
            }
        }
        progress?.Report(1);
        return written;
    }
}

/// <summary>Test double for an engine that turns images: records the rotation each step was asked for.</summary>
internal sealed class FakeTurner(string id, params ConversionEdge[] edges) : IConverter, IImageTransformer
{
    private readonly FakeConverter _writer = new(id, edges);

    public string Id => id;
    public string DisplayName => id;
    public IReadOnlyList<ConversionEdge> Edges => edges;
    public int MaxParallelism => 0;

    public List<(string To, Filee.Core.Presets.ImageRotation Rotation)> Asked { get; } = [];

    public bool Transforms(string from, string to) => true;

    public EngineStatus GetStatus() => EngineStatus.Available();

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        lock (Asked)
            Asked.Add((step.To, step.Preset.Image.Rotation));
        return _writer.ConvertAsync(step, progress, cancellationToken);
    }
}

/// <summary>An engine that doesn't turn images (no <see cref="IImageTransformer"/>) but records the preset it gets.</summary>
internal sealed class FakeRecorder(string id, params ConversionEdge[] edges) : IConverter
{
    private readonly FakeConverter _writer = new(id, edges);

    public string Id => id;
    public string DisplayName => id;
    public IReadOnlyList<ConversionEdge> Edges => edges;
    public int MaxParallelism => 0;

    public List<(string To, Filee.Core.Presets.ImageRotation Rotation)> Asked { get; } = [];

    /// <summary>The steps it was asked for: (from, to, every frame).</summary>
    public List<(string From, string To, bool FrameSequence)> Steps { get; } = [];

    /// <summary>The animation speed each step was asked for: (to, speed).</summary>
    public List<(string To, double Speed)> Speeds { get; } = [];

    public EngineStatus GetStatus() => EngineStatus.Available();

    public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        lock (Asked)
        {
            Asked.Add((step.To, step.Preset.Image.Rotation));
            Steps.Add((step.From, step.To, step.FrameSequence));
            Speeds.Add((step.To, step.Preset.Image.AnimationSpeed));
        }
        return _writer.ConvertAsync(step, progress, cancellationToken);
    }
}

internal sealed class FakeMerger : IPdfMerger
{
    public List<string> Inputs { get; } = [];
    public List<PdfMergeInput> MergeInputs { get; } = [];
    public bool? SourceBookmarks { get; private set; }
    public PdfMergePaper? Paper { get; private set; }

    public Task MergeAsync(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks, PdfMergePaper? paper,
        CancellationToken cancellationToken)
    {
        MergeInputs.AddRange(inputs);
        SourceBookmarks = sourceBookmarks;
        Paper = paper;
        var inputPaths = inputs.Select(input => input.PdfPath).ToList();
        Inputs.AddRange(inputPaths);
        File.WriteAllText(outputPath, string.Join("|", inputPaths.Select(Path.GetFileName)));
        return Task.CompletedTask;
    }
}

/// <summary>Test double for multi-page TIFF: writes the input names into the output file.</summary>
internal sealed class FakeTiffMerger : ITiffMerger
{
    public List<string> Inputs { get; } = [];

    public Task MergeAsync(IReadOnlyList<string> inputPaths, string outputPath, Filee.Core.Presets.ImageOptions options,
        CancellationToken cancellationToken)
    {
        Inputs.AddRange(inputPaths);
        File.WriteAllText(outputPath, string.Join("|", inputPaths.Select(Path.GetFileName)));
        return Task.CompletedTask;
    }
}

/// <summary>Test double for "Compress into one archive": writes the input names into the output file.</summary>
internal sealed class FakeCombiner : IFileCombiner
{
    public List<string> Inputs { get; } = [];

    public bool Throw { get; set; }

    public bool CanCombineInto(string format) => true;

    public Task CombineAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Filee.Core.Presets.Preset preset,
        string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (Throw)
            throw new InvalidOperationException("boom");
        Inputs.AddRange(inputPaths);
        File.WriteAllText(outputPath, string.Join("|", inputPaths.Select(Path.GetFileName)));
        return Task.CompletedTask;
    }
}

/// <summary>Test double for the FFmpeg engine's joining: records what it was given and writes their names.</summary>
internal sealed class FakeJoiner : IMediaJoiner
{
    public List<string> Inputs { get; } = [];

    public bool Throw { get; set; }

    /// <summary>Called when the join starts, before anything is written.</summary>
    public Action? Joining { get; set; }

    /// <summary>The remark this join leaves on its result.</summary>
    public string? Notice { get; set; }

    public int? OutputLength { get; set; }

    public Task JoinAsync(IReadOnlyList<string> inputPaths, string outputPath, string format, Filee.Core.Presets.Preset preset,
        string workDirectory, IProgress<double>? progress, CancellationToken cancellationToken, Action<string>? notice = null)
    {
        Joining?.Invoke();
        if (Notice is not null)
            notice?.Invoke(Notice);
        if (Throw)
            throw new InvalidOperationException("boom");
        Inputs.AddRange(inputPaths);
        if (OutputLength is { } length)
            File.WriteAllBytes(outputPath, new byte[length]);
        else
            File.WriteAllText(outputPath, string.Join("|", inputPaths.Select(Path.GetFileName)));
        return Task.CompletedTask;
    }
}

/// <summary>Creates and removes a unique temp directory.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "filee-tests", Guid.NewGuid().ToString("N")[..8]);

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name, string content = "x")
    {
        var full = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch (IOException) { }
    }
}
