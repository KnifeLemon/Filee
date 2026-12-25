using Filee.Core.Conversion;
using Filee.Core.Platform;
using Filee.Core.Presets;

namespace Filee.Core.Tests;

public class JobQueueTests
{
    private static async Task<ConversionJob> Run(JobQueue queue, IReadOnlyList<string> sources, Preset preset)
    {
        var job = new ConversionJob(sources, preset, "Test");
        await queue.RunAsync(job);
        return job;
    }

    [Fact]
    public async Task Converts_every_file()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var b = dir.File("b.jpg");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));

        var job = await Run(queue, [a, b], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.True(File.Exists(Path.Combine(dir.Path, "a.png")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "b.png")));
        Assert.Equal(1, job.Progress);
    }

    [Fact]
    public async Task An_output_converted_from_a_file_from_the_internet_keeps_its_mark_of_the_web()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        using var dir = new TempDir();
        var marked = dir.File("a.jpg");
        var plain = dir.File("b.jpg");
        var mark = MarkOfTheWeb.Internet(new Uri("https://example.com/a.jpg"));
        Assert.SkipUnless(MarkOfTheWeb.TryWrite(marked, mark), "The temp drive holds no NTFS streams.");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));

        var job = await Run(queue, [marked, plain], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(mark, MarkOfTheWeb.Read(Path.Combine(dir.Path, "a.png")));
        Assert.Null(MarkOfTheWeb.Read(Path.Combine(dir.Path, "b.png")));
    }

    [Fact]
    public async Task A_file_from_the_internet_keeps_both_its_mark_and_its_dates()
    {
        // Writing the mark's stream sets the file's modified time on NTFS (measured), so the dates go on after it.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        using var dir = new TempDir();
        var source = dir.File("a.jpg");
        var mark = MarkOfTheWeb.Internet(new Uri("https://example.com/a.jpg"));
        Assert.SkipUnless(MarkOfTheWeb.TryWrite(source, mark), "The temp drive holds no NTFS streams.");
        var date = new DateTime(2001, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetCreationTimeUtc(source, date);
        File.SetLastWriteTimeUtc(source, date);
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));

        var job = await Run(queue, [source], new Preset { TargetFormat = "png", Output = { KeepDates = true } });

        var output = Assert.Single(job.Outputs);
        Assert.Equal(mark, MarkOfTheWeb.Read(output));
        Assert.Equal(date, File.GetLastWriteTimeUtc(output));
        Assert.Equal(date, File.GetCreationTimeUtc(output));
    }

    [Fact]
    public async Task An_archive_packed_from_a_file_from_the_internet_has_its_mark_of_the_web()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        using var dir = new TempDir();
        var plain = dir.File("plain.txt");
        var marked = dir.File("marked.txt");
        var mark = MarkOfTheWeb.Internet(new Uri("https://example.com/marked.txt"));
        Assert.SkipUnless(MarkOfTheWeb.TryWrite(marked, mark), "The temp drive holds no NTFS streams.");
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "folder", "inner")).Parent!.FullName;
        Assert.True(MarkOfTheWeb.TryWrite(WriteFile(Path.Combine(folder, "inner", "deep.txt")), mark));
        await using var queue = new JobQueue(new ConverterCatalog([]), combiner: new FakeCombiner());
        var preset = new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true } };

        // The marked file comes second, and the archive is named after the first.
        var mixed = await Run(queue, [plain, marked], preset);
        Assert.Equal(JobState.Completed, mixed.State);
        Assert.Equal(mark, MarkOfTheWeb.Read(mixed.Outputs.Single()));

        var fromFolder = await Run(queue, [folder], preset);
        Assert.Equal(mark, MarkOfTheWeb.Read(fromFolder.Outputs.Single()));

        var unmarked = await Run(queue, [dir.File("other.txt")], preset);
        Assert.Null(MarkOfTheWeb.Read(unmarked.Outputs.Single()));

        static string WriteFile(string path)
        {
            File.WriteAllText(path, "x");
            return path;
        }
    }

    [Fact]
    public async Task A_link_in_a_folder_being_packed_gives_the_archive_no_mark_of_the_web()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The Mark of the Web is a Windows (NTFS) stream.");
        using var dir = new TempDir();
        using var outside = new TempDir();
        Assert.SkipUnless(MarkOfTheWeb.TryWrite(outside.File("elsewhere.txt"), MarkOfTheWeb.Internet()), "The temp drive holds no NTFS streams.");
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "folder")).FullName;
        dir.File(Path.Combine("folder", "here.txt"));
        var link = Path.Combine(folder, "link");
        // A junction: unlike a symbolic link, it takes no privilege, and the packer leaves both out alike.
        using var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, outside.Path])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;
        await mklink.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.SkipUnless(mklink.ExitCode == 0, "This drive can't hold a junction.");
        try
        {
            await using var queue = new JobQueue(new ConverterCatalog([]), combiner: new FakeCombiner());

            var job = await Run(queue, [folder], new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true } });

            Assert.Equal(JobState.Completed, job.State);
            Assert.Null(MarkOfTheWeb.Read(job.Outputs.Single()));
        }
        finally
        {
            Directory.Delete(link); // the link only, before the folders are deleted
        }
    }

    [Fact]
    public async Task Missing_fonts_from_every_step_are_combined_without_blocking_conversion()
    {
        using var dir = new TempDir();
        var first = new FakeConverter("first", new ConversionEdge("jpg", "png"))
        { FontsToReport = ["Tahoma", "Arial"] };
        var second = new FakeConverter("second", new ConversionEdge("png", "webp"))
        { FontsToReport = ["tahoma", "Noto Serif SC"] };
        await using var queue = new JobQueue(new ConverterCatalog([first, second]));

        var source = dir.File("photo.jpg");
        var job = await Run(queue, [source], new Preset { TargetFormat = "webp" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(["Tahoma", "Arial", "Noto Serif SC"], job.Files.Single().MissingFonts);
        Assert.Equal([source], first.OriginalSources);
        Assert.Equal([source], second.OriginalSources);
        Assert.True(File.Exists(Path.Combine(dir.Path, "photo.webp")));
    }

    [Fact]
    public async Task Is_busy_from_enqueueing_until_the_job_has_finished()
    {
        // The app frees memory only while the queue is idle: a waiting or running job must count.
        using var dir = new TempDir();
        var gate = new TaskCompletionSource();
        await using var queue = new JobQueue(new ConverterCatalog([new GatedConverter(gate.Task, new ConversionEdge("jpg", "png"))]));
        var busyWhenFinished = new TaskCompletionSource<bool>();
        queue.JobFinished += (_, _) => busyWhenFinished.TrySetResult(queue.IsBusy);
        Assert.False(queue.IsBusy);

        queue.Enqueue([dir.File("a.jpg")], new Preset { TargetFormat = "png" }, "Test");
        Assert.True(queue.IsBusy);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.True(queue.IsBusy);

        gate.SetResult();
        Assert.True(await busyWhenFinished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (queue.IsBusy && DateTime.UtcNow < deadline)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.False(queue.IsBusy);
    }

    /// <summary>Converts like <see cref="FakeConverter"/> once the gate opens.</summary>
    /// <summary>
    /// A handler that throws when a job ends (history.json held by another program) keeps neither the other handlers
    /// from hearing of it nor the next jobs from running.
    /// </summary>
    [Fact]
    public async Task A_finish_handler_that_throws_does_not_stop_the_queue()
    {
        using var dir = new TempDir();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));
        using var heard = new SemaphoreSlim(0);
        queue.JobFinished += (_, _) => throw new UnauthorizedAccessException("history.json is held");
        queue.JobFinished += (_, _) => heard.Release();

        foreach (var name in new[] { "a.jpg", "b.jpg" })
        {
            var job = queue.Enqueue([dir.File(name)], new Preset { TargetFormat = "png" }, "Test");
            Assert.True(await heard.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken), name);
            Assert.Equal(JobState.Completed, job.State);
        }
    }

    private sealed class GatedConverter(Task gate, params ConversionEdge[] edges) : IConverter
    {
        private readonly FakeConverter _inner = new("gated", edges);
        public string Id => "gated";
        public string DisplayName => "gated";
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            await gate;
            return await _inner.ConvertAsync(step, progress, cancellationToken);
        }
    }

    [Fact]
    public async Task Text_that_needs_shaping_avoids_an_unshaped_engine_or_is_refused_without_another()
    {
        // Issues #185 and #202: Gujarati or Arabic DOCX → PDF through rhwp came out broken.
        using var dir = new TempDir();
        var arabic = dir.File("arabic.docx");
        var english = dir.File("english.docx");
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"));
        var rhwp = new ShapingCheck("rhwp", path => Path.GetFileName(path).StartsWith("arabic", StringComparison.Ordinal) ? "Arabic" : null,
            new ConversionEdge("hwpx", "pdf", Unshaped: true));
        var office = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf", 25));
        var preset = new Preset { TargetFormat = "pdf" };

        await using (var queue = new JobQueue(new ConverterCatalog([writer, rhwp, office])))
        {
            var job = await Run(queue, [arabic, english], preset);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(1, rhwp.Converted); // English only
            Assert.Equal(["arabic.docx", "english.docx"], rhwp.Checked.Order().Select(Path.GetFileName));
        }

        office.Available = false;
        await using (var queue = new JobQueue(new ConverterCatalog([writer, rhwp, office])))
        {
            var job = await Run(queue, [dir.File("arabic-2.docx")], preset);
            var file = Assert.Single(job.Files);
            Assert.Equal(FileState.Failed, file.State);
            Assert.Equal("error.needs_shaping", file.ErrorKey);
            Assert.Equal("Arabic", file.ErrorDetail);
            Assert.False(File.Exists(Path.Combine(dir.Path, "arabic-2.pdf")));
        }
    }

    [Fact]
    public async Task A_file_with_what_a_checked_engine_cant_draw_takes_the_route_without_it()
    {
        // An engine that writes most decks; one with a chart takes the route the other engines have.
        using var dir = new TempDir();
        var chart = dir.File("chart.docx");
        var plain = dir.File("plain.docx");
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf"));
        var layout = new CapabilityCheck("layout", path => Path.GetFileName(path).StartsWith("chart", StringComparison.Ordinal) ? "charts" : null,
            new ConversionEdge("docx", "pdf", 5, Checked: true));

        await using var queue = new JobQueue(new ConverterCatalog([writer, rhwp, layout]));
        var job = await Run(queue, [chart, plain], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("plain.docx→pdf by layout", File.ReadAllText(Path.Combine(dir.Path, "plain.pdf")));
        Assert.EndsWith("→pdf by rhwp", File.ReadAllText(Path.Combine(dir.Path, "chart.pdf")));
        Assert.Equal(["chart.docx", "plain.docx"], layout.Checked.Order().Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_checked_engine_keeps_a_file_it_cant_fully_draw_when_there_is_no_other_route()
    {
        using var dir = new TempDir();
        var layout = new CapabilityCheck("layout", _ => "charts", new ConversionEdge("docx", "pdf", 5, Checked: true));

        await using var queue = new JobQueue(new ConverterCatalog([layout]));
        var job = await Run(queue, [dir.File("chart.docx")], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("chart.docx→pdf by layout", File.ReadAllText(Path.Combine(dir.Path, "chart.pdf")));
    }

    [Fact]
    public async Task An_engine_that_draws_what_it_names_keeps_the_file_without_an_engine_that_takes_it_over()
    {
        // Filee's renderer without LibreOffice: the HWPX writer and rhwp would keep less of the file and not say so.
        using var dir = new TempDir();
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx", 1));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf", 1, Unshaped: true));
        var left = new LeftOutNotice("notice.renderer_left_out", [new LeftOutPart("notice.renderer_left_out.charts", 1)]);
        var layout = new CapabilityCheck("layout", _ => "charts", new ConversionEdge("docx", "pdf", 1, Checked: true, DrawsNamed: true)) { Inner = { LeftOut = left } };

        await using var queue = new JobQueue(new ConverterCatalog([writer, rhwp, layout]));
        var job = await Run(queue, [dir.File("chart.docx")], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal("chart.docx→pdf by layout", File.ReadAllText(Path.Combine(dir.Path, "chart.pdf")));
        Assert.Same(left, job.Files.Single().LeftOut);
        Assert.Empty(layout.Checked); // nothing to decide, so the file isn't looked through
    }

    /// <summary>Filee's renderer and LibreOffice, which takes over what the renderer names (every file but plain ones).</summary>
    private static (CapabilityCheck Layout, FakeConverter Office, JobQueue Queue) HandOver(Exception? failure)
    {
        var layout = new CapabilityCheck("layout", path => Path.GetFileName(path).StartsWith("plain", StringComparison.Ordinal) ? null : "charts",
            new ConversionEdge("docx", "pdf", 1, Checked: true, DrawsNamed: true));
        var office = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf", 0, HandedOver: true)) { Failure = failure, Notice = "notice.office" };
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf"));
        return (layout, office, new JobQueue(new ConverterCatalog([writer, rhwp, layout, office])));
    }

    [Fact]
    public async Task A_file_the_engine_named_something_in_goes_to_the_engine_that_takes_it_over()
    {
        using var dir = new TempDir();
        var (layout, _, queue) = HandOver(failure: null);
        await using (queue)
        {
            var job = await Run(queue, [dir.File("chart.docx"), dir.File("plain.docx")], new Preset { TargetFormat = "pdf" });

            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal("chart.docx→pdf by libreoffice", File.ReadAllText(Path.Combine(dir.Path, "chart.pdf")));
            Assert.Equal("plain.docx→pdf by layout", File.ReadAllText(Path.Combine(dir.Path, "plain.pdf")));
            Assert.Equal(2, layout.Checked.Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task When_the_engine_that_took_a_file_over_fails_the_first_one_converts_it(bool refused)
    {
        using var dir = new TempDir();
        var (layout, _, queue) = HandOver(refused ? new ConversionRefusedException("error.office") : new InvalidOperationException("LibreOffice stopped"));
        var left = new LeftOutNotice("notice.renderer_left_out", [new LeftOutPart("notice.renderer_left_out.charts", 1)]);
        layout.Inner.LeftOut = left;
        await using (queue)
        {
            var job = await Run(queue, [dir.File("chart.docx")], new Preset { TargetFormat = "pdf" });

            var file = Assert.Single(job.Files);
            Assert.Equal(FileState.Done, file.State);
            Assert.Null(file.ErrorKey);
            Assert.Equal("chart.docx→pdf by layout", File.ReadAllText(Assert.Single(job.Outputs)));
            Assert.Equal(Path.Combine(dir.Path, "chart.pdf"), job.Outputs.Single()); // not "chart (1).pdf"
            Assert.Same(left, file.LeftOut);
            Assert.Null(file.NoticeKey); // the failed engine's notice went with its output
        }
    }

    [Fact]
    public async Task A_file_both_engines_refuse_fails_with_the_first_ones_reason()
    {
        using var dir = new TempDir();
        var (layout, _, queue) = HandOver(new InvalidOperationException("LibreOffice stopped"));
        layout.Inner.Failure = new ConversionRefusedException("error.password");
        await using (queue)
        {
            var file = Assert.Single((await Run(queue, [dir.File("locked.docx")], new Preset { TargetFormat = "pdf" })).Files);

            Assert.Equal(FileState.Failed, file.State);
            Assert.Equal("error.password", file.ErrorKey);
            Assert.False(File.Exists(Path.Combine(dir.Path, "locked.pdf")));
        }
    }

    [Fact]
    public async Task A_file_the_engine_doesnt_read_at_all_doesnt_come_back_to_it()
    {
        // A Word 6.0 document: "install LibreOffice" would be the wrong advice once LibreOffice failed on it.
        using var dir = new TempDir();
        var (layout, _, queue) = HandOver(new InvalidOperationException("LibreOffice stopped"));
        layout.ReadsFile = false;
        await using (queue)
        {
            var file = Assert.Single((await Run(queue, [dir.File("old.docx")], new Preset { TargetFormat = "pdf" })).Files);

            Assert.Equal(FileState.Failed, file.State);
            Assert.Equal("LibreOffice stopped", file.ErrorDetail);
        }
    }

    [Fact]
    public async Task A_deck_another_engine_leaves_goes_over_the_renderers_pdf_rather_than_the_unshaped_one()
    {
        // A deck as a drawing: the ODG writer names a chart, and the PDF the drawing is made from is the renderer's.
        using var dir = new TempDir();
        var drawing = new CapabilityCheck("drawing", _ => "charts", new ConversionEdge("pptx", "odg", 1, DirectOnly: true, Checked: true), new ConversionEdge("pdf", "odg", 5));
        var layout = new CapabilityCheck("layout", _ => "charts", new ConversionEdge("pptx", "pdf", 0, Checked: true, DrawsNamed: true));
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("pptx", "hwpx", 1));
        var rhwp = new FakeConverter("rhwp", new ConversionEdge("hwpx", "pdf", 1, Unshaped: true));
        var left = new LeftOutNotice("notice.renderer_left_out", [new LeftOutPart("notice.renderer_left_out.charts", 1)]);
        layout.Inner.LeftOut = left;

        await using var queue = new JobQueue(new ConverterCatalog([drawing, layout, writer, rhwp]));
        var job = await Run(queue, [dir.File("deck.pptx")], new Preset { TargetFormat = "odg" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.EndsWith(".pdf→odg by drawing", File.ReadAllText(Assert.Single(job.Outputs)));
        Assert.Same(left, job.Files.Single().LeftOut);
    }

    /// <summary>An engine with checked edges that can't draw the files <paramref name="unsupported"/> names something for.</summary>
    private sealed class CapabilityCheck(string id, Func<string, string?> unsupported, params ConversionEdge[] edges) : IConverter, ICapabilityCheck
    {
        /// <summary>What converts: its failure and its notes are set here.</summary>
        public FakeConverter Inner { get; } = new(id, edges);
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        /// <summary>Files <see cref="FirstUnsupported"/> was called for.</summary>
        public List<string> Checked { get; } = [];
        public EngineStatus GetStatus() => EngineStatus.Available();

        /// <summary>The answer of <see cref="ICapabilityCheck.Reads"/>.</summary>
        public bool ReadsFile { get; set; } = true;
        public bool Reads(string sourcePath, string sourceFormat) => ReadsFile;

        public string? FirstUnsupported(string sourcePath, string sourceFormat)
        {
            lock (Checked)
                Checked.Add(sourcePath);
            return unsupported(sourcePath);
        }

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken) =>
            Inner.ConvertAsync(step, progress, cancellationToken);
    }

    /// <summary>An engine with unshaped edges that finds a script in the files <paramref name="script"/> names one for.</summary>
    private sealed class ShapingCheck(string id, Func<string, string?> script, params ConversionEdge[] edges) : IConverter, ITextShapingCheck
    {
        private readonly FakeConverter _inner = new(id, edges);
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        /// <summary>Files <see cref="ScanScripts"/> was called for.</summary>
        public List<string> Checked { get; } = [];
        /// <summary>The <see cref="TextScripts.WithoutWidths"/> answer for a file (default: everything is measured).</summary>
        public Func<string, string?> WithoutWidths { get; set; } = _ => null;
        private int _converted;
        public int Converted => _converted;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public TextScripts ScanScripts(string sourcePath, string sourceFormat)
        {
            lock (Checked)
                Checked.Add(sourcePath);
            return new TextScripts(script(sourcePath), WithoutWidths(sourcePath));
        }

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _converted);
            return _inner.ConvertAsync(step, progress, cancellationToken);
        }
    }

    [Fact]
    public async Task Text_the_engine_cannot_measure_takes_another_route_but_is_never_refused()
    {
        // rhwp#8143: rhwp's width tables don't cover Cyrillic, so its letters overlap — ugly but readable. Such a
        // file takes a route around the unshaped engine when there is one, and still converts when there isn't.
        using var dir = new TempDir();
        var russian = dir.File("russian.docx");
        var english = dir.File("english.docx");
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"));
        var rhwp = new ShapingCheck("rhwp", _ => null, new ConversionEdge("hwpx", "pdf", Unshaped: true))
        {
            WithoutWidths = path => Path.GetFileName(path).StartsWith("russian", StringComparison.Ordinal) ? "Cyrillic" : null,
        };
        var office = new FakeConverter("libreoffice", new ConversionEdge("docx", "pdf", 25));
        var preset = new Preset { TargetFormat = "pdf" };

        await using (var queue = new JobQueue(new ConverterCatalog([writer, rhwp, office])))
        {
            var job = await Run(queue, [russian, english], preset);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(1, rhwp.Converted); // English only
            Assert.Equal("russian.docx→pdf by libreoffice", File.ReadAllText(Path.Combine(dir.Path, "russian.pdf")));
            Assert.Equal(["english.docx", "russian.docx"], rhwp.Checked.Order().Select(Path.GetFileName));
        }

        office.Available = false;
        await using (var queue = new JobQueue(new ConverterCatalog([writer, rhwp, office])))
        {
            var job = await Run(queue, [dir.File("russian-2.docx")], preset);
            var file = Assert.Single(job.Files);
            Assert.Equal(FileState.Done, file.State);
            Assert.EndsWith("→pdf by rhwp", File.ReadAllText(Path.Combine(dir.Path, "russian-2.pdf")));
        }
    }

    [Fact]
    public async Task Text_with_shaping_and_unmeasured_scripts_is_refused_for_shaping()
    {
        // A scan finding both (Arabic + Cyrillic): shaping takes precedence, the file fails with its reason and is
        // never converted through the widths escape (a route kept only because the overlap stays readable).
        using var dir = new TempDir();
        var arabic = dir.File("arabic.docx");
        var writer = new FakeConverter("hwpx-writer", new ConversionEdge("docx", "hwpx"));
        var rhwp = new ShapingCheck("rhwp", _ => "Arabic", new ConversionEdge("hwpx", "pdf", Unshaped: true))
        {
            WithoutWidths = _ => "Cyrillic",
        };
        await using var queue = new JobQueue(new ConverterCatalog([writer, rhwp]));

        var job = await Run(queue, [arabic], new Preset { TargetFormat = "pdf" });

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.needs_shaping", file.ErrorKey);
        Assert.Equal("Arabic", file.ErrorDetail);
        Assert.Equal(0, rhwp.Converted);
    }

    [Fact]
    public async Task Rotate_needs_an_engine_that_turns_images_and_turns_once_on_a_longer_route()
    {
        using var dir = new TempDir();
        var pdf = dir.File("doc.pdf");
        var eps = dir.File("art.eps");
        var turner = new FakeTurner("magick", new ConversionEdge("png", "jpg"));
        var renderer = new FakeTurner("ghostscript", new ConversionEdge("eps", "png"));
        await using var queue = new JobQueue(new ConverterCatalog(
            [new FakeConverter("pdfsharp", new ConversionEdge("pdf", "pdf")), turner, renderer]));

        // PDF → PDF only copies pages: not "rotated" without turning anything.
        var copied = await Run(queue, [pdf], new Preset { TargetFormat = BuiltInData.SameAsSource, Image = { Rotation = ImageRotation.Left90 } });
        Assert.Equal(JobState.Failed, copied.State);
        Assert.Equal("error.cannot_turn", copied.Files.Single().ErrorKey);
        Assert.False(File.Exists(Path.Combine(dir.Path, "doc (1).pdf")));

        // EPS → PNG → JPG: both engines turn images, only the first one is asked to (not 90° twice = 180°).
        var turned = await Run(queue, [eps], new Preset { TargetFormat = "jpg", Image = { Rotation = ImageRotation.Left90 } });
        Assert.Equal(JobState.Completed, turned.State);
        Assert.Equal([("png", ImageRotation.Left90)], renderer.Asked);
        Assert.Equal([("jpg", ImageRotation.None)], turner.Asked);

        // Without rotation nothing changes.
        var plain = await Run(queue, [pdf], new Preset { TargetFormat = BuiltInData.SameAsSource });
        Assert.Equal(JobState.Completed, plain.State);
    }

    [Fact]
    public async Task A_step_before_the_turning_one_gets_the_preset_without_rotation()
    {
        // STL → PNG (an engine that renders with the image options but doesn't say it turns) → HEIC (one that turns):
        // only the HEIC step turns, or the picture would be turned twice.
        using var dir = new TempDir();
        var model = dir.File("part.stl");
        var renderer = new FakeRecorder("model3d", new ConversionEdge("stl", "png"));
        var heic = new FakeTurner("ffmpeg", new ConversionEdge("png", "heic"));
        await using var queue = new JobQueue(new ConverterCatalog([renderer, heic]));

        var job = await Run(queue, [model], new Preset { TargetFormat = "heic", Image = { Rotation = ImageRotation.Left90 } });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([("png", ImageRotation.None)], renderer.Asked);
        Assert.Equal([("heic", ImageRotation.Left90)], heic.Asked);
    }

    [Fact]
    public async Task Playback_speed_changes_only_in_the_step_that_writes_the_output()
    {
        // MP4 → GIF → WebP: both engines keep the animation, only the last one may change its speed (not 2 × 2 = 4×).
        using var dir = new TempDir();
        var video = dir.File("clip.mp4");
        var ffmpeg = new FakeRecorder("ffmpeg", new ConversionEdge("mp4", "gif"));
        var magick = new FakeRecorder("magick", new ConversionEdge("gif", "webp"));
        await using var queue = new JobQueue(new ConverterCatalog([ffmpeg, magick]));
        var preset = new Preset { TargetFormat = "webp", Image = { AnimationSpeed = 2 } };

        var job = await Run(queue, [video], preset);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([("gif", 1.0)], ffmpeg.Speeds);
        Assert.Equal([("webp", 2.0)], magick.Speeds);
        Assert.Equal(2, preset.Image.AnimationSpeed); // the job's preset itself is left alone
    }

    [Fact]
    public async Task Keep_dates_gives_outputs_the_dates_of_their_source()
    {
        using var dir = new TempDir();
        var taken = dir.File("taken.jpg");
        var plain = dir.File("plain.jpg");
        var created = new DateTime(2019, 7, 1, 9, 30, 0, DateTimeKind.Utc);
        var modified = new DateTime(2019, 7, 2, 18, 5, 0, DateTimeKind.Utc);
        foreach (var source in new[] { taken, plain })
        {
            File.SetCreationTimeUtc(source, created);
            File.SetLastWriteTimeUtc(source, modified);
        }
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));

        var keep = new Preset { TargetFormat = "png", Output = { KeepDates = true } };
        await Run(queue, [taken], keep);
        await Run(queue, [plain], new Preset { TargetFormat = "png" });

        var output = Path.Combine(dir.Path, "taken.png");
        // Linux file systems keep no creation time a program can set: there only the modification time is kept.
        if (!OperatingSystem.IsLinux())
            Assert.Equal(created, File.GetCreationTimeUtc(output));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(output));
        // Without the option the output has the time it was made.
        Assert.True(File.GetLastWriteTimeUtc(Path.Combine(dir.Path, "plain.png")) > DateTime.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task Every_frame_is_saved_only_for_videos_and_the_frame_targets()
    {
        using var dir = new TempDir();
        var video = dir.File("clip.mp4");
        var photo = dir.File("photo.png");
        var ffmpeg = new FakeRecorder("ffmpeg", new ConversionEdge("mp4", "png"),
            new ConversionEdge("mp4", "png", FrameSequence: true), new ConversionEdge("mp4", "jpg", FrameSequence: true));
        var magick = new FakeTurner("magick", new ConversionEdge("png", "jpg"), new ConversionEdge("png", "webp"));
        await using var queue = new JobQueue(new ConverterCatalog([ffmpeg, magick]));

        // Without "save every frame" a video → JPG is a still frame the image engine turns, as always.
        var turned = await Run(queue, [video], new Preset { TargetFormat = "jpg", Image = { Rotation = ImageRotation.Left90 } });
        Assert.Equal(JobState.Completed, turned.State);
        Assert.Equal([("mp4", "png", false)], ffmpeg.Steps);
        Assert.Equal([("jpg", ImageRotation.Left90)], magick.Asked);

        // With it: one step that saves the frames.
        ffmpeg.Steps.Clear();
        var frames = await Run(queue, [video], new Preset { TargetFormat = "jpg", Media = { SaveEveryFrame = true } });
        Assert.Equal(JobState.Completed, frames.State);
        Assert.Equal([("mp4", "jpg", true)], ffmpeg.Steps);

        // A target frames can't be (left over from an earlier PNG target) or a picture: converted as usual.
        ffmpeg.Steps.Clear();
        await Run(queue, [video], new Preset { TargetFormat = "webp", Media = { SaveEveryFrame = true } });
        await Run(queue, [photo], new Preset { TargetFormat = "jpg", Media = { SaveEveryFrame = true } });
        Assert.Equal([("mp4", "png", false)], ffmpeg.Steps);
    }

    [Fact]
    public async Task A_refused_conversion_says_why_in_the_users_language()
    {
        using var dir = new TempDir();
        var video = dir.File("long.mp4");
        var ffmpeg = new FakeConverter("ffmpeg", new ConversionEdge("mp4", "png", FrameSequence: true))
        {
            Failure = new ConversionRefusedException("error.too_many_frames", "216,000 > 100,000"),
        };
        await using var queue = new JobQueue(new ConverterCatalog([ffmpeg]));

        var job = await Run(queue, [video], new Preset { TargetFormat = "png", Media = { SaveEveryFrame = true } });

        var file = job.Files.Single();
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal(("error.too_many_frames", "216,000 > 100,000"), (file.ErrorKey, file.ErrorDetail));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_mixed_drop_selects_extraction_per_source_and_does_not_retry_a_refused_motion_photo(bool motion, bool refused)
    {
        using var dir = new TempDir();
        var from = motion ? "jpg" : "mp4";
        var target = motion ? "mp4" : "jpg";
        var named = dir.File("named." + from);
        var plain = dir.File("plain.png");
        var special = new FakeConverter("extraction", new ConversionEdge(from, target, FrameSequence: !motion, MotionPhoto: motion))
        {
            Failure = refused ? new ConversionRefusedException("error.no_motion_photo") : null,
        };
        var ordinary = new FakeConverter("ordinary", new ConversionEdge(from, target), new ConversionEdge("png", target));
        await using var queue = new JobQueue(new ConverterCatalog([special, ordinary]));
        var preset = new Preset { TargetFormat = target, Media = { SaveEveryFrame = !motion, ExtractMotionPhoto = motion } };

        var job = await Run(queue, [named, plain], preset);

        Assert.Equal([named], special.OriginalSources);
        Assert.Equal([plain], ordinary.OriginalSources);
        var namedResult = job.Files.Single(f => f.SourcePath == named);
        var plainResult = job.Files.Single(f => f.SourcePath == plain);
        Assert.Equal(FileState.Done, plainResult.State);
        Assert.EndsWith("by ordinary", File.ReadAllText(Assert.Single(plainResult.Outputs)));
        if (refused)
        {
            Assert.Equal(JobState.CompletedWithErrors, job.State);
            Assert.Equal(FileState.Failed, namedResult.State);
            Assert.Equal("error.no_motion_photo", namedResult.ErrorKey);
            Assert.Empty(namedResult.Outputs);
        }
        else
        {
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(FileState.Done, namedResult.State);
            Assert.EndsWith("by extraction", File.ReadAllText(Assert.Single(namedResult.Outputs)));
        }
    }

    [Fact]
    public async Task Multi_step_route_keeps_intermediates_out_of_the_output_folder()
    {
        using var dir = new TempDir();
        var source = dir.File("doc.hwpx");
        var catalog = new ConverterCatalog([
            new FakeConverter("layout", new ConversionEdge("hwpx", "pdf")),
            new FakeConverter("pdfium", new ConversionEdge("pdf", "png")) { OutputsPerInput = 2 },
        ]);
        await using var queue = new JobQueue(catalog);

        var job = await Run(queue, [source], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(["doc.hwpx", "doc_p1.png", "doc_p2.png"], Directory.GetFiles(dir.Path).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Failures_are_isolated_per_file()
    {
        using var dir = new TempDir();
        var ok = dir.File("a.jpg");
        var unsupported = dir.File("b.xyz");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));

        var job = await Run(queue, [ok, unsupported], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.CompletedWithErrors, job.State);
        Assert.Equal("error.unsupported_source", job.Files[1].ErrorKey);
    }

    [Fact]
    public async Task An_empty_file_fails_as_empty_before_any_engine_sees_it()
    {
        // A DOCX made with "New" in Explorer is 0 bytes until Word saves it (#157).
        using var dir = new TempDir();
        var empty = dir.File("new.docx", "");
        var ok = dir.File("a.jpg");
        var converter = new FakeConverter("docx-writer", new ConversionEdge("docx", "pdf"), new ConversionEdge("jpg", "pdf"));
        await using var queue = new JobQueue(new ConverterCatalog([converter]));

        var job = await Run(queue, [empty, ok], new Preset { TargetFormat = "pdf" });

        Assert.Equal(JobState.CompletedWithErrors, job.State);
        Assert.Equal(FileState.Failed, job.Files[0].State);
        Assert.Equal("error.empty_file", job.Files[0].ErrorKey);
        Assert.Null(job.Files[0].ErrorDetail);
        Assert.False(File.Exists(Path.Combine(dir.Path, "new.pdf")));
        Assert.Equal(FileState.Done, job.Files[1].State);
    }

    [Fact]
    public async Task An_empty_pdf_fails_as_empty_instead_of_breaking_the_merge()
    {
        using var dir = new TempDir();
        var photo = dir.File("1.jpg");
        var empty = dir.File("2.pdf", "");
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("pdfsharp", new ConversionEdge("jpg", "pdf"))]), merger);

        var job = await Run(queue, [photo, empty], new Preset { TargetFormat = "pdf", Pdf = { MergeIntoSingle = true } });

        Assert.Equal("error.empty_file", job.Files[1].ErrorKey);
        Assert.Equal(["1.pdf"], merger.Inputs.Select(Path.GetFileName));
    }

    [Fact]
    public async Task Combine_still_packs_empty_files_and_folders()
    {
        // Packing changes nothing: an empty file goes into the archive as it is.
        using var dir = new TempDir();
        var empty = dir.File("empty.txt", "");
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "folder")).FullName;
        var combiner = new FakeCombiner();
        await using var queue = new JobQueue(new ConverterCatalog([]), combiner: combiner);

        var job = await Run(queue, [empty, folder], new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true } });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([empty, folder], combiner.Inputs);
    }

    [Fact]
    public async Task A_folder_ending_in_a_separator_is_packed_next_to_itself()
    {
        // The command line keeps "Photos\" as typed: the archive is still Photos_files.zip beside the folder.
        using var dir = new TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "Photos")).FullName;
        await using var queue = new JobQueue(new ConverterCatalog([]), combiner: new FakeCombiner());
        var preset = new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true }, Output = { FileNamePattern = "{name}_files" } };

        var job = await Run(queue, [folder + Path.DirectorySeparatorChar], preset);

        Assert.Equal(Path.Combine(dir.Path, "Photos_files.zip"), job.Outputs.Single());
    }

    [Fact]
    public async Task No_route_is_reported()
    {
        using var dir = new TempDir();
        await using var queue = new JobQueue(new ConverterCatalog([]));

        var job = await Run(queue, [dir.File("a.docx")], new Preset { TargetFormat = "hwpx" });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.no_route", job.Files[0].ErrorKey);
    }

    [Fact]
    public async Task Engine_exceptions_mark_the_file_failed()
    {
        using var dir = new TempDir();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("x", new ConversionEdge("jpg", "png")) { Throw = true }]));

        var job = await Run(queue, [dir.File("a.jpg")], new Preset { TargetFormat = "png" });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("error.conversion_failed", job.Files[0].ErrorKey);
    }

    [Fact]
    public async Task Same_as_source_target_reencodes_in_place_format()
    {
        using var dir = new TempDir();
        var source = dir.File("a.jpg");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "jpg"))]));

        var job = await Run(queue, [source], new Preset { TargetFormat = BuiltInData.SameAsSource, Output = { FileNamePattern = "{name}_50" } });

        Assert.Equal(JobState.Completed, job.State);
        Assert.True(File.Exists(Path.Combine(dir.Path, "a_50.jpg")));
        Assert.Equal("x", File.ReadAllText(source)); // source untouched
    }

    [Fact]
    public async Task Merge_converts_to_pdf_then_merges_in_order()
    {
        using var dir = new TempDir();
        var first = dir.File("1.jpg");
        var second = dir.File("2.pdf");
        var third = dir.File("3.png");
        var merger = new FakeMerger();
        var catalog = new ConverterCatalog([new FakeConverter("pdfsharp", new ConversionEdge("jpg", "pdf"), new ConversionEdge("png", "pdf"))]);
        await using var queue = new JobQueue(catalog, merger);

        var job = await Run(queue, [first, second, third],
            new Preset
            {
                TargetFormat = "pdf",
                Pdf = { MergeIntoSingle = true, InsertBlankPageBetweenFiles = true },
                Output = { FileNamePattern = "{name}_merged" }
            });

        Assert.Equal(JobState.Completed, job.State);
        var merged = Path.Combine(dir.Path, "1_merged.pdf");
        Assert.Equal("1.pdf|2.pdf|3.pdf", File.ReadAllText(merged));
        Assert.Equal(second, merger.Inputs[1]); // existing PDFs are merged as-is
        Assert.Equal([true, true, false], merger.MergeInputs.Select(input => input.BlankPageAfter));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Source_bookmarks_pair_original_names_with_direct_and_converted_pdfs(bool sourceBookmarks, bool normalizePaper)
    {
        using var dir = new TempDir();
        var pdf = dir.File("report.pdf");
        var image = dir.File("photo.jpg");
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("pdf", new ConversionEdge("jpg", "pdf"))]), merger);

        var job = await Run(queue, [pdf, image], new Preset
        {
            TargetFormat = "pdf",
            Pdf =
            {
                MergeIntoSingle = true, SourceBookmarks = sourceBookmarks, NormalizeMergePaper = normalizePaper,
                MergePaper = PdfSheetPaper.Letter, MergeOrientation = PdfSheetOrientation.Landscape
            },
            Output = { FileNamePattern = "{name}_merged" }
        });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(sourceBookmarks, merger.SourceBookmarks);
        Assert.Equal(normalizePaper ? new PdfMergePaper(PdfSheetPaper.Letter, PdfSheetOrientation.Landscape) : (PdfMergePaper?)null,
            merger.Paper);
        Assert.Equal(new PdfMergeInput(pdf, "report.pdf"), merger.MergeInputs[0]);
        var converted = merger.MergeInputs[1];
        Assert.Equal("photo.jpg", converted.SourceName);
        Assert.Equal("photo.pdf", Path.GetFileName(converted.PdfPath));
        Assert.NotEqual(image, converted.PdfPath);
        Assert.StartsWith(JobQueue.DefaultWorkRoot + Path.DirectorySeparatorChar, converted.PdfPath);
        Assert.Equal(2, merger.MergeInputs.Count);
    }

    [Fact]
    public async Task Source_bookmarks_skip_failed_slots_without_shifting_names()
    {
        using var dir = new TempDir();
        var first = dir.File("first.jpg");
        var broken = dir.File("broken.png");
        var last = dir.File("last.jpg");
        var merger = new FakeMerger();
        var catalog = new ConverterCatalog([
            new FakeConverter("pdf", new ConversionEdge("jpg", "pdf")),
            new FakeConverter("broken", new ConversionEdge("png", "pdf")) { Throw = true }
        ]);
        await using var queue = new JobQueue(catalog, merger);

        var job = await Run(queue, [first, broken, last],
            new Preset
            {
                TargetFormat = "pdf",
                Pdf =
                {
                    MergeIntoSingle = true, SourceBookmarks = true, NormalizeMergePaper = true,
                    MergePaper = PdfSheetPaper.A3, MergeOrientation = PdfSheetOrientation.Portrait
                }
            });

        Assert.Equal(FileState.Failed, job.Files[1].State);
        Assert.Equal(["first.jpg", "last.jpg"], merger.MergeInputs.Select(input => input.SourceName));
        Assert.Equal(["first.pdf", "last.pdf"], merger.MergeInputs.Select(input => Path.GetFileName(input.PdfPath)));
        Assert.True(merger.SourceBookmarks);
        Assert.Equal(new PdfMergePaper(PdfSheetPaper.A3, PdfSheetOrientation.Portrait), merger.Paper);
    }

    [Fact]
    public async Task Merge_paper_is_passed_when_only_one_pdf_survives_after_the_first_input_fails()
    {
        using var dir = new TempDir();
        var broken = dir.File("broken.png");
        var survivor = dir.File("survivor.pdf");
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([
            new FakeConverter("broken", new ConversionEdge("png", "pdf")) { Throw = true }
        ]), merger);

        var job = await Run(queue, [broken, survivor], new Preset
        {
            TargetFormat = "pdf",
            Pdf =
            {
                MergeIntoSingle = true, NormalizeMergePaper = true,
                MergePaper = PdfSheetPaper.SameAsFirstPage, MergeOrientation = PdfSheetOrientation.Auto
            },
            Output = { FileNamePattern = "{name}_merged" }
        });

        Assert.Equal(JobState.CompletedWithErrors, job.State);
        Assert.Equal(FileState.Failed, job.Files[0].State);
        Assert.Equal(FileState.Done, job.Files[1].State);
        Assert.Equal(new PdfMergeInput(survivor, "survivor.pdf"), Assert.Single(merger.MergeInputs));
        Assert.Equal(new PdfMergePaper(PdfSheetPaper.SameAsFirstPage, PdfSheetOrientation.Auto), merger.Paper);
        Assert.False(merger.SourceBookmarks);
        Assert.True(File.Exists(Assert.Single(job.Outputs)));
        Assert.Equal("x", File.ReadAllText(survivor));
    }

    // The queue converts at most ProcessorCount files at once. A and enough held files fill every worker but B's,
    // so the last file can start only after B's whole run, its slot included, is over, and before A is released.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Source_bookmarks_keep_input_order_when_conversions_finish_in_reverse(bool normalizePaper)
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "Needs two files converting at once.");
        using var dir = new TempDir();
        var first = dir.File("a.jpg");
        var second = dir.File("b.jpg");
        var held = Enumerable.Range(0, Environment.ProcessorCount - 2).Select(i => dir.File($"held-{i:D3}.jpg")).ToList();
        var last = dir.File("z.jpg");
        string[] files = [first, second, .. held, last];
        var converter = new ReversePdfConverter(first, second, last);
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([converter]), merger);
        var job = new ConversionJob(files,
            new Preset
            {
                TargetFormat = "pdf",
                Pdf =
                {
                    MergeIntoSingle = true, SourceBookmarks = true, NormalizeMergePaper = normalizePaper,
                    MergePaper = PdfSheetPaper.SameAsFirstPage, MergeOrientation = PdfSheetOrientation.Auto
                }
            }, "Test");
        var running = queue.RunAsync(job);

        try
        {
            await converter.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            await converter.LastStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(converter.FirstCompleted.Task.IsCompleted);
        }
        finally
        {
            converter.Release.TrySetResult();
            await running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }

        Assert.Equal(JobState.Completed, job.State);
        Assert.True(converter.FirstCompleted.Task.IsCompletedSuccessfully);
        Assert.Equal(files.Select(Path.GetFileName), merger.MergeInputs.Select(input => input.SourceName));
        Assert.Equal(files.Select(f => Path.ChangeExtension(Path.GetFileName(f), ".pdf")),
            merger.MergeInputs.Select(input => Path.GetFileName(input.PdfPath)));
        Assert.True(merger.SourceBookmarks);
        Assert.Equal(normalizePaper ? new PdfMergePaper(PdfSheetPaper.SameAsFirstPage, PdfSheetOrientation.Auto) : (PdfMergePaper?)null,
            merger.Paper);
    }

    [Fact]
    public async Task Source_bookmarks_keep_duplicate_basenames_and_repeated_inputs()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(Path.Combine(dir.Path, "one"));
        Directory.CreateDirectory(Path.Combine(dir.Path, "two"));
        var first = dir.File(Path.Combine("one", "report.pdf"));
        var second = dir.File(Path.Combine("two", "report.pdf"));
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([]), merger);

        var job = await Run(queue, [first, second, first], new Preset
        {
            TargetFormat = "pdf",
            Pdf = { MergeIntoSingle = true, SourceBookmarks = true },
            Output = { FileNamePattern = "{name}_merged" }
        });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([
            new PdfMergeInput(first, "report.pdf"),
            new PdfMergeInput(second, "report.pdf"),
            new PdfMergeInput(first, "report.pdf")
        ], merger.MergeInputs);
        Assert.True(merger.SourceBookmarks);
    }

    [Theory]
    [InlineData("pdf", false, 2)]
    [InlineData("png", true, 2)]
    [InlineData("mp4", true, 2)]
    [InlineData("docx", true, 2)]
    [InlineData("zip", true, 2)]
    [InlineData("pdf", true, 1)]
    public async Task Source_bookmarks_are_not_applied_without_an_actual_pdf_merge(string target, bool merge, int count)
    {
        using var dir = new TempDir();
        var sources = Enumerable.Range(0, count).Select(i => dir.File($"{i}.jpg")).ToArray();
        var merger = new FakeMerger();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("writer", new ConversionEdge("jpg", target))]), merger);

        var job = await Run(queue, sources,
            new Preset
            {
                TargetFormat = target,
                Pdf =
                {
                    MergeIntoSingle = merge, SourceBookmarks = true, NormalizeMergePaper = true,
                    MergePaper = PdfSheetPaper.A3, MergeOrientation = PdfSheetOrientation.Landscape
                }
            });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(count, job.Outputs.Count());
        Assert.Empty(merger.MergeInputs);
        Assert.Null(merger.SourceBookmarks);
        Assert.Null(merger.Paper);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("finish")]
    [InlineData("archive")]
    public async Task Merge_paper_runs_before_finishing_and_archiving_and_discards_failed_outputs(string? failingStage)
    {
        using var dir = new TempDir();
        var image = dir.File("photo.jpg");
        var pdf = dir.File("report.pdf");
        var pipeline = new MergePaperPipeline(failingStage);
        await using var queue = new JobQueue(new ConverterCatalog([pipeline]), pipeline);
        var job = await Run(queue, [image, pdf], new Preset
        {
            TargetFormat = "pdf",
            Pdf =
            {
                MergeIntoSingle = true, SourceBookmarks = true, NormalizeMergePaper = true,
                MergePaper = PdfSheetPaper.A3, MergeOrientation = PdfSheetOrientation.Landscape,
                PageSize = PdfPageSize.A4, MarginMm = 8, PageNumbers = true
            },
            Document = { PdfA = true },
            Output = { FileNamePattern = "{name}_merged" }
        });

        string[] expectedEvents = failingStage == "finish"
            ? ["convert", "normalize", "finish"]
            : ["convert", "normalize", "finish", "archive"];
        Assert.Equal(expectedEvents, pipeline.Events);
        Assert.Equal(new PdfMergePaper(PdfSheetPaper.A3, PdfSheetOrientation.Landscape), pipeline.Paper);
        Assert.True(pipeline.SourceBookmarks);
        Assert.NotNull(pipeline.ConvertedOptions);
        Assert.Equal(PdfPageSize.A4, pipeline.ConvertedOptions.PageSize);
        Assert.Equal(8, pipeline.ConvertedOptions.MarginMm);
        if (failingStage is null)
        {
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal("normalized|finished|archived", File.ReadAllText(Assert.Single(job.Outputs)));
            Assert.True(pipeline.ArchivedChanged);
        }
        else
        {
            Assert.Equal(JobState.Failed, job.State);
            Assert.Empty(job.Outputs);
            Assert.False(File.Exists(Path.Combine(dir.Path, "photo_merged.pdf")));
        }
        Assert.Equal("x", File.ReadAllText(image));
        Assert.Equal("x", File.ReadAllText(pdf));
    }

    [Theory]
    [InlineData("error.merge_paper_geometry")]
    [InlineData("error.merge_paper_limit")]
    public async Task A_refused_merge_fails_every_merged_file_with_its_reason_and_writes_nothing(string errorKey)
    {
        using var dir = new TempDir();
        var image = dir.File("photo.jpg");
        var pdf = dir.File("report.pdf");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("writer", new ConversionEdge("jpg", "pdf"))]),
            new RefusingMerger(errorKey));
        var job = await Run(queue, [image, pdf], new Preset
        {
            TargetFormat = "pdf",
            Pdf = { MergeIntoSingle = true, NormalizeMergePaper = true },
            Output = { FileNamePattern = "{name}_merged" }
        });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.All(job.Files, f =>
        {
            Assert.Equal(FileState.Failed, f.State);
            Assert.Equal(errorKey, f.ErrorKey);
            Assert.Equal("page 2", f.ErrorDetail);
        });
        Assert.False(File.Exists(Path.Combine(dir.Path, "photo_merged.pdf")));
        Assert.Equal("x", File.ReadAllText(image));
        Assert.Equal("x", File.ReadAllText(pdf));
    }

    private sealed class RefusingMerger(string errorKey) : IPdfMerger
    {
        public Task MergeAsync(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks, PdfMergePaper? paper,
            CancellationToken cancellationToken)
        {
            File.WriteAllText(outputPath, "half");
            throw new ConversionRefusedException(errorKey, "page 2");
        }
    }

    private static readonly Preset MergePdfPreset = new()
    {
        TargetFormat = "pdf",
        Pdf = { MergeIntoSingle = true },
        Output = { FileNamePattern = "{name}_merged" }
    };

    private static readonly Preset MultiPageTiffPreset = new() { TargetFormat = "tiff", Image = { MultiPageTiff = true } };

    [Fact]
    public async Task Cancelling_during_a_pdf_merge_cancels_the_job_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var image = dir.File("photo.jpg");
        var pdf = dir.File("report.pdf");
        ConversionJob? running = null;
        var merger = new FailingMerger(() => new OperationCanceledException(), () => running!.Cancel());
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("writer", new ConversionEdge("jpg", "pdf"))]), merger);

        running = new ConversionJob([image, pdf], MergePdfPreset, "Test");
        await queue.RunAsync(running);

        Assert.Equal(JobState.Cancelled, running.State);
        Assert.All(running.Files, f => Assert.Equal(FileState.Cancelled, f.State));
        Assert.Empty(running.Outputs);
        Assert.False(File.Exists(Path.Combine(dir.Path, "photo_merged.pdf")));
    }

    [Fact]
    public async Task A_pdf_merge_that_throws_fails_every_merged_file_with_the_message_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var image = dir.File("photo.jpg");
        var pdf = dir.File("report.pdf");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("writer", new ConversionEdge("jpg", "pdf"))]),
            new FailingMerger(() => new IOException("disk full")));

        var job = await Run(queue, [image, pdf], MergePdfPreset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.All(job.Files, f =>
        {
            Assert.Equal(FileState.Failed, f.State);
            Assert.Equal("error.conversion_failed", f.ErrorKey);
            Assert.Equal("disk full", f.ErrorDetail);
        });
        Assert.False(File.Exists(Path.Combine(dir.Path, "photo_merged.pdf")));
        Assert.Equal("x", File.ReadAllText(image));
        Assert.Equal("x", File.ReadAllText(pdf));
    }

    [Fact]
    public async Task A_timeout_inside_the_pdf_merger_is_an_error_not_a_cancel()
    {
        using var dir = new TempDir();
        var image = dir.File("photo.jpg");
        var pdf = dir.File("report.pdf");
        // The merger gives up on its own (not the job's cancel): the files are told as failed, not shown as cancelled.
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("writer", new ConversionEdge("jpg", "pdf"))]),
            new FailingMerger(() => new OperationCanceledException("merger timed out")));

        var job = await Run(queue, [image, pdf], MergePdfPreset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.All(job.Files, f =>
        {
            Assert.Equal(FileState.Failed, f.State);
            Assert.Equal("error.conversion_failed", f.ErrorKey);
        });
        Assert.False(File.Exists(Path.Combine(dir.Path, "photo_merged.pdf")));
    }

    [Fact]
    public async Task Cancelling_during_a_multi_page_tiff_merge_cancels_the_job_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var b = dir.File("b.jpg");
        ConversionJob? running = null;
        var merger = new FailingMerger(() => new OperationCanceledException(), () => running!.Cancel());
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "tiff"))]), tiffMerger: merger);

        running = new ConversionJob([a, b], MultiPageTiffPreset, "Test");
        await queue.RunAsync(running);

        Assert.Equal(JobState.Cancelled, running.State);
        Assert.All(running.Files, f => Assert.Equal(FileState.Cancelled, f.State));
        Assert.Empty(running.Outputs);
        Assert.False(File.Exists(Path.Combine(dir.Path, "a.tiff")));
    }

    [Fact]
    public async Task A_multi_page_tiff_merge_that_throws_fails_every_file_with_the_message_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var b = dir.File("b.jpg");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "tiff"))]),
            tiffMerger: new FailingMerger(() => new IOException("disk full")));

        var job = await Run(queue, [a, b], MultiPageTiffPreset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.All(job.Files, f =>
        {
            Assert.Equal(FileState.Failed, f.State);
            Assert.Equal("error.conversion_failed", f.ErrorKey);
            Assert.Equal("disk full", f.ErrorDetail);
        });
        Assert.False(File.Exists(Path.Combine(dir.Path, "a.tiff")));
    }

    [Fact]
    public async Task A_refused_multi_page_tiff_merge_fails_every_file_with_its_reason_and_leaves_no_output()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var b = dir.File("b.jpg");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "tiff"))]),
            tiffMerger: new FailingMerger(() => new ConversionRefusedException("error.size_limit", "page 2")));

        var job = await Run(queue, [a, b], MultiPageTiffPreset);

        Assert.Equal(JobState.Failed, job.State);
        Assert.Empty(job.Outputs);
        Assert.All(job.Files, f =>
        {
            Assert.Equal(FileState.Failed, f.State);
            Assert.Equal("error.size_limit", f.ErrorKey);
            Assert.Equal("page 2", f.ErrorDetail);
        });
        Assert.False(File.Exists(Path.Combine(dir.Path, "a.tiff")));
    }

    /// <summary>Writes half an output, runs <paramref name="before"/> (a cancel, say), then throws what <paramref name="failure"/> makes.</summary>
    private sealed class FailingMerger(Func<Exception> failure, Action? before = null) : IPdfMerger, ITiffMerger
    {
        public Task MergeAsync(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks, PdfMergePaper? paper,
            CancellationToken cancellationToken) => Fail(outputPath);

        public Task MergeAsync(IReadOnlyList<string> inputPaths, string outputPath, ImageOptions options, CancellationToken cancellationToken) =>
            Fail(outputPath);

        private Task Fail(string outputPath)
        {
            File.WriteAllText(outputPath, "half");
            before?.Invoke();
            throw failure();
        }
    }

    private sealed class MergePaperPipeline(string? failingStage) : IConverter, IPdfMerger, IPdfFinisher, IPdfArchiver
    {
        private readonly FakeConverter _writer = new("pipeline", new ConversionEdge("jpg", "pdf"));
        public string Id => _writer.Id;
        public string DisplayName => _writer.DisplayName;
        public IReadOnlyList<ConversionEdge> Edges => _writer.Edges;
        public int MaxParallelism => 0;
        public List<string> Events { get; } = [];
        public PdfMergePaper? Paper { get; private set; }
        public bool SourceBookmarks { get; private set; }
        public PdfOptions? ConvertedOptions { get; private set; }
        public bool ArchivedChanged { get; private set; }
        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            Events.Add("convert");
            ConvertedOptions = step.Preset.Pdf;
            return _writer.ConvertAsync(step, progress, cancellationToken);
        }

        public Task MergeAsync(IReadOnlyList<PdfMergeInput> inputs, string outputPath, bool sourceBookmarks, PdfMergePaper? paper,
            CancellationToken cancellationToken)
        {
            Events.Add("normalize");
            Paper = paper;
            SourceBookmarks = sourceBookmarks;
            File.WriteAllText(outputPath, "normalized");
            return Task.CompletedTask;
        }

        public Task FinishAsync(string path, PdfOptions options, CancellationToken cancellationToken)
        {
            Events.Add("finish");
            File.AppendAllText(path, "|finished");
            if (failingStage == "finish")
                throw new InvalidOperationException("finishing failed");
            return Task.CompletedTask;
        }

        public Task<PdfArchiveOutcome> ArchiveAsync(string path, bool changed, string workDirectory, CancellationToken cancellationToken)
        {
            Events.Add("archive");
            ArchivedChanged = changed;
            File.AppendAllText(path, "|archived");
            if (failingStage == "archive")
                throw new InvalidOperationException("archiving failed");
            return Task.FromResult(PdfArchiveOutcome.Archived);
        }
    }

    private sealed class ReversePdfConverter(string first, string second, string last) : IConverter
    {
        private readonly FakeConverter _writer = new("reverse", new ConversionEdge("jpg", "pdf"));
        public string Id => _writer.Id;
        public string DisplayName => _writer.DisplayName;
        public IReadOnlyList<ConversionEdge> Edges => _writer.Edges;
        public int MaxParallelism => 0;
        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstCompleted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource LastStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            // B runs straight through; the last file signals it got a worker; A and the held files wait.
            if (step.InputPath == last)
                LastStarted.TrySetResult();
            else if (step.InputPath != second)
            {
                if (step.InputPath == first)
                    FirstStarted.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            var outputs = await _writer.ConvertAsync(step, progress, cancellationToken);
            if (step.InputPath == first)
                FirstCompleted.TrySetResult();
            return outputs;
        }
    }

    [Fact]
    public async Task Multi_page_tiff_converts_every_file_to_pages_then_writes_one_tiff()
    {
        using var dir = new TempDir();
        var scan = dir.File("scan.pdf");
        var photo = dir.File("photo.jpg");
        var fax = dir.File("fax.tiff");
        var merger = new FakeTiffMerger();
        var catalog = new ConverterCatalog([
            new FakeConverter("pdfium", new ConversionEdge("pdf", "tiff")) { OutputsPerInput = 2 },
            new FakeConverter("magick", new ConversionEdge("jpg", "tiff")),
        ]);
        await using var queue = new JobQueue(catalog, tiffMerger: merger);

        var job = await Run(queue, [scan, photo, fax], new Preset { TargetFormat = "tiff", Image = { MultiPageTiff = true } });

        Assert.Equal(JobState.Completed, job.State);
        var output = Assert.Single(job.Outputs);
        Assert.Equal(Path.Combine(dir.Path, "scan.tiff"), output);
        // Both PDF pages, then the photo, then the TIFF as it is.
        Assert.Equal(["scan_p1.tiff", "scan_p2.tiff", "photo.tiff", "fax.tiff"], merger.Inputs.Select(Path.GetFileName));
        Assert.Equal(fax, merger.Inputs[^1]);
    }

    [Fact]
    public async Task Merging_or_joining_pages_with_a_rotation_never_passes_a_file_through_unturned()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        var doc = dir.File("doc.pdf");
        var fax = dir.File("fax.tiff");
        var turner = new FakeTurner("magick", new ConversionEdge("jpg", "pdf"), new ConversionEdge("jpg", "tiff"), new ConversionEdge("tiff", "tiff"));
        var pdfMerger = new FakeMerger();
        var tiffMerger = new FakeTiffMerger();
        await using var queue = new JobQueue(new ConverterCatalog([turner]), pdfMerger, tiffMerger: tiffMerger);

        // A PDF can't be turned: merged unturned it would say "done"; it fails, the photo is still merged.
        var merged = await Run(queue, [photo, doc], new Preset { TargetFormat = "pdf", Pdf = { MergeIntoSingle = true }, Image = { Rotation = ImageRotation.Right90 } });
        Assert.Equal("error.cannot_turn", merged.Files[1].ErrorKey);
        Assert.Equal(["photo.pdf"], pdfMerger.Inputs.Select(Path.GetFileName));

        // A TIFF is turned like the photo before the pages are joined, not added as it is.
        await Run(queue, [photo, fax], new Preset { TargetFormat = "tiff", Image = { MultiPageTiff = true, Rotation = ImageRotation.Right90 } });
        Assert.DoesNotContain(fax, tiffMerger.Inputs);
        Assert.Contains(("tiff", ImageRotation.Right90), turner.Asked);
    }

    [Fact]
    public async Task Combine_packs_every_file_as_is_even_one_or_of_unknown_type()
    {
        using var dir = new TempDir();
        var a = dir.File("report.docx");
        var b = dir.File("data.xyz");
        var combiner = new FakeCombiner();
        // No converter at all: combining must not need a route.
        await using var queue = new JobQueue(new ConverterCatalog([]), combiner: combiner);
        var preset = new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true }, Output = { FileNamePattern = "{name}_files" } };

        var job = await Run(queue, [a, b], preset);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([a, b], combiner.Inputs);
        Assert.Equal(Path.Combine(dir.Path, "report_files.zip"), job.Outputs.Single());
        Assert.All(job.Files, f => Assert.Equal(FileState.Done, f.State));

        var single = await Run(queue, [b], preset);
        Assert.Equal(Path.Combine(dir.Path, "data_files.zip"), single.Outputs.Single());
    }

    [Fact]
    public async Task Combine_uses_the_two_part_extension_and_reports_failures_for_every_file()
    {
        using var dir = new TempDir();
        var a = dir.File("a.txt");
        await using var queue = new JobQueue(new ConverterCatalog([]), combiner: new FakeCombiner());

        var job = await Run(queue, [a], new Preset { TargetFormat = "tgz", Archive = { CombineIntoOne = true } });
        Assert.Equal(Path.Combine(dir.Path, "a.tar.gz"), job.Outputs.Single());

        await using var failing = new JobQueue(new ConverterCatalog([]), combiner: new FakeCombiner { Throw = true });
        var failed = await Run(failing, [a, dir.File("b.txt")], new Preset { TargetFormat = "zip", Archive = { CombineIntoOne = true } });
        Assert.Equal(JobState.Failed, failed.State);
        Assert.All(failed.Files, f => Assert.Equal("boom", f.ErrorDetail));
    }

    [Fact]
    public async Task Without_combine_archive_targets_convert_file_by_file()
    {
        using var dir = new TempDir();
        var combiner = new FakeCombiner();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("archive", new ConversionEdge("rar", "zip"))]), combiner: combiner);

        var job = await Run(queue, [dir.File("a.rar"), dir.File("b.rar")], new Preset { TargetFormat = "zip" });

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(2, job.Outputs.Count());
        Assert.Empty(combiner.Inputs);
    }

    [Fact]
    public async Task Parallel_files_with_the_same_name_do_not_collide()
    {
        using var dir = new TempDir();
        var a = dir.File("same.jpg");
        var b = dir.File("same.png");
        var catalog = new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "webp"), new ConversionEdge("png", "webp"))]);
        await using var queue = new JobQueue(catalog);

        var job = await Run(queue, [a, b], new Preset { TargetFormat = "webp" });

        Assert.Equal(2, job.Outputs.Distinct().Count());
    }

    /// <summary>An engine that writes half a file where it was told to and then fails, or is cancelled.</summary>
    private sealed class HalfWriter(Action<ConversionStep>? whileWriting = null, string from = "jpg") : IConverter
    {
        public string Id => "half";
        public string DisplayName => "half";
        public IReadOnlyList<ConversionEdge> Edges { get; } = [new ConversionEdge(from, "png")];
        public int MaxParallelism => 0;
        public bool Writes { get; init; } = true;
        public bool Available { get; set; } = true;

        /// <summary>Awaited after taking the name and before failing: lets a test run something else meanwhile.</summary>
        public Func<Task>? Hold { get; init; }

        public EngineStatus GetStatus() => Available ? EngineStatus.Available() : EngineStatus.Unavailable("engine.reason.not_installed");

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var path = step.Output.Allocate(step.To)!;
            if (Writes)
                await File.WriteAllTextAsync(path, "half", cancellationToken);
            whileWriting?.Invoke(step);
            if (Hold is not null)
                await Hold();
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("the engine crashed");
        }
    }

    [Fact]
    public async Task A_failed_conversion_leaves_no_half_written_file_and_frees_its_name()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        await using (var failing = new JobQueue(new ConverterCatalog([new HalfWriter()])))
        {
            var job = await Run(failing, [photo], new Preset { TargetFormat = "png" });

            Assert.Equal(JobState.Failed, job.State);
            Assert.False(File.Exists(Path.Combine(dir.Path, "photo.png")));
        }
    }

    [Fact]
    public async Task A_cancelled_conversion_leaves_no_half_written_file_and_a_retry_gets_the_same_name()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        ConversionJob? running = null;
        var half = new HalfWriter(_ => running!.Cancel());
        var good = new FakeConverter("magick", new ConversionEdge("jpg", "png"));
        var catalog = new ConverterCatalog([half, good]);
        await using var queue = new JobQueue(catalog);

        running = new ConversionJob([photo], new Preset { TargetFormat = "png" }, "Test");
        good.Available = false;
        catalog.Refresh();
        await queue.RunAsync(running);
        Assert.Equal(JobState.Cancelled, running.State);
        Assert.False(File.Exists(Path.Combine(dir.Path, "photo.png")));

        // Tried again in the same session: the name the cancelled one had is free again.
        half.Available = false;
        good.Available = true;
        catalog.Refresh();
        var retry = await Run(queue, [photo], new Preset { TargetFormat = "png" });
        Assert.Equal([Path.Combine(dir.Path, "photo.png")], retry.Outputs);
    }

    [Fact]
    public async Task A_name_a_failed_conversion_took_is_free_for_the_next_one()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        var half = new HalfWriter { Writes = false };
        var good = new FakeConverter("magick", new ConversionEdge("jpg", "png")) { Available = false };
        var catalog = new ConverterCatalog([half, good]);
        await using var queue = new JobQueue(catalog);

        Assert.Equal(JobState.Failed, (await Run(queue, [photo], new Preset { TargetFormat = "png" })).State);
        half.Available = false;
        good.Available = true;
        catalog.Refresh();
        var retry = await Run(queue, [photo], new Preset { TargetFormat = "png" });

        Assert.Equal([Path.Combine(dir.Path, "photo.png")], retry.Outputs);
    }

    [Fact]
    public async Task A_failed_conversion_never_deletes_a_file_it_was_to_overwrite()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        var older = dir.File("photo.png", "older");
        await using var queue = new JobQueue(new ConverterCatalog([new HalfWriter { Writes = false }]));

        var job = await Run(queue, [photo], new Preset { TargetFormat = "png", Output = { Conflict = ConflictPolicy.Overwrite } });

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("older", File.ReadAllText(older));
    }

    [Fact]
    public async Task A_failed_conversion_never_deletes_the_file_another_one_was_given_the_same_name_for()
    {
        // "Overwrite" hands photo.gif and photo.jpg the same photo.png. The GIF's engine took it first and fails after
        // the JPG's has finished it: that file stays.
        using var dir = new TempDir();
        var took = new TaskCompletionSource();
        var fail = new TaskCompletionSource();
        var half = new HalfWriter(_ => took.TrySetResult(), from: "gif") { Writes = false, Hold = () => fail.Task };
        var good = new FakeConverter("magick", new ConversionEdge("jpg", "png"));
        await using var queue = new JobQueue(new ConverterCatalog([half, good]));
        var preset = new Preset { TargetFormat = "png", Output = { Conflict = ConflictPolicy.Overwrite } };

        var failing = Run(queue, [dir.File("photo.gif")], preset);
        await took.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var finished = await Run(queue, [dir.File("photo.jpg")], preset);
        fail.SetResult();

        Assert.Equal(JobState.Failed, (await failing).State);
        Assert.Equal([Path.Combine(dir.Path, "photo.png")], finished.Outputs);
        Assert.Contains("by magick", File.ReadAllText(Path.Combine(dir.Path, "photo.png")));
    }

    [Fact]
    public async Task A_failed_conversion_removes_the_subfolder_it_made_but_not_one_that_was_there()
    {
        using var dir = new TempDir();
        await using var queue = new JobQueue(new ConverterCatalog([new HalfWriter()]));
        var preset = new Preset { TargetFormat = "png", Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}" } };

        Assert.Equal(JobState.Failed, (await Run(queue, [dir.File("photo.jpg")], preset)).State);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "photo")));

        var mine = Directory.CreateDirectory(Path.Combine(dir.Path, "scan")).FullName;
        Assert.Equal(JobState.Failed, (await Run(queue, [dir.File("scan.jpg")], preset)).State);
        Assert.True(Directory.Exists(mine));
        Assert.Empty(Directory.EnumerateFileSystemEntries(mine));
    }

    [Fact]
    public async Task Subfolder_only_for_several_files_keeps_a_single_output_next_to_its_source()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        var report = dir.File("report.pdf");
        var catalog = new ConverterCatalog([
            new FakeConverter("magick", new ConversionEdge("jpg", "png")),
            new FakeConverter("pdfium", new ConversionEdge("pdf", "png")) { OutputsPerInput = 3 },
        ]);
        await using var queue = new JobQueue(catalog);
        var preset = new Preset
        {
            TargetFormat = "png",
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}", SubfolderOnlyForSeveralFiles = true },
        };

        var job = await Run(queue, [photo, report], preset);

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal([Path.Combine(dir.Path, "photo.png")], job.Files[0].Outputs);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "photo")));
        Assert.Equal(3, job.Files[1].Outputs.Count);
        Assert.All(job.Files[1].Outputs, o => Assert.Equal(Path.Combine(dir.Path, "report"), Path.GetDirectoryName(o)));
        Assert.All(job.Outputs, o => Assert.True(File.Exists(o)));
    }

    [Fact]
    public async Task Subfolder_only_for_several_files_leaves_a_shared_subfolder_to_the_files_still_in_it()
    {
        using var dir = new TempDir();
        var catalog = new ConverterCatalog([
            new FakeConverter("magick", new ConversionEdge("jpg", "png")),
            new FakeConverter("pdfium", new ConversionEdge("pdf", "png")) { OutputsPerInput = 2 },
        ]);
        await using var queue = new JobQueue(catalog);
        var preset = new Preset
        {
            TargetFormat = "png",
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "converted", SubfolderOnlyForSeveralFiles = true },
        };

        var job = await Run(queue, [dir.File("a.jpg"), dir.File("b.pdf"), dir.File("c.jpg")], preset);

        Assert.Equal(JobState.Completed, job.State);
        Assert.True(File.Exists(Path.Combine(dir.Path, "a.png")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "c.png")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "converted", "b_p1.png")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "converted", "b_p2.png")));
    }

    [Fact]
    public async Task Subfolder_only_for_several_files_applies_the_conflict_policy_next_to_the_source()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        dir.File("photo.png", "older");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));
        var preset = new Preset
        {
            TargetFormat = "png",
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}", SubfolderOnlyForSeveralFiles = true },
        };

        var job = await Run(queue, [photo], preset);

        Assert.Equal([Path.Combine(dir.Path, "photo (2).png")], job.Outputs);
        Assert.Equal("older", File.ReadAllText(Path.Combine(dir.Path, "photo.png")));
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "photo")));
    }

    [Fact]
    public async Task Subfolder_only_for_several_files_saves_a_merged_pdf_next_to_the_first_file()
    {
        using var dir = new TempDir();
        var catalog = new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "pdf"))]);
        await using var queue = new JobQueue(catalog, pdfMerger: new FakeMerger());
        var preset = new Preset
        {
            TargetFormat = "pdf",
            Pdf = { MergeIntoSingle = true },
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}", SubfolderOnlyForSeveralFiles = true },
        };

        var job = await Run(queue, [dir.File("a.jpg"), dir.File("b.jpg")], preset);

        Assert.Equal([Path.Combine(dir.Path, "a.pdf")], job.Outputs);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "a")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Subfolder_only_for_several_files_keeps_a_markdown_file_with_its_picture_folder(bool reserved)
    {
        using var dir = new TempDir();
        var converter = new FakeConverter("pandoc", new ConversionEdge("docx", "md")) { PictureFolder = true, ReservesPictureFolder = reserved };
        await using var queue = new JobQueue(new ConverterCatalog([converter]));
        var preset = new Preset
        {
            TargetFormat = "md",
            Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}", SubfolderOnlyForSeveralFiles = true },
        };

        var job = await Run(queue, [dir.File("report.docx")], preset);

        // Its links point into the folder beside it: the two stay together in the subfolder.
        Assert.Equal([Path.Combine(dir.Path, "report", "report.md")], job.Outputs);
        Assert.True(File.Exists(Path.Combine(dir.Path, "report", "report_files", "img0001.png")));
    }

    [Fact]
    public async Task Subfolder_only_for_several_files_leaves_the_file_in_the_subfolder_when_skip_meets_an_existing_one()
    {
        using var dir = new TempDir();
        var photo = dir.File("photo.jpg");
        dir.File("photo.png", "older");
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));
        var preset = new Preset
        {
            TargetFormat = "png",
            Output =
            {
                Location = OutputLocation.Subfolder, SubfolderName = "{name}", SubfolderOnlyForSeveralFiles = true,
                Conflict = ConflictPolicy.Skip,
            },
        };

        var job = await Run(queue, [photo], preset);

        Assert.Equal([Path.Combine(dir.Path, "photo", "photo.png")], job.Outputs);
        Assert.Equal("older", File.ReadAllText(Path.Combine(dir.Path, "photo.png")));
    }

    [Fact]
    public async Task Without_subfolder_only_for_several_files_a_single_output_stays_in_the_subfolder()
    {
        using var dir = new TempDir();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));
        var preset = new Preset { TargetFormat = "png", Output = { Location = OutputLocation.Subfolder, SubfolderName = "{name}" } };

        var job = await Run(queue, [dir.File("photo.jpg")], preset);

        Assert.Equal([Path.Combine(dir.Path, "photo", "photo.png")], job.Outputs);
    }

    [Fact]
    public void Work_folders_a_crash_left_behind_are_deleted_and_running_ones_kept()
    {
        using var root = new TempDir();
        var old = DateTime.UtcNow.AddDays(-3);
        string Folder(string name, DateTime written, string? nested = null)
        {
            var folder = Path.Combine(root.Path, name);
            Directory.CreateDirectory(Path.Combine(folder, "a1b2c3d4"));
            var file = Path.Combine(folder, "a1b2c3d4", "page.tiff");
            File.WriteAllText(file, "x");
            File.SetLastWriteTimeUtc(file, nested is null ? written : DateTime.UtcNow);
            Directory.SetLastWriteTimeUtc(Path.Combine(folder, "a1b2c3d4"), written);
            Directory.SetLastWriteTimeUtc(folder, written);
            return folder;
        }

        var crashed = Folder("0123456789", old);
        var running = Folder("abcdef0123", DateTime.UtcNow);
        // Made days ago, but a long encode is still writing into it.
        var encoding = Folder("fedcba9876", old, nested: "still writing");
        var web = Folder("web", old);
        var other = Folder("not-a-job", old);

        JobQueue.DeleteStaleWorkFolders(root.Path, TimeSpan.FromDays(1));

        Assert.False(Directory.Exists(crashed));
        Assert.True(Directory.Exists(running));
        Assert.True(Directory.Exists(encoding));
        Assert.True(Directory.Exists(web)); // WebDrop.DeleteStale's
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public void A_link_named_like_a_job_is_never_followed_by_the_work_folder_sweep()
    {
        using var root = new TempDir();
        using var elsewhere = new TempDir();
        var precious = Path.Combine(elsewhere.Path, "keep.txt");
        File.WriteAllText(precious, "the user's");
        File.SetLastWriteTimeUtc(precious, DateTime.UtcNow.AddDays(-30));
        Directory.SetLastWriteTimeUtc(elsewhere.Path, DateTime.UtcNow.AddDays(-30));
        var link = Path.Combine(root.Path, "0123456789");
        try
        {
            Directory.CreateSymbolicLink(link, elsewhere.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This machine doesn't let the test make a symbolic link.");
        }

        JobQueue.DeleteStaleWorkFolders(root.Path, TimeSpan.FromDays(1));

        Assert.True(File.Exists(precious));
    }

    [Fact]
    public async Task Enqueue_runs_in_background_and_raises_finished()
    {
        using var dir = new TempDir();
        await using var queue = new JobQueue(new ConverterCatalog([new FakeConverter("magick", new ConversionEdge("jpg", "png"))]));
        var finished = new TaskCompletionSource<ConversionJob>();
        queue.JobFinished += (_, job) => finished.TrySetResult(job);

        queue.Enqueue([dir.File("a.jpg")], new Preset { TargetFormat = "png" }, "PNG");
        var done = await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(JobState.Completed, done.State);
    }

    /// <summary>An engine that asks for the same output path twice, which "overwrite" allows (the resolver returns the
    /// taken name rather than numbering it). <see cref="Twice"/> is off for the control run.</summary>
    private sealed class TwiceAllocating(string id, params ConversionEdge[] edges) : IConverter
    {
        public bool Twice { get; set; } = true;

        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var first = step.Output.Allocate(step.To);
            var second = Twice ? step.Output.Allocate(step.To) : first;
            Assert.Equal(first, second); // the policy lets both writes land on the same file
            File.WriteAllText(second!, "written twice");
            progress?.Report(1);
            return Task.FromResult<IReadOnlyList<string>>([second!]);
        }
    }

    /// <summary>
    /// A name handed out twice in one conversion is released once per output, so the second reservation has to be given
    /// back too: the next conversion that wants that name must get it, not "name (2)".
    /// </summary>
    [Fact]
    public async Task A_name_asked_for_twice_is_free_again_after_the_job()
    {
        using var dir = new TempDir();
        var source = dir.File("one.jpg");
        var converter = new TwiceAllocating("twice", new ConversionEdge("jpg", "png"));
        await using var queue = new JobQueue(new ConverterCatalog([converter]));

        var over = new Preset { TargetFormat = "png", Output = { Conflict = ConflictPolicy.Overwrite } };
        var first = await Run(queue, [source], over);
        Assert.Equal(JobState.Completed, first.State);
        var written = Path.Combine(dir.Path, "one.png");
        Assert.True(File.Exists(written));
        File.Delete(written); // the name is free on disk; only a lost reservation could still hold it

        converter.Twice = false; // a plain single allocation: it must get the free name, not "one (2).png"
        var second = await Run(queue, [source], new Preset { TargetFormat = "png" });
        Assert.Equal(JobState.Completed, second.State);
        Assert.Equal([written], second.Outputs);
        Assert.True(File.Exists(written));
    }

    /// <summary>
    /// Two files of one job can land on the same name with overwrite. Each conversion holds that name once, so both
    /// reservations have to be given back when the job ends, not just one.
    /// </summary>
    [Fact]
    public async Task Two_conversions_holding_the_same_name_release_it_between_them()
    {
        using var dir = new TempDir();
        var jpg = dir.File("photo.jpg");
        var gif = dir.File("photo.gif");
        var converter = new FakeConverter("magick", new ConversionEdge("jpg", "png"), new ConversionEdge("gif", "png"))
        {
            MaxParallelism = 1, // one after the other: this engine writes straight to the name, and two writes at once fail
        };
        await using var queue = new JobQueue(new ConverterCatalog([converter]));

        var over = new Preset { TargetFormat = "png", Output = { Conflict = ConflictPolicy.Overwrite } };
        var job = await Run(queue, [jpg, gif], over);

        Assert.Equal(JobState.Completed, job.State);
        Assert.All(job.Files, f => Assert.Equal(FileState.Done, f.State));
        var written = Path.Combine(dir.Path, "photo.png");
        Assert.All(job.Files, f => Assert.Contains(written, f.Outputs));
        File.Delete(written); // nothing on disk holds the name now

        var next = await Run(queue, [jpg], new Preset { TargetFormat = "png" });
        Assert.Equal([written], next.Outputs);
    }


    /// <summary>Holds its reservation until the test lets it go on, so another job can finish first.</summary>
    private sealed class HoldingConverter(string id, TaskCompletionSource<string> started, TaskCompletionSource gate, params ConversionEdge[] edges)
        : IConverter
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public async Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var path = step.Output.Allocate(step.To)!;
            started.SetResult(path);
            await gate.Task;
            File.WriteAllText(path, "held");
            progress?.Report(1);
            return [path];
        }
    }

    /// <summary>A converter that writes its output once but reports the path twice.</summary>
    private sealed class ReportingTwice(string id, params ConversionEdge[] edges) : IConverter
    {
        public string Id => id;
        public string DisplayName => id;
        public IReadOnlyList<ConversionEdge> Edges => edges;
        public int MaxParallelism => 0;
        public EngineStatus GetStatus() => EngineStatus.Available();

        public Task<IReadOnlyList<string>> ConvertAsync(ConversionStep step, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            var path = step.Output.Allocate(step.To)!;
            File.WriteAllText(path, "once");
            progress?.Report(1);
            return Task.FromResult<IReadOnlyList<string>>([path, path]);
        }
    }

    /// <summary>
    /// Two conversions can hold the same name under overwrite. A conversion that reports its output twice must not
    /// release the other one's holder: while the first is still running, the name stays taken.
    /// </summary>
    [Fact]
    public async Task Reporting_an_output_twice_does_not_release_another_conversions_hold_on_the_name()
    {
        using var dir = new TempDir();
        var jpg = dir.File("photo.jpg");
        var gif = dir.File("photo.gif");
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var alpha = new HoldingConverter("alpha", started, gate, new ConversionEdge("jpg", "png"));
        var beta = new ReportingTwice("beta", new ConversionEdge("gif", "png"));
        await using var queue = new JobQueue(new ConverterCatalog([alpha, beta]));

        var over = new Preset { TargetFormat = "png", Output = { Conflict = ConflictPolicy.Overwrite } };
        var holding = new ConversionJob([jpg], over, "Test");
        var holdingTask = queue.RunAsync(holding);
        Exception? failure = null;
        try
        {
            var path = await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            var second = await Run(queue, [gif], over);
            Assert.Equal(JobState.Completed, second.State);
            Assert.Equal(2, second.Outputs.Count(output => output == path));
            File.Delete(path); // nothing on disk holds the name now

            // The held conversion still owns the name: a plain conversion has to take the next one.
            var third = await Run(queue, [gif], new Preset { TargetFormat = "png" });
            Assert.Equal(JobState.Completed, third.State);
            Assert.Equal(2, third.Outputs.Count());
            Assert.All(third.Outputs, output => Assert.Equal(Path.Combine(dir.Path, "photo (2).png"), output));

            gate.SetResult();
            await holdingTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.Equal(JobState.Completed, holding.State);
            foreach (var file in Directory.GetFiles(dir.Path, "photo*.png"))
                File.Delete(file);
            var fourth = await Run(queue, [gif], new Preset { TargetFormat = "png" });
            Assert.Equal(JobState.Completed, fourth.State);
            Assert.Equal(2, fourth.Outputs.Count());
            Assert.All(fourth.Outputs, output => Assert.Equal(path, output));
        }
        catch (Exception ex)
        {
            failure = ex; // a cleanup failure below must not replace this one
            throw;
        }
        finally
        {
            gate.TrySetResult(); // the held conversion must not outlive a failed assertion
            try
            {
                await holdingTask.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            catch (Exception) when (failure is not null)
            {
                // the assertion above is the failure worth reporting
            }
        }
    }
}
