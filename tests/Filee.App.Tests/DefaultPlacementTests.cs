using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Headless.XUnit;
using Filee.App.Services;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Engines.Infrastructure;
using FakeConverter = Filee.App.Tests.PresetAvailabilityTests.FakeConverter;
using FakeTransformer = Filee.App.Tests.PresetAvailabilityTests.FakeTransformer;

namespace Filee.App.Tests;

[Collection("MainWindow")]
public class DefaultPlacementTests(ITestOutputHelper output)
{
    // Keys deliberately exclude face and order. Remove an entry when it no longer applies.
    private static readonly (string Donut, string Preset, string Reason)[] KnownGenericOnly = [];
    private static readonly Lazy<Report> SharedReport = new(CreateReport);
    private static int _reportBuilds;

    private enum Placement { Unusable, AsNamed, Generic, PlatformLimited }

    private sealed record Slot(ToolbarProfile Donut, string Face, string Id, string? Group)
    {
        public string Label => $"{Donut.Id}/{Face}: {(Group is null ? Id : $"{Group}/{Id}")}";
    }

    private sealed record InputResult(FileFormat Input, Placement Placement, string? Reason);

    private sealed record ClassifiedSlot(Slot Slot, Preset Preset, IReadOnlyList<InputResult> Inputs)
    {
        public bool Runnable => Inputs.Any(i => i.Placement != Placement.Unusable);
        public bool GenericOnly => Inputs.Any(i => i.Placement == Placement.Generic)
            && !Inputs.Any(i => i.Placement is Placement.AsNamed or Placement.PlatformLimited);
    }

    private sealed record Report(IReadOnlyList<ToolbarProfile> Donuts, IReadOnlyList<ClassifiedSlot> Slots,
        string Fingerprint, string Environment)
    {
        public string Diagnostics => $"\nGraph fingerprint: {Fingerprint}\nPartial environment signature: {Environment}";
    }

    [AvaloniaFact]
    public void Every_default_slot_runs_on_some_input_of_its_donut()
    {
        var report = ReportForTest();
        var failures = report.Slots.Where(s => !s.Runnable).Select(s =>
            $"{s.Slot.Label} runs on none of [{string.Join(", ", s.Inputs.Select(i => i.Input.Id))}]; reasons: "
            + string.Join("; ", s.Inputs.Select(i => $"{i.Input.Id}={i.Reason}")));
        Assert.True(!failures.Any(), string.Join("\n", failures) + report.Diagnostics);
    }

