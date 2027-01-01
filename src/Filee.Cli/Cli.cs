// The "filee" commands: convert, watch, formats, presets ('presets check' for the preset gallery), engines, agent. Writes
// results for people (one line per file) or, with --json, one JSON document for other programs; while it runs,
// convert --json writes events to stderr and watch --json to stdout, one JSON object per line. Exit codes: 0 nothing
// failed (skipped files included), 1 some failed or were cancelled, 2 wrong arguments or a missing input, 3 nothing to
// convert.

using System.Text.Json;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Watching;
using Filee.Engines.Infrastructure;

namespace Filee.Cli;

internal static class Cli
{
    public const int Success = 0;
    public const int SomeFailed = 1;
    public const int UsageError = 2;
    public const int NothingToDo = 3;

    /// <param name="createHost">Engines and settings (tests pass a host with a temporary settings folder).</param>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, TextWriter output, TextWriter errors,
        CancellationToken cancellationToken, Func<CliHost>? createHost = null)
    {
        var options = CliOptions.Parse(args);
        if (options.Error is not null)
        {
            if (!options.Json && !CliOptions.Commands.Contains(options.Command))
                options.Json = args.Skip(1).TakeWhile(a => a != "--").Any(a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase));
            if (options.Json)
                return Fail(options, output, errors, ErrorKeys.Usage, options.Error);
            errors.WriteLine($"filee: {options.Error}");
            errors.WriteLine("Run 'filee help' for usage.");
            return UsageError;
        }
        switch (options.Command)
        {
            case "help":
                output.Write(Help.Text(options.Inputs.FirstOrDefault()));
                return Success;
            case "version":
                output.WriteLine($"filee {Help.Version}");
                return Success;
            case "agent":
                return PrintAgentGuide(options, output);
            // Checks files only: no settings, no engines.
            case "presets" when options.Inputs.Count > 0:
                return PresetsCheckCommand.Run(options, output, errors);
        }

        await using var host = (createHost ?? (() => CliHost.Create()))();
        return options.Command switch
        {
            "convert" => await ConvertAsync(options, host, output, errors, cancellationToken),
            "watch" => await WatchAsync(options, host, output, errors, cancellationToken),
            "formats" => ListFormats(options, host, output, errors),
            "engines" => await EnginesCommand.RunAsync(options, host, output, errors, cancellationToken),
            _ => ListPresets(options, host, output),
        };
    }

    /// <summary>Prints the built-in agent guide from skills/filee/SKILL.md, without settings or engines.</summary>
    private static int PrintAgentGuide(CliOptions options, TextWriter output)
    {
        if (options.Quiet)
            return Success;
        using var stream = typeof(Cli).Assembly.GetManifestResourceStream("Filee.Cli.agent.md")
            ?? throw new InvalidOperationException("The agent guide is missing from the CLI assembly.");
        using var reader = new StreamReader(stream);
        var guide = reader.ReadToEnd().Replace("\r\n", "\n");
        if (!options.Json)
        {
            output.Write(guide);
            return Success;
        }
        using var jsonStream = new MemoryStream();
        using (var json = new Utf8JsonWriter(jsonStream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("skill", guide);
            json.WriteEndObject();
        }
        output.WriteLine(System.Text.Encoding.UTF8.GetString(jsonStream.ToArray()));
        return Success;
    }

    private static async Task<int> ConvertAsync(CliOptions options, CliHost host, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        if (ResolvePreset(options, host, output, errors, forWatch: false) is not { } preset)
            return UsageError;
        if (options.Output is not null)
            UseFolder(preset, options.Output);
        if (preset.IsRunProgram && (options.KeepDates || options.Zip))
            errors.WriteLine("filee: --keep-dates and --zip do not apply to a Run a program preset.");

        var missing = new List<string>();
        var files = ExpandInputs(options.Inputs, options.Recursive, missing,
            foldersAsInputs: BuiltInData.AcceptsFolders(preset) || preset.PacksIntoOneArchive);
        if (missing.Count > 0)
        {
            if (options.Json)
                return Fail(options, output, errors, ErrorKeys.NotFound, $"not found: {missing[0]}", paths: missing);
            foreach (var path in missing)
                errors.WriteLine($"filee: not found: {path}");
            return UsageError;
        }
        // A Run a program preset sees only the formats it accepts (issue #966 review).
        if (preset.IsRunProgram)
            files = ProgramTool.SelectSources(preset, files);
        if (files.Count == 0)
            return Fail(options, output, errors, ErrorKeys.NoFiles,
                preset.IsRunProgram ? "no files match this program preset's accepted formats." : "no files to convert.",
                NothingToDo);
        // Without it files stay as given, and a folder or wildcard as the file system lists it.
        IReadOnlyList<string> ordered = options.Sort is { } sort
            ? FileSorter.Sort(files.Select(FileStamp.Read).ToList(), file => file, sort, foldersTogether: true).Select(file => file.FilePath).ToList()
            : files;
        // A DVD in the drive (#1606) is named after the disc and, the disc being read-only, saved in the current folder.
        preset = DvdVideoFolders.ForDiscs(preset, ordered, Directory.GetCurrentDirectory());

        ArchivePassword? password = null;
        if (options.ArchivePassword is { } typed)
        {
            // "-" keeps it out of the command line, where other programs (and the shell's history) could read it.
            typed = typed == "-" ? Console.In.ReadLine() ?? "" : typed;
            if (typed.Length == 0)
                return Fail(options, output, errors, ErrorKeys.Usage, "--password -: no password on the input.");
            password = new ArchivePassword(typed);
        }

        var events = options.Json && !options.Quiet ? new JobEvents(errors, host.Texts, host.Catalog, progress: true) : null;
        var job = await RunJobAsync(ordered, preset, host, options.Json || options.Quiet ? null : output, events, cancellationToken, password);
        var done = job.Files.Count(f => f.State == FileState.Done);
        var failed = job.Files.Count(f => f.State is FileState.Failed or FileState.Cancelled);
        if (options.Json)
            WriteJson(job, host.Texts, host.Catalog, output);
        else if (!options.Quiet)
            output.WriteLine(failed == 0
                ? $"Converted {done} of {job.Files.Count} file(s)."
                : $"Converted {done} of {job.Files.Count} file(s), {failed} failed.");
        return failed == 0 ? Success : SomeFailed;
    }

    private static async Task<int> WatchAsync(CliOptions options, CliHost host, TextWriter output, TextWriter errors, CancellationToken cancellationToken)
    {
        if (ResolvePreset(options, host, output, errors, forWatch: true) is not { } preset)
            return UsageError;
        var rule = new WatchRule
        {
            // Unlike saved app rules, a CLI rule is recreated on every launch. Keep its generated-result state
            // stable so an inbox writing into itself does not reprocess its outputs after restarting the command.
            Id = "cli",
            Folder = Path.GetFullPath(options.Inputs[0]),
            IncludeSubfolders = options.Recursive,
            OutputFolder = options.Output is null ? "" : Path.GetFullPath(options.Output),
            Originals = options.MoveOriginals ? AfterConversion.MoveToOriginals : AfterConversion.Keep,
        };
        UseFolder(preset, rule.ResolvedOutputFolder);
        preset.Output.KeepFoldersFrom = rule.Folder; // as the app's watch folders: subfolders stay subfolders

        var settle = options.SettleTime;
        var events = options.Json && !options.Quiet ? new JobEvents(output, host.Texts, host.Catalog, progress: false) : null;
        await using var watcher = new FolderWatcher(rule,
            async (files, token) => await RunJobAsync(files, preset, host, options.Quiet || options.Json ? null : output, events, token),
            settleTime: settle);
        if (!watcher.Start())
            return Fail(options, output, errors, ErrorKeys.WatchFailed, watcher.Error ?? "");
        if (events is not null)
            events.Started(rule.Folder, host.Texts.DisplayName(preset), TargetName(preset.TargetFormat), rule.ResolvedOutputFolder);
        else if (!options.Quiet)
            output.WriteLine($"Watching {rule.Folder} → {host.Texts.DisplayName(preset)}, saving to {rule.ResolvedOutputFolder}. Press Ctrl+C to stop.");
        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
        if (events is not null)
        {
            await watcher.DisposeAsync(); // a running batch ends first, so its "file" events come before "stopped"
            events.Stopped();
        }
        return Success;
    }

    /// <summary>
    /// Runs one job and prints each file's result as soon as it is final: a line to <paramref name="output"/>, a "file"
    /// event to <paramref name="events"/> (each when given), with "progress" events while files run.
    /// </summary>
    private static async Task<ConversionJob> RunJobAsync(IReadOnlyList<string> files, Preset preset, CliHost host, TextWriter? output,
        JobEvents? events, CancellationToken cancellationToken, ArchivePassword? archivePassword = null)
    {
        var job = new ConversionJob(files, preset, host.Texts.DisplayName(preset),
            folderSources: files.Where(Directory.Exists).ToHashSet(FileSystemPaths.Comparer));
        job.ArchivePassword = archivePassword;
        var printed = new HashSet<FileResult>();
        void Print(object? sender, ConversionJob updated)
        {
            if ((output is null && events is null) || updated != job)
                return;
            lock (printed)
            {
                // While the job runs, a file done with no output yet is only a step on the way (a page of a multi-page TIFF,
                // a picture made PNG to be joined): it is printed at the end, with what it became and its notice. The queue
                // always raises the event as itself; only the last call below, after the job, has no sender.
                foreach (var file in job.Files.Where(f => f.State is not (FileState.Pending or FileState.Running)
                             && (sender is null || f.State != FileState.Done || f.Outputs.Count > 0) && printed.Add(f)))
                {
                    output?.WriteLine(Describe(file, host.Texts));
                    events?.File(file);
                }
                if (sender is not null)
                    events?.Progress(job);
            }
        }

        host.Queue.JobUpdated += Print;
        try
        {
            using var _ = cancellationToken.Register(job.Cancel);
            await host.Queue.RunAsync(job);
        }
        finally
        {
            host.Queue.JobUpdated -= Print;
        }
        Print(null, job);
        return job;
    }

    private static string Describe(FileResult file, ILocalizer texts)
    {
        var source = Shorten(file.SourcePath);
        return file.State switch
        {
            FileState.Done => $"ok    {source} -> {string.Join(", ", file.Outputs.Select(Shorten))}"
                + (file.HasNotice ? $" ({Notice(file, texts)})" : "")
                + (file.MissingFonts.Count == 0 ? "" : $" (missing fonts: {string.Join(", ", file.MissingFonts)})"),
            FileState.Skipped => $"skip  {source} (the output file already exists)",
            FileState.Cancelled => $"stop  {source} (cancelled)",
            _ => $"fail  {source}: {Error(file, texts)}",
        };
    }

    private static string Error(FileResult file, ILocalizer texts)
    {
        if (file.ErrorKey is null)
            return string.IsNullOrWhiteSpace(file.ErrorDetail) ? "conversion failed" : $"conversion failed ({file.ErrorDetail})";
        var message = texts[file.ErrorKey];
        if (string.IsNullOrWhiteSpace(file.ErrorDetail))
            return message;
        return message.Contains("{0}", StringComparison.Ordinal)
            ? texts.Format(file.ErrorKey, file.ErrorDetail)
            : $"{message} ({file.ErrorDetail})";
    }

    private static string Notice(FileResult file, ILocalizer texts) => texts.Notice(file);

    /// <summary>Relative to the current folder when the file is inside it, else the full path.</summary>
    private static string Shorten(string path)
    {
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, path);
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? path : relative;
    }

    private static void WriteJson(ConversionJob job, ILocalizer texts, ConverterCatalog catalog, TextWriter output)
    {
        var optional = new OptionalEngineRoutes(catalog);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("preset", job.PresetDisplayName);
            json.WriteString("target", TargetName(job.Preset.TargetFormat));
            json.WriteNumber("converted", job.Files.Count(f => f.State == FileState.Done));
            json.WriteNumber("skipped", job.Files.Count(f => f.State == FileState.Skipped));
            json.WriteNumber("failed", job.Files.Count(f => f.State is FileState.Failed or FileState.Cancelled));
            json.WriteStartArray("files");
            foreach (var file in job.Files)
            {
                json.WriteStartObject();
                WriteFileFields(json, file, texts, optional);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        output.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    /// <summary>A file's fields in the final document of 'convert --json', also those of its "file" event.</summary>
    private static void WriteFileFields(Utf8JsonWriter json, FileResult file, ILocalizer texts, OptionalEngineRoutes optional)
    {
        json.WriteString("source", file.SourcePath);
        json.WriteString("state", file.State.ToString().ToLowerInvariant());
        json.WriteStartArray("outputs");
        foreach (var path in file.Outputs)
            json.WriteStringValue(path);
        json.WriteEndArray();
        if (file.State is FileState.Failed or FileState.Cancelled)
            json.WriteString("error", Error(file, texts));
        else if (file.HasNotice)
            json.WriteString("notice", Notice(file, texts));
        if (file.MissingFonts.Count > 0)
        {
            json.WriteStartArray("missingFonts");
            foreach (var font in file.MissingFonts)
                json.WriteStringValue(font);
            json.WriteEndArray();
        }
        if (file.State is FileState.Failed or FileState.Cancelled && file.ErrorKey is not null)
            json.WriteString("errorKey", file.ErrorKey);
        if (file.State == FileState.Failed && file.ErrorKey == "error.no_route"
            && file.FailedRoute is { } request && optional.MissingPackages(request) is { Count: > 0 } packages)
            WriteStrings(json, "needsEngines", packages);
    }

    /// <summary>"--to same-audio": a video's sound as it is, in the format of its codec (#1490).</summary>
    internal const string SameAudioName = "same-audio";

    /// <summary>A preset's target as the CLI names it.</summary>
    private static string TargetName(string target) => target == BuiltInData.SameAsAudio ? SameAudioName : target;

    /// <summary>The preset from --to or --preset, with --quality and --overwrite/--skip applied (a copy).</summary>
    private static Preset? ResolvePreset(CliOptions options, CliHost host, TextWriter output, TextWriter errors, bool forWatch)
    {
        Preset? Refuse(string key, string message)
        {
            Fail(options, output, errors, key, message);
            return null;
        }

        Preset preset;
        if (string.Equals(options.To, SameAudioName, StringComparison.OrdinalIgnoreCase))
            preset = new Preset { TargetFormat = BuiltInData.SameAsAudio };
        else if (options.To is not null)
        {
            if (FindFormat(options.To) is not { } format)
            {
                return Refuse(ErrorKeys.UnknownFormat, $"unknown format '{options.To}'. Run 'filee formats' for the list.");
            }
            if (!format.Writable)
            {
                return Refuse(ErrorKeys.Usage, $"Filee reads {format.DisplayName} but can't write it.");
            }
            preset = new Preset { TargetFormat = format.Id };
        }
        else
        {
            var wanted = options.Preset!;
            Preset? Find(IEnumerable<Preset> presets) =>
                presets.FirstOrDefault(p => string.Equals(p.Id, wanted, StringComparison.OrdinalIgnoreCase))
                ?? presets.FirstOrDefault(p => string.Equals(host.Texts.DisplayName(p), wanted, StringComparison.OrdinalIgnoreCase));
            // Conversions first: a group of the same name (say a "Rotate" group next to your own "Rotate" preset)
            // must not hide one. A group is only found to say what it holds.
            var found = Find(host.Store.Presets.Where(p => !p.IsGroup && !p.IsTool)) ?? Find(host.Store.Presets);
            if (found is null)
            {
                return Refuse(ErrorKeys.UnknownPreset, $"no preset '{wanted}'. Run 'filee presets' for the list.");
            }
            if (found.IsGroup)
            {
                // A donut group converts nothing; name what it holds so the right one is easy to pick.
                var members = found.SubPresetIds.Select(host.Store.FindConversion).OfType<Preset>().Select(p => p.Id).ToList();
                return Refuse(ErrorKeys.UnknownPreset, members.Count > 0
                    ? $"'{wanted}' is a group on the donut, not a conversion. Use one of: {string.Join(", ", members)}"
                    : $"'{wanted}' is a group on the donut, not a conversion, and has no presets left. Run 'filee presets' for the list.");
            }
            if (found.IsTool)
            {
                return Refuse(ErrorKeys.UnknownPreset, $"'{wanted}' is an interactive tool, not a conversion.");
            }
            // Watch folders never run a program: it would run without anyone watching (the v1 boundary of #966).
            if (found.IsRunProgram && forWatch)
            {
                return Refuse(ErrorKeys.Usage, $"'{wanted}' runs a program, which 'filee watch' does not run. Use 'filee convert' instead.");
            }
            // An imported bundle replaces presets by id, so a program preset runs only after its command was approved
            // in the app once, on this computer (#966). The queue cannot ask.
            if (found.IsRunProgram)
            {
                if (!ProgramTool.IsUsableExecutable(found.Program.Executable))
                    return Refuse(ErrorKeys.Usage, $"'{wanted}' has no full program path. Set one in Filee's preset editor.");
                if (!ProgramTool.IsValidOutputExtension(found.TargetFormat))
                    return Refuse(ErrorKeys.Usage, $"'{wanted}' has an invalid output extension. Fix it in Filee's preset editor.");
                if (!ProgramTool.InputsAlone(found.Program.Arguments))
                    return Refuse(ErrorKeys.Usage, $"'{wanted}' uses {{inputs}} inside a longer argument. Fix it in Filee's preset editor.");
                if (!ProgramTool.IsConfirmed(host.Store.Settings, found))
                {
                    return Refuse(ErrorKeys.Usage, $"'{wanted}' runs a program that has not been confirmed on this computer. "
                        + "Run it once from Filee's toolbar to see and approve its command.");
                }
            }
            preset = found.Clone();
        }
        preset = host.Store.Settings.WithDefaultOutput(preset);
        if (options.IsoFileSystem is { } filesystem)
        {
            if (preset.TargetFormat != "iso")
            {
                return Refuse(ErrorKeys.Usage, "--iso-filesystem requires an ISO target.");
            }
            preset.Archive.IsoFileSystem = filesystem;
        }
        if (options.IsoLabel is { } label)
        {
            if (preset.TargetFormat != "iso")
            {
                return Refuse(ErrorKeys.Usage, "--iso-label requires an ISO target.");
            }
            preset.Archive.IsoVolumeLabel = label;
        }
        if (preset.TargetFormat == "iso" && IsoVolumeLabels.ErrorKey(preset.Archive.IsoVolumeLabel, preset.Archive.IsoFileSystem) is { } labelError)
        {
            return Refuse(ErrorKeys.Usage, host.Texts[labelError]);
        }
        // The command line never moves an original to the Trash, whatever the saved preset says (#1387).
        preset.Output.TrashOriginalAfterConvert = false;
        if ((preset.Translate.Enabled || preset.Media.TranslateCaptions) && string.IsNullOrWhiteSpace(preset.Translate.Model))
            preset.Translate.Model = host.Store.Settings.PreferredTranslateModel;
        if (options.Quality is { } quality)
            preset.Image.Quality = quality;
        // Refused rather than ignored for other targets, as --iso-label is: an option that does nothing is easy to miss
        // in a script. The targets are the ones the preset editor shows the choice for.
        if (options.MergedCells is { } merged)
        {
            if (preset.TargetFormat is not ("xlsx" or "ods" or "csv"))
            {
                errors.WriteLine("filee: --merged-cells requires an XLSX, ODS or CSV target.");
                return null;
            }
            preset.Document.MergedCells = merged;
        }
        // The pages of PDFs; asked for on the donut (AskedPages), given here.
        if (options.Pages is { } pages)
            preset.Pdf.PageRange = pages;
        // PDF → PDF in files of so many pages, a video in parts of so long, or either in equal parts (#1259), over the
        // preset's split, one file per range (#1832) included. Each only touches files of its kind, so PDFs and videos
        // can go in one command; but pages for a video target, or a length for a PDF one, would split nothing, so they
        // are refused rather than ignored.
        var category = FormatRegistry.FindById(preset.TargetFormat)?.Category;
        if (options.SplitEvery is { } pagesEvery && category == FormatCategory.Video)
        {
            return Refuse(ErrorKeys.Usage, $"--split-every {options.SplitEveryText} is a number of pages, but this makes videos. "
                + $"Give a length, e.g. {pagesEvery}s or {pagesEvery}m.");
        }
        if (options.SplitEverySeconds is not null && preset.TargetFormat == "pdf")
        {
            return Refuse(ErrorKeys.Usage, $"--split-every {options.SplitEveryText} is a length of video, but this makes PDFs. "
                + "Give a number of pages, e.g. --split-every 10.");
        }
        if (options.SplitEvery is { } every)
            (preset.Pdf.SplitPages, preset.Pdf.SplitEvery, preset.Pdf.SplitParts, preset.Pdf.SplitRanges) = (true, every, 0, false);
        if (options.SplitEverySeconds is { } seconds)
            (preset.Media.SplitEverySeconds, preset.Media.SplitParts) = (seconds, 0);
        if (options.SplitParts is { } parts)
        {
            (preset.Pdf.SplitPages, preset.Pdf.SplitEvery, preset.Pdf.SplitParts, preset.Pdf.SplitRanges) = (true, 0, parts, false);
            (preset.Media.SplitEverySeconds, preset.Media.SplitParts) = (0, parts);
        }
        if (options.Conflict is { } conflict)
            preset.Output.Conflict = conflict;
        if (options.KeepDates)
            preset.Output.KeepDates = true;
        if (options.Zip)
            preset.Output.ZipResult = true;
        return preset;
    }

    private static void UseFolder(Preset preset, string folder)
    {
        preset.Output.Location = OutputLocation.CustomFolder;
        preset.Output.CustomFolder = Path.GetFullPath(folder);
    }

    /// <summary>A format by id ("jpg") or by extension ("jpeg", ".jpg").</summary>
    internal static FileFormat? FindFormat(string text)
    {
        var key = text.Trim().TrimStart('.').ToLowerInvariant();
        return FormatRegistry.FindById(key) ?? FormatRegistry.FindByExtension(key);
    }

    /// <summary>
    /// Files from the arguments: files as given, wildcards ("*.heic", which cmd.exe and PowerShell pass on unexpanded)
    /// and folders (their files in formats Filee knows, programs left out as in watch folders: the installers in a folder
    /// aren't pictures to convert; with --recursive also in sub folders).
    /// </summary>
    internal static List<string> ExpandInputs(IEnumerable<string> inputs, bool recursive, List<string> missing, bool foldersAsInputs = false)
    {
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var files = new List<string>();
        foreach (var input in inputs)
        {
            if (input.IndexOfAny(['*', '?']) >= 0)
            {
                var folder = Path.GetDirectoryName(input) is { Length: > 0 } dir ? dir : ".";
                var matches = Directory.Exists(folder)
                    ? Directory.EnumerateFiles(folder, Path.GetFileName(input), option).ToList()
                    : [];
                if (matches.Count == 0)
                    missing.Add(input);
                files.AddRange(matches);
            }
            else if (Directory.Exists(input))
            {
                if (foldersAsInputs)
                    files.Add(Path.TrimEndingDirectorySeparator(input));
                else if (DvdVideoFolders.TryFindIfo(input, out var ifo))
                    files.Add(ifo);
                else
                    files.AddRange(Directory.EnumerateFiles(input, "*", option)
                        .Where(f => FormatRegistry.Detect(f) is not null && !FormatRegistry.IsProgram(f)));
            }
            else if (File.Exists(input))
                files.Add(input);
            else
                missing.Add(input);
        }
        var distinct = files.Select(Path.GetFullPath).Distinct(FileSystemPaths.Comparer).ToList();
        return foldersAsInputs ? distinct : [.. DvdVideoFolders.Collapse(distinct)];
    }

    private static int ListFormats(CliOptions options, CliHost host, TextWriter output, TextWriter errors)
    {
        if (options.Inputs.FirstOrDefault() is { } name)
        {
            if (FindFormat(name) is not { } from)
                return Fail(options, output, errors, ErrorKeys.UnknownFormat, $"unknown format '{name}'.");
            var installed = host.Catalog.CreatePlanner();
            var optional = new OptionalEngineRoutes(host.Catalog);
            var targets = FormatRegistry.Known.Where(t => t.Writable && t.Id != from.Id).ToList();
            var now = targets.Where(t => installed.CanConvert(from.Id, t.Id)).Select(t => t.Id).ToList();
            var later = new List<(string Target, IReadOnlyList<string> Packages)>();
            foreach (var target in targets.Where(t => !now.Contains(t.Id)))
                if (optional.MissingPackages(new RouteRequest(from.Id, target.Id)) is { } packages)
                    later.Add((target.Id, packages));
            if (options.Json)
            {
                WriteJsonDocument(output, json =>
                {
                    json.WriteStartObject();
                    WriteFormatFields(json, from);
                    WriteStrings(json, "targets", now);
                    WriteStrings(json, "withEngines", later.Select(t => t.Target));
                    json.WriteStartObject("needsEngines");
                    foreach (var (target, packages) in later)
                        WriteStrings(json, target, packages);
                    json.WriteEndObject();
                    json.WriteEndObject();
                });
                return Success;
            }
            output.WriteLine($"{from.DisplayName} ({string.Join(", ", from.Extensions)}) converts to:");
            output.WriteLine(now.Count > 0 ? "  " + string.Join(", ", now) : "  (nothing with the engines installed now)");
            if (later.Count > 0)
                output.WriteLine($"With optional engines: {string.Join(", ", later.Select(t => $"{t.Target} ({string.Join(", ", t.Packages)})"))}");
            return Success;
        }

        if (options.Json)
        {
            WriteJsonDocument(output, json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("formats");
                foreach (var format in FormatRegistry.Known.Where(f => f.Id != FormatRegistry.Folder))
                {
                    json.WriteStartObject();
                    WriteFormatFields(json, format);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            });
            return Success;
        }

        foreach (var group in FormatRegistry.Known.Where(f => f.Id != FormatRegistry.Folder).GroupBy(f => f.Category))
        {
            output.WriteLine($"{group.Key}:");
            foreach (var format in group)
                output.WriteLine($"  {format.Id,-10} {format.DisplayName}{(format.Writable ? "" : " (read only)")}  .{string.Join(" .", format.Extensions)}");
        }
        output.WriteLine();
        output.WriteLine("Run 'filee formats <format>' to see what a format converts to.");
        return Success;
    }

    /// <summary>The fields of one format in the JSON of 'formats': the same names for the list and for one format.</summary>
    private static void WriteFormatFields(Utf8JsonWriter json, FileFormat format)
    {
        json.WriteString("id", format.Id);
        json.WriteString("name", format.DisplayName);
        json.WriteString("category", format.Category.ToString().ToLowerInvariant());
        WriteStrings(json, "extensions", format.Extensions);
        json.WriteBoolean("writable", format.Writable);
    }

    internal static void WriteStrings(Utf8JsonWriter json, string name, IEnumerable<string> values)
    {
        json.WriteStartArray(name);
        foreach (var value in values)
            json.WriteStringValue(value);
        json.WriteEndArray();
    }

    /// <summary>
    /// A command line error: "filee: message" on stderr, or with --json an "error" and its "errorKey" on stdout (#1711):
    /// one JSON document, or for 'watch --json' an "error" event line like its other events. Returns <paramref name="code"/>.
    /// </summary>
    internal static int Fail(CliOptions options, TextWriter output, TextWriter errors, string key, string message,
        int code = UsageError, IReadOnlyList<string>? paths = null)
    {
        if (!options.Json)
        {
            errors.WriteLine($"filee: {message}");
            return code;
        }
        void Fields(Utf8JsonWriter json)
        {
            json.WriteString("error", message);
            json.WriteString("errorKey", key);
            if (paths is not null)
                WriteStrings(json, "paths", paths);
        }
        if (options.Command == "watch")
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteString("event", "error");
                Fields(json);
                json.WriteEndObject();
            }
            output.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
        }
        else
            WriteJsonDocument(output, json =>
            {
                json.WriteStartObject();
                Fields(json);
                json.WriteEndObject();
            });
        return code;
    }

    /// <summary>The "errorKey" of a command line error with --json (#1711). Fixed: scripts and the docs rely on them.</summary>
    internal static class ErrorKeys
    {
        public const string Usage = "cli.usage";
        public const string NotFound = "cli.not_found";
        public const string NoFiles = "cli.no_files";
        public const string UnknownFormat = "cli.unknown_format";
        public const string UnknownPreset = "cli.unknown_preset";
        public const string UnknownEngine = "cli.unknown_engine";
        public const string WatchFailed = "cli.watch_failed";
    }

    internal static void WriteJsonDocument(TextWriter output, Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            write(json);
        output.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static int ListPresets(CliOptions options, CliHost host, TextWriter output)
    {
        // The AI presets go while the administrator policy turns AI off (#1592), as in the app: their engines are off.
        var presets = host.Store.Presets.Where(p => !p.IsGroup && !p.IsTool && !(p.UsesAi && AiPolicy.DisablesAi)).ToList();
        if (options.Json)
        {
            WriteJsonDocument(output, json =>
            {
                json.WriteStartObject();
                json.WriteStartArray("presets");
                foreach (var preset in presets)
                {
                    json.WriteStartObject();
                    json.WriteString("id", preset.Id);
                    json.WriteString("name", host.Texts.DisplayName(preset));
                    json.WriteString("target", TargetName(preset.TargetFormat));
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            });
            return Success;
        }
        output.WriteLine($"{"ID",-24} {"NAME",-28} TARGET");
        foreach (var preset in presets)
            output.WriteLine($"{preset.Id,-24} {host.Texts.DisplayName(preset),-28} {TargetName(preset.TargetFormat)}");
        output.WriteLine();
        output.WriteLine("Use one with: filee convert <files> --preset <id or name>");
        return Success;
    }

    /// <summary>
    /// The events of 'convert --json' (to stderr) and 'watch --json' (to stdout), one JSON object per line. A "file" event
    /// has the fields of the file's entry in the final document. "progress" (convert only) comes when a running file's
    /// fraction moves past 0 or changes, at most about every 150 ms per file, like the progress of 'engines install'.
    /// </summary>
    private sealed class JobEvents(TextWriter writer, ILocalizer texts, ConverterCatalog catalog, bool progress)
    {
        private const long ProgressIntervalMs = 150;
        private readonly Lock _gate = new();
        private readonly OptionalEngineRoutes _optional = new(catalog);
        private readonly Dictionary<FileResult, (double Fraction, long At)> _reported = [];

        public void Started(string folder, string preset, string target, string outputFolder)
        {
            lock (_gate)
                WriteLine("started", json =>
                {
                    json.WriteString("folder", folder);
                    json.WriteString("preset", preset);
                    json.WriteString("target", target);
                    json.WriteString("outputFolder", outputFolder);
                });
        }

        public void File(FileResult file)
        {
            lock (_gate)
            {
                _reported.Remove(file);
                WriteLine("file", json => WriteFileFields(json, file, texts, _optional));
            }
        }

        public void Progress(ConversionJob job)
        {
            if (!progress)
                return;
            var now = Environment.TickCount64;
            lock (_gate)
            {
                foreach (var file in job.Files.Where(f => f.State == FileState.Running))
                {
                    var fraction = Math.Round(Math.Clamp(file.Progress, 0, 1), 4);
                    var (lastFraction, lastAt) = _reported.GetValueOrDefault(file, (0.0, now - ProgressIntervalMs));
                    if (fraction == lastFraction || now - lastAt < ProgressIntervalMs)
                        continue;
                    _reported[file] = (fraction, now);
                    WriteLine("progress", json =>
                    {
                        json.WriteString("source", file.SourcePath);
                        json.WriteNumber("fraction", fraction);
                    });
                }
            }
        }

        public void Stopped()
        {
            lock (_gate)
                WriteLine("stopped", _ => { });
        }

        private void WriteLine(string name, Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteString("event", name);
                write(json);
                json.WriteEndObject();
            }
            writer.WriteLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));
            writer.Flush();
        }
    }

    private sealed class OptionalEngineRoutes
    {
        private readonly ConverterCatalog _catalog;
        private readonly RoutePlanner _installed;
        private readonly RoutePlanner _optional;
        private readonly Dictionary<string, IReadOnlyList<string>> _packages;

        public OptionalEngineRoutes(ConverterCatalog catalog)
        {
            _catalog = catalog;
            _packages = EngineDownloads.Packages.SelectMany(p => p.ConverterIds.Select(id => (Converter: id, Package: p.Id)))
                .GroupBy(p => p.Converter).ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(p => p.Package).ToList());
            _installed = catalog.CreatePlanner();
            _optional = catalog.CreatePlanner(catalog.All
                .Where(c => _packages.ContainsKey(c.Id) && catalog.StatusOf(c).ReasonKey != "engine.reason.unsupported_platform")
                .Select(c => c.Id).ToList());
        }

        public IReadOnlyList<string>? MissingPackages(RouteRequest request)
        {
            if (Plan(_installed) is not null || Plan(_optional) is not { } route)
                return null;
            var packages = route.Steps.Where(s => !_catalog.StatusOf(s.Converter).IsAvailable)
                .SelectMany(s => _packages[s.Converter.Id]).Distinct().ToList();
            return packages.Count > 0 ? packages : null;

            Route? Plan(RoutePlanner planner) => planner.Plan(request.Source, request.Target, frames: request.Frames,
                shaping: request.Shaping, motionPhoto: request.MotionPhoto, livePhoto: request.LivePhoto, ocr: request.Ocr, metadata: request.Metadata);
        }
    }
}