    [AvaloniaFact]
    public void No_default_slot_runs_only_as_a_generic_conversion()
    {
        var report = ReportForTest();
        var genericOnly = report.Slots.Where(s => !s.Slot.Donut.IsFallback && s.GenericOnly).ToList();
        var failures = new List<string>();
        foreach (var slot in genericOnly)
            if (!KnownGenericOnly.Any(k => k.Donut == slot.Slot.Donut.Id && k.Preset == slot.Preset.Id))
                failures.Add($"{slot.Slot.Label} requests {string.Join(", ", Requested(slot.Preset))}, "
                    + $"which holds for none of its runnable inputs [{string.Join(", ", slot.Inputs.Where(i => i.Placement == Placement.Generic).Select(i => i.Input.Id))}]; "
                    + "add it to KnownGenericOnly with a reason, or move it");
        foreach (var entry in KnownGenericOnly)
        {
            if (string.IsNullOrWhiteSpace(entry.Reason))
                failures.Add($"KnownGenericOnly entry ({entry.Donut}, {entry.Preset}) has an empty reason");
            if (!genericOnly.Any(s => s.Slot.Donut.Id == entry.Donut && s.Preset.Id == entry.Preset))
                failures.Add($"KnownGenericOnly entry ({entry.Donut}, {entry.Preset}) no longer applies; remove it");
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures) + report.Diagnostics);
    }

    [AvaloniaFact]
    public void No_default_slot_requests_two_special_jobs()
    {
        var report = ReportForTest();
        var failures = report.Slots.Where(s => Requested(s.Preset).Count > 1)
            .Select(s => $"{s.Slot.Label} requests {string.Join(", ", Requested(s.Preset))}");
        Assert.True(!failures.Any(), string.Join("\n", failures) + report.Diagnostics);
    }

    [AvaloniaFact]
    public void Every_default_slot_is_a_known_preset()
    {
        TestServices.EnsureInitialized("en");
        var presets = BuiltInData.CreatePresets().ToDictionary(p => p.Id);
        var failures = BuiltInData.CreateProfiles().SelectMany(p => Slots(p, presets))
            .Where(s => !presets.ContainsKey(s.Id)).Select(s => $"{s.Label} is not a known preset");
        Assert.True(!failures.Any(), string.Join("\n", failures));
    }

    [AvaloniaFact]
    public void Placement_report()
    {
        var report = ReportForTest();
        output.WriteLine(report.Diagnostics);
        output.WriteLine($"Shared report builds: {_reportBuilds}");
        var reported = new List<string>();
        foreach (var donut in report.Donuts)
        {
            var slots = report.Slots.Where(s => s.Slot.Donut.Id == donut.Id).ToList();
            output.WriteLine($"{donut.Id}: " + string.Join(", ", Enum.GetValues<Placement>()
                .Select(kind => $"{kind}={slots.Sum(s => s.Inputs.Count(i => i.Placement == kind))}")));
            reported.Add(donut.Id);
            foreach (var slot in slots.Where(s => s.GenericOnly))
                output.WriteLine($"  Generic-only: {slot.Slot.Label}; requests {string.Join(", ", Requested(slot.Preset))}");
            foreach (var slot in slots.Where(s => !s.GenericOnly && s.Inputs.Any(i => i.Placement == Placement.Generic)))
                output.WriteLine($"  Partly generic: {slot.Slot.Label}; inputs "
                    + string.Join(", ", slot.Inputs.Where(i => i.Placement == Placement.Generic).Select(i => i.Input.Id)));
            foreach (var slot in slots.Where(s => s.Preset.Pdf.CombinePages))
                foreach (var input in slot.Inputs)
                    output.WriteLine($"  Long image: {slot.Slot.Label}; input={input.Input.Id}; {input.Placement}");
            foreach (var slot in slots.Where(s => s.Inputs.Any(i => i.Placement == Placement.PlatformLimited)))
                output.WriteLine($"  Platform-limited: {slot.Slot.Label}; inputs "
                    + string.Join(", ", slot.Inputs.Where(i => i.Placement == Placement.PlatformLimited).Select(i => i.Input.Id)));
            foreach (var group in slots.Where(s => s.Slot.Group is not null).GroupBy(s => (s.Slot.Face, s.Slot.Group)))
                output.WriteLine($"  Group {donut.Id}/{group.Key.Face}: {group.Key.Group}; runnable inputs ["
                    + string.Join(", ", group.SelectMany(s => s.Inputs).Where(i => i.Placement != Placement.Unusable)
                        .Select(i => i.Input.Id).Distinct()) + "]");
        }
        Assert.Equal(report.Donuts.Select(d => d.Id).Order(), reported.Order());
    }

    [AvaloniaFact]
    public void Classify_reads_the_special_conditions()
    {
        TestServices.EnsureInitialized("en");
        var presets = BuiltInData.CreatePresets().ToDictionary(p => p.Id);
        var catalog = AppHost.Get<ConverterCatalog>();
        var loc = AppHost.Get<ILocalizer>();
        var availability = Availability(catalog, loc);
        var planner = catalog.CreatePlanner(catalog.All.Select(c => c.Id).ToArray());
        var packageReason = loc.Format("engine.reason.needs_package", AllEnginesPackage(catalog, loc).Name);
        Placement Class(string preset, string input) =>
            Classify(presets[preset], FormatRegistry.Get(input), availability, planner, loc, packageReason).Placement;

        Assert.Equal(Placement.AsNamed, Class("extract-frames-png", "mp4"));
        Assert.Equal(Placement.Generic, Class("extract-frames-png", "png"));
        Assert.Equal(Placement.AsNamed, Class("extract-motion", "jpg"));
        Assert.Equal(Placement.Generic, Class("extract-motion", "png"));
        Assert.Contains(nameof(PdfOptions.CombinePages), Requested(presets["pdf-long-image"]));
        foreach (var input in new[] { "pdf", "docx", "pptx", "hwp", "hwpx" })
            Assert.Equal(Placement.AsNamed, Class("pdf-long-image", input));
        Assert.Equal(Placement.Generic, Class("pdf-long-image", "png"));
        Assert.Equal(Placement.Generic, Class("pdf-long-image", "pub"));
        Assert.Empty(Requested(presets["to-png"]));
        Assert.Equal(Placement.AsNamed, Class("to-png", "png"));
    }

    [AvaloniaFact]
    public void Long_image_follows_the_selected_route()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = new Preset { TargetFormat = "png", Pdf = new() { CombinePages = true } };
        var office = new FakeConverter("office", [new ConversionEdge("docx", "pdf", Cost: 10)]);
        var pdfium = new FakeConverter("pdfium", [
            new ConversionEdge("pdf", "png", Cost: 10), new("pdf", "tiff", Cost: 10),
        ]);
        var paged = new ConverterCatalog([office, pdfium]);
        Placement Class(ConverterCatalog catalog, Preset value, string input)
        {
            var planner = catalog.CreatePlanner(catalog.All.Select(c => c.Id).ToArray());
            var packageReason = loc.Format("engine.reason.needs_package", AllEnginesPackage(catalog, loc).Name);
            return Classify(value, FormatRegistry.Get(input), Availability(catalog, loc), planner, loc, packageReason).Placement;
        }

        Assert.Equal(Placement.AsNamed, Class(paged, preset, "docx"));
        var direct = new ConverterCatalog([
            office, pdfium, new FakeConverter("direct", [new ConversionEdge("docx", "png", Cost: 1)]),
        ]);
        var directPlanner = direct.CreatePlanner(direct.All.Select(c => c.Id).ToArray());
        var route = Assert.IsType<Route>(directPlanner.Plan("docx", "png"));
        var step = Assert.Single(route.Steps);
        Assert.Equal("direct", step.Converter.Id);
        Assert.Equal("docx", step.From);
        Assert.Equal("png", step.To);
        Assert.Equal(Placement.Generic, Class(direct, preset, "docx"));
        var multipage = new Preset { TargetFormat = "tiff", Pdf = new() { CombinePages = true } };
        Assert.Equal(Placement.Generic, Class(paged, multipage, "pdf"));
        preset.Pdf.CombinePages = false;
        Assert.Empty(Requested(preset));
        Assert.False(CombinesPagesOf(preset, FormatRegistry.Get("docx"), directPlanner));
    }

    [AvaloniaTheory]
    [InlineData("srt", "iso")]
    [InlineData("txt", "iso")]
    [InlineData("srt", "ifo")]
    [InlineData("txt", "ifo")]
    public void A_caption_preset_stays_greyed_for_a_dvd_image(string target, string disc)
    {
        // iso → srt (and a DVD folder's ifo → srt) reads the disc's own subtitles with OCR; a caption preset asks for the
        // speech.
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var availability = Availability(new ConverterCatalog([new FakeConverter("tesseract", (disc, "srt"), (disc, "txt"))]), loc);

        Assert.Equal(loc["error.unsupported_source"],
            availability.Check(new Preset { TargetFormat = target, Media = { Caption = true } }, [FormatRegistry.Get(disc)]));
        Assert.Null(availability.Check(new Preset { TargetFormat = target }, [FormatRegistry.Get(disc)]));
    }

    [AvaloniaFact]
    public void Same_format_as_the_audio_takes_videos_only()
    {
        // #1490: the sound's format is read from each file; FFmpeg's video → MKA says whether it can be copied out.
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var preset = new Preset { TargetFormat = BuiltInData.SameAsAudio };
        var catalog = new ConverterCatalog([new FakeConverter("ffmpeg", ("mp4", "mka"), ("mp3", "mka"))]);
        var availability = Availability(catalog, loc);

        Assert.Null(availability.Check(preset, [FormatRegistry.Get("mp4")]));
        Assert.Null(availability.Check(preset, [FormatRegistry.Get("mp4"), FormatRegistry.Get("png")]));
        Assert.Equal(loc["error.unsupported_source"], availability.Check(preset, [FormatRegistry.Get("mp3")]));
        Assert.Equal(loc["error.unsupported_source"], availability.Check(preset, [FormatRegistry.Get("png")]));

        Assert.Equal(loc["presets.same_as_audio"], Filee.App.ViewModels.FormatLabels.NameOf(loc, BuiltInData.SameAsAudio));
        var tip = Filee.App.ViewModels.PresetFormatTip.Build(preset, availability, catalog.CreatePlanner(catalog.All.Select(c => c.Id).ToArray()), loc);
        Assert.Equal(loc["presets.same_as_audio"], tip.MakesName);
        Assert.Contains(new Filee.App.ViewModels.PresetEditorViewModel(preset, loc).Targets, t => t.Value == BuiltInData.SameAsAudio);
    }

    [AvaloniaFact]
    public void Availability_seam_ignores_installation()
    {
        TestServices.EnsureInitialized("en");
        var loc = AppHost.Get<ILocalizer>();
        var png = FormatRegistry.Get("png");
        var jpg = new Preset { TargetFormat = "jpg" };
        var disconnected = new ConverterCatalog([new FakeConverter("only", ("png", "jpg")) { Available = false }]);
        var availability = Availability(disconnected, loc);
        var palette = availability.ForPalette([png]);
        Assert.Multiple(
            () => Assert.Null(availability.Check(jpg, [png])),
            () => Assert.Contains(png, availability.UsableFormats(jpg, [png])),
            () => Assert.Equal(PresetUse.Usable, palette.Judge(jpg).Use));

        var rotationCatalog = new ConverterCatalog([
            new FakeConverter("plain", [new ConversionEdge("png", "jpg", Cost: 10)]),
            new FakeTransformer("turner", [new ConversionEdge("png", "jpg", Cost: 1)]) { Available = false },
        ]);
        var rotate = new Preset { TargetFormat = "jpg", Image = new() { Rotation = ImageRotation.Right90 } };
        Assert.Equal(loc["error.cannot_turn"], new PresetAvailability(rotationCatalog, loc, []).Check(rotate, [png]));
        Assert.Null(Availability(rotationCatalog, loc).Check(rotate, [png]));

        // A JSON on "JSON" beside a YAML slice: nothing is missing (#2257). With another format among them, it's still no route.
        var data = new ConverterCatalog([new FakeConverter("data", ("yaml", "json"))]);
        var (json, csv) = (FormatRegistry.Get("json"), FormatRegistry.Get("csv"));
        var toJson = new Preset { TargetFormat = "json" };
        Assert.Equal("Already JSON", Availability(data, loc).Check(toJson, [json]));
        Assert.Equal("Already JSON", Availability(data, loc).Check(toJson, [json, json]));
        Assert.Equal(loc["error.no_route"], Availability(data, loc).Check(toJson, [csv]));
        Assert.Equal(loc["error.no_route"], Availability(data, loc).Check(toJson, [json, csv]));
        // A preset that keeps the format does something else with the file, so there is an engine missing for that.
        var keepsFormat = new Preset { TargetFormat = BuiltInData.SameAsSource, Image = new() { Resize = ResizeMode.Percent } };
        Assert.Equal(loc["error.no_route"], Availability(data, loc).Check(keepsFormat, [png]));

        foreach (var shortcutInstalled in new[] { false, true })
        {
            var catalog = new ConverterCatalog([
                new FakeConverter("libreoffice", [
                    new ConversionEdge("png", "docx"), new("docx", "pdf"), new("pdf", "jpg"),
                ]) { Available = false },
                new FakeConverter("shortcut", [
                    new ConversionEdge("png", "html", Cost: 1), new("html", "md", Cost: 1), new("md", "pdf", Cost: 1),
                ]) { Available = shortcutInstalled },
            ]);
            // The cheap way to PDF takes every step allowed; the one through DOCX leaves room for the JPG (#2283).
            Assert.Null(Availability(catalog, loc).Check(jpg, [png]));
            if (!shortcutInstalled)
            {
                var partialPackage = new EnginePackageState(new EnginePackage("test-all", [], 0, ["libreoffice"]), loc)
                { Status = EnginePackageStatus.NotInstalled };
                var partial = new PresetAvailability(catalog, loc, [partialPackage],
                    () => catalog.CreatePlanner(["shortcut"]));
                Assert.Equal(loc.Format("engine.reason.needs_package", partialPackage.Name), partial.Check(jpg, [png]));
            }
        }
    }

    [AvaloniaFact]
    public void Graph_fingerprint_is_stable_during_the_run()
    {
        TestServices.EnsureInitialized("en");
        var catalog = AppHost.Get<ConverterCatalog>();
        ToolbarProfile[] probe = [new() { Id = "probe", Extensions = ["png"], PresetIds = ["to-png"] }];
        var report = ClassifyAll(probe);
        Assert.Equal(GraphFingerprint(catalog), report.Fingerprint);
        output.WriteLine(report.Diagnostics);
        var originalPriority = catalog.Priority;
        try
        {
            Assert.Throws<Xunit.Sdk.TrueException>(() => ClassifyAll(probe,
                c => c.Priority = [.. originalPriority, c.All[0].Id]));
        }
        finally
        {
            catalog.Priority = originalPriority;
        }
    }

    [AvaloniaFact]
    public void Placement_report_is_computed_once()
    {
        var first = ReportForTest();
        var second = ReportForTest();
        Assert.Same(first, second);
        Assert.Equal(1, _reportBuilds);
    }

    // The Folders donut has no extensions: what it gets is a folder.
    private static IReadOnlyList<FileFormat> InputsOf(ToolbarProfile donut) =>
        donut.Id == "folders" ? [FormatRegistry.FindById(FormatRegistry.Folder)!]
        : donut.IsFallback && donut.Extensions.Count == 0
            ? FormatRegistry.Known.Where(f => f.Extensions.Count > 0).ToList()
            : donut.Extensions.Select(FormatRegistry.FindByExtension).OfType<FileFormat>().DistinctBy(f => f.Id).ToList();

    private static IEnumerable<Slot> Slots(ToolbarProfile donut, IReadOnlyDictionary<string, Preset> presets)
    {
        foreach (var (face, ids) in new[] { ("front", donut.PresetIds), ("back", donut.BackPresetIds ?? []) })
            foreach (var id in ids)
            {
                if (presets.TryGetValue(id, out var preset) && preset.IsGroup)
                {
                    foreach (var child in preset.SubPresetIds)
                        yield return new Slot(donut, face, child, id);
                }
                else
                    yield return new Slot(donut, face, id, null);
            }
    }

    private static IReadOnlyList<string> Requested(Preset preset)
    {
        var jobs = new List<string>();
        if (preset.Media.SaveEveryFrame && MediaOptions.FrameTargets.Contains(preset.TargetFormat))
            jobs.Add(nameof(Preset.SavesFramesOf));
        if (preset.Media.ExtractMotionPhoto && MediaOptions.MotionPhotoTargets.Contains(preset.TargetFormat))
            jobs.Add(nameof(Preset.ExtractsMotionOf));
        if (MediaOptions.LivePhotoTargets(preset.Media.LivePhoto).Contains(preset.TargetFormat))
            jobs.Add(nameof(Preset.MakesLivePhotoOf));
        if (preset.Media.Caption && preset.TargetFormat == "srt")
            jobs.Add(nameof(Preset.CaptionsVideo));
        if (preset.Pdf.Ocr && PdfOptions.OcrTargets.Contains(preset.TargetFormat))
            jobs.Add(nameof(Preset.RecognizesTextOf));
        if (preset.JoinsIntoOneMedia)
            jobs.Add(nameof(Preset.JoinsIntoOneMedia));
        if (preset.EncodesFrameSequence)
            jobs.Add(nameof(Preset.EncodesFrameSequence));
        if (preset.CombinesPictureAndAudio)
            jobs.Add(nameof(Preset.CombinesPictureAndAudio));
        if (preset.AddsSubtitlesToVideo)
            jobs.Add(nameof(Preset.AddsSubtitlesToVideo));
        if (preset.JoinsImages)
            jobs.Add(nameof(Preset.JoinsImages));
        if (preset.Pdf.CombinePages)
            jobs.Add(nameof(PdfOptions.CombinePages));
        return jobs;
    }

    private static bool CombinesPagesOf(Preset preset, FileFormat input, RoutePlanner planner)
    {
        if (!preset.Pdf.CombinePages)
            return false;
        var target = preset.TargetFormat == BuiltInData.SameAsSource ? input.Id : preset.TargetFormat;
        var route = planner.Plan(input.Id, target, preset.SavesFramesOf(input.Id),
            motionPhoto: preset.ExtractsMotionOf(input.Id), livePhoto: preset.MakesLivePhotoOf(input.Id),
            ocr: preset.RecognizesTextOf(input.Id), translate: preset.TranslatesDocument(input.Id));
        return route?.Steps.Any(step => step.Converter.Id == "pdfium" && step.From == "pdf"
            && step.To is not ("tiff" or "gif" or "apng" or "mng")) == true;
    }

    private static InputResult Classify(Preset preset, FileFormat input, PresetAvailability availability,
        RoutePlanner planner, ILocalizer loc, string packageReason)
    {
        IReadOnlyList<FileFormat> checkFormats = preset.CombinesPictureAndAudio && (PictureAudioVideo.IsPicture(input) || PictureAudioVideo.IsAudio(input))
            ? [input, FormatRegistry.Get(PictureAudioVideo.IsPicture(input) ? "mp3" : "png")]
            : preset.AddsSubtitlesToVideo && (VideoSubtitles.IsVideo(input) || VideoSubtitles.IsSubtitle(input))
                ? [input, FormatRegistry.Get(VideoSubtitles.IsVideo(input) ? "srt" : "mp4")]
                : [input];
        var reason = availability.Check(preset, checkFormats);
        if (reason == loc["engine.reason.unsupported_platform"])
            return new(input, Placement.PlatformLimited, reason);
        if (reason is not null && reason != packageReason)
            return new(input, Placement.Unusable, reason);
        var asNamed = preset.IsTool || Requested(preset).All(job => job switch
        {
            nameof(Preset.SavesFramesOf) => preset.SavesFramesOf(input.Id),
            nameof(Preset.ExtractsMotionOf) => preset.ExtractsMotionOf(input.Id),
            nameof(Preset.MakesLivePhotoOf) => preset.MakesLivePhotoOf(input.Id),
            nameof(Preset.CaptionsVideo) => preset.CaptionsVideo(input.Id),
            nameof(Preset.RecognizesTextOf) => preset.RecognizesTextOf(input.Id),
            // Availability already checks the source categories for the joins, frame sequences and picture + audio.
            nameof(Preset.JoinsIntoOneMedia) => preset.JoinsIntoOneMedia,
            nameof(Preset.EncodesFrameSequence) => preset.EncodesFrameSequence,
            nameof(Preset.CombinesPictureAndAudio) => preset.CombinesPictureAndAudio,
            nameof(Preset.AddsSubtitlesToVideo) => preset.AddsSubtitlesToVideo,
            nameof(Preset.JoinsImages) => preset.JoinsImages,
            nameof(PdfOptions.CombinePages) => CombinesPagesOf(preset, input, planner),
            _ => throw new InvalidOperationException(job),
        });
        return new(input, asNamed ? Placement.AsNamed : Placement.Generic, reason);
    }

    private static EnginePackageState AllEnginesPackage(ConverterCatalog catalog, ILocalizer loc) =>
        new(new EnginePackage("test-all", [], 0, catalog.All.Select(c => c.Id).ToArray()), loc)
        { Status = EnginePackageStatus.NotInstalled };

    private static PresetAvailability Availability(ConverterCatalog catalog, ILocalizer loc) =>
        new(catalog, loc, [AllEnginesPackage(catalog, loc)],
            () => catalog.CreatePlanner(catalog.All.Select(c => c.Id).ToArray()));

    private static Report ReportForTest()
    {
        TestServices.EnsureInitialized("en");
        return SharedReport.Value;
    }

    private static Report CreateReport()
    {
        _reportBuilds++;
        return ClassifyAll();
    }

    private static Report ClassifyAll(IReadOnlyList<ToolbarProfile>? donuts = null,
        Action<ConverterCatalog>? afterSnapshot = null)
    {
        TestServices.EnsureInitialized("en");
        var catalog = AppHost.Get<ConverterCatalog>();
        var loc = AppHost.Get<ILocalizer>();
        // GetStatus can rebuild edges (notably LibreOffice). Warm the catalog before taking the snapshot.
        foreach (var converter in catalog.All)
            _ = catalog.StatusOf(converter);
        var availability = Availability(catalog, loc);
        var packageReason = loc.Format("engine.reason.needs_package", AllEnginesPackage(catalog, loc).Name);
        var presets = BuiltInData.CreatePresets().ToDictionary(p => p.Id);
        donuts ??= BuiltInData.CreateProfiles();
        var environment = EnvironmentSignature(catalog);
        var before = GraphFingerprint(catalog);
        afterSnapshot?.Invoke(catalog);
        var planner = catalog.CreatePlanner(catalog.All.Select(c => c.Id).ToArray());
        var classified = new List<ClassifiedSlot>();
        foreach (var donut in donuts)
            foreach (var slot in Slots(donut, presets))
            {
                Assert.True(presets.ContainsKey(slot.Id),
                    $"{slot.Label} is not a known preset\nGraph fingerprint: {before}\n{environment}");
                var preset = presets[slot.Id];
                classified.Add(new(slot, preset, InputsOf(donut)
                    .Select(input => Classify(preset, input, availability, planner, loc, packageReason)).ToList()));
            }
        var after = GraphFingerprint(catalog);
        Assert.True(before == after, $"Graph changed during ClassifyAll: {before} -> {after}\n{environment}");
        return new(donuts, classified, before, environment);
    }

    private static string GraphFingerprint(ConverterCatalog catalog)
    {
        var edges = catalog.All.SelectMany(c => c.Edges.Select(e =>
            string.Join("|", c.Id, e.From, e.To, e.Cost.ToString(CultureInfo.InvariantCulture),
                e.FrameSequence, e.MotionPhoto, e.LivePhoto, e.Ocr, e.Caption,
                e.ImageSourcesOnly, e.NotForImageSources, e.Unshaped, e.DirectOnly))).Order(StringComparer.Ordinal);
        var graph = string.Join("\n", edges) + "\nPriority=" + string.Join("|", catalog.Priority);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(graph)));
    }

    private static string EnvironmentSignature(ConverterCatalog catalog)
    {
        string Ci(string key) => Environment.GetEnvironmentVariable(key) ?? "local";
        var libreOffice = catalog.All.Single(c => c.Id == "libreoffice");
        return $"OS={RuntimeInformation.OSDescription}; RID={RuntimeInformation.RuntimeIdentifier}; "
            + $"GITHUB_WORKFLOW={Ci("GITHUB_WORKFLOW")}; GITHUB_JOB={Ci("GITHUB_JOB")}; "
            + $"RUNNER_OS={Ci("RUNNER_OS")}; RUNNER_ARCH={Ci("RUNNER_ARCH")}; "
            + $"Pandoc={catalog.StatusOf(catalog.All.Single(c => c.Id == "pandoc")).IsAvailable}; "
            + $"LibreOffice={catalog.StatusOf(libreOffice).IsAvailable}; "
            + $"H2Orestart={libreOffice.Edges.Any(e => e.From == "hwp")}; "
            + $"LibreOfficeForSlides={EngineEnvironment.LibreOfficeForSlides}; "
            + $"LibreOfficeForHwp={EngineEnvironment.LibreOfficeForHwp}; "
            + $"LibreOfficeForDocuments={EngineEnvironment.LibreOfficeForDocuments}; "
            + $"LibreOfficeForSheets={EngineEnvironment.LibreOfficeForSheets}";
    }
}
