// "Run a program" in the job queue: once per file or once with all files, the output path handed over as {output},
// files the program writes on its own, and how a failing, silent or too-slow program marks the files.

using Filee.Core.Formats;
using Filee.Core.Platform;
using Filee.Core.Presets;

namespace Filee.Core.Conversion;

public sealed partial class JobQueue
{
    /// <summary>How long the program may take when the preset leaves the timeout at zero.</summary>
    private static readonly TimeSpan DefaultProgramTimeout = TimeSpan.FromMinutes(10);

    /// <summary>How much of a program's standard error is kept as the failure detail.</summary>
    private const int MaxErrorDetail = 500;

    /// <summary>Extension used for {output} when a folder is dropped and the preset keeps the source's extension.</summary>
    private const string FolderOutputExtension = "txt";

    /// <summary>
    /// Runs the user's own program for a "Run a program" preset: once with all files (<c>{inputs}</c>), or once per
    /// file (<c>{input}</c>). The output rules pick the path handed over as <c>{output}</c>; files the program writes
    /// on its own next to it are picked up as well. Nothing runs through the route planner: the program is the step.
    /// </summary>
    private async Task RunProgramAsync(ConversionJob job)
    {
        var preset = job.Preset;
        // Accepted formats are enforced here as a backstop for every caller (donut, CLI, imported presets).
        var accepted = ProgramTool.SelectSources(preset, job.Files.Select(f => f.SourcePath).ToList())
            .ToHashSet(FileSystemPaths.Comparer);
        foreach (var file in job.Files.Where(f => !accepted.Contains(f.SourcePath) && !Stopped(f)))
            file.State = FileState.Skipped;
        var files = job.Files.Where(f => !Stopped(f) && accepted.Contains(f.SourcePath)).ToList();
        if (files.Count == 0)
        {
            Notify(job);
            return;
        }

        var refusal = RefusalFor(preset);
        if (refusal is not null)
        {
            foreach (var f in files)
            {
                f.State = FileState.Failed;
                f.ErrorKey = refusal;
            }
            Notify(job);
            return;
        }
        if (_programRunner is null)
        {
            foreach (var f in files)
            {
                f.State = FileState.Failed;
                f.ErrorKey = "error.conversion_failed";
                f.ErrorDetail = "No program runner is registered.";
            }
            Notify(job);
            return;
        }

        if (preset.Program.AllFiles && files.Count > 1)
            await RunProgramInvocationAsync(job, OrderForInputs(files));
        else
            for (var i = 0; i < files.Count; i++)
            {
                if (job.CancellationToken.IsCancellationRequested)
                {
                    foreach (var rest in files.Skip(i))
                        rest.State = FileState.Cancelled;
                    Notify(job);
                    return;
                }
                await RunProgramInvocationAsync(job, [files[i]], i + 1);
            }
    }

    /// <summary>The reason a saved or imported program template can't be started at all, if any.</summary>
    private static string? RefusalFor(Preset preset)
    {
        var program = preset.Program;
        if (!ProgramTool.IsUsableExecutable(program.Executable))
            return "error.program_not_set";
        if (!ProgramTool.IsValidOutputExtension(preset.TargetFormat))
            return "error.program_bad_ext";
        // {inputs} inside a longer argument has no separator that suits every program: refuse the template rather
        // than quietly pass the first path (issue #966).
        return ProgramTool.InputsAlone(program.Arguments) ? null : ProgramTool.InputsAloneErrorKey;
    }

    /// <summary>
    /// All-files mode passes the paths in the order they would merge: by name, the way people count, folders
    /// together — what Explorer shows, and the same as "filee convert --sort name" (issue #966).
    /// </summary>
    private static List<FileResult> OrderForInputs(IReadOnlyList<FileResult> files)
    {
        var byPath = files.GroupBy(f => f.SourcePath, FileSystemPaths.Comparer)
            .ToDictionary(g => g.Key, g => g.First(), FileSystemPaths.Comparer);
        var ordered = FileSorter.Sort(files.Select(f => FileStamp.Read(f.SourcePath)).ToList(), stamp => stamp,
            FileSortOrder.NameAscending, foldersTogether: true);
        return ordered.Select(stamp => byPath.TryGetValue(stamp.FilePath, out var file) ? file : null)
            .OfType<FileResult>().ToList();
    }

    /// <summary>One start of the program: for a single file, or for all of them at once.</summary>
    private async Task RunProgramInvocationAsync(ConversionJob job, IReadOnlyList<FileResult> files, int index = 1)
    {
        var preset = job.Preset;
        var first = files[0];
        var allocator = CreateFinalAllocator(job, first.SourcePath, index, oneFile: true);
        var output = allocator.Allocate(OutputExtensionFor(preset, first.SourcePath));
        if (output is null)
        {
            foreach (var f in files)
                f.State = FileState.Skipped;
            return;
        }

        foreach (var f in files)
            f.State = FileState.Running;
        Notify(job);

        // What the output folder holds before the run, so files the program writes on its own can be told apart
        // from what was there. Links are skipped: they are not outputs of the program.
        var outputDir = Path.GetDirectoryName(Path.GetFullPath(output))!;
        var outputState = OutputStateOf(output);
        var before = FilesIn(outputDir);
        // A file from the internet stays one after a program has handled it (see RunFileAsync). In all-files mode,
        // one marked source marks the result of the whole run.
        var mark = Platform.MarkOfTheWeb.ReadFirst(files.Select(f => f.SourcePath), _log, job.CancellationToken);

        try
        {
            job.CancellationToken.ThrowIfCancellationRequested();
            var arguments = ProgramTool.BuildArguments(preset.Program.Arguments,
                files.Select(f => f.SourcePath).ToList(), output);
            // Windows refuses a longer command line outright, with no message worth reading: stop here instead, and
            // suggest passing a folder when the paths are what made it too long.
            if (ProgramTool.TooLongForWindows(preset.Program.Executable, arguments))
            {
                Fail(job, files, allocator, "error.program_too_long", $"{arguments.Count} arguments");
                Notify(job);
                return;
            }
            var timeout = preset.Program.TimeoutSeconds > 0
                ? TimeSpan.FromSeconds(preset.Program.TimeoutSeconds)
                : DefaultProgramTimeout;
            var result = await _programRunner!.RunAsync(preset.Program.Executable, arguments, timeout, job.CancellationToken);

            if (result.ExitCode != 0)
            {
                allocator.Discard();
                foreach (var f in files)
                {
                    f.State = FileState.Failed;
                    f.ErrorKey = "error.program_exit_code";
                    f.ErrorDetail = Detail(result.ExitCode, result.StandardError);
                }
                return;
            }

            var outputs = CollectOutputs(output, outputState, outputDir, before);
            if (outputs.Count == 0)
            {
                allocator.Discard();
                foreach (var f in files)
                {
                    f.State = FileState.Failed;
                    f.ErrorKey = "error.program_no_output";
                }
                return;
            }
            if (mark is not null)
                foreach (var path in outputs)
                    Platform.MarkOfTheWeb.TryWrite(path, mark, _log);
            // A path handed out but not written (the program made its own files instead) is free again.
            if (!outputs.Contains(output))
                allocator.Release(outputs);

            first.Outputs.AddRange(outputs);
            foreach (var f in files)
            {
                f.State = FileState.Done;
                f.Progress = 1;
            }
        }
        catch (TimeoutException ex)
        {
            Fail(job, files, allocator, "error.program_timeout", ex.Message);
        }
        catch (OperationCanceledException)
        {
            allocator.Discard();
            foreach (var f in files)
                f.State = FileState.Cancelled;
        }
        catch (Exception ex)
        {
            // A program that could not be started at all (not there, a DLL missing) reads differently from one that
            // ran and failed; ProcessRunner reports the first as "could not start" or a refusal.
            var key = ex is InvalidOperationException or ConversionRefusedException or FileNotFoundException
                or System.ComponentModel.Win32Exception ? "error.program_not_found" : "error.conversion_failed";
            Fail(job, files, allocator, key, ex.Message);
        }
        Notify(job);
    }

    private void Fail(ConversionJob job, IReadOnlyList<FileResult> files, FinalAllocator allocator, string key, string detail)
    {
        allocator.Discard();
        foreach (var f in files)
        {
            if (f.State is FileState.Done or FileState.Skipped)
                continue;
            f.State = FileState.Failed;
            f.ErrorKey = key;
            f.ErrorDetail = detail;
        }
    }

    /// <summary>The file at <c>{output}</c> when the program actually wrote it, else what appeared in <c>{outputDir}</c>.</summary>
    private static List<string> CollectOutputs(string output, (long Length, DateTime WrittenUtc)? beforeOutput,
        string outputDir, HashSet<string> before)
    {
        var state = File.Exists(output) ? OutputStateOf(output) : null;
        if (state is { } after && (beforeOutput is null
            || after.Length != beforeOutput.Value.Length
            || after.WrittenUtc != beforeOutput.Value.WrittenUtc))
            return [output];
        if (!Directory.Exists(outputDir))
            return [];
        return FilesIn(outputDir).Where(p => !before.Contains(p))
            .OrderBy(p => p, NaturalComparer.Instance)
            .ToList();
    }

    /// <summary>What was at <paramref name="output"/> before the run, so an old file isn't taken as a new result.</summary>
    private static (long Length, DateTime WrittenUtc)? OutputStateOf(string output)
    {
        try
        {
            var info = new FileInfo(output);
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Files under a folder, skipping links (a link is not a program's output, and marking it would alter its target).</summary>
    private static HashSet<string> FilesIn(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            return Directory.EnumerateFiles(directory, "*", options)
                .Select(Path.GetFullPath).ToHashSet(FileSystemPaths.Comparer);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new HashSet<string>(FileSystemPaths.Comparer);
        }
    }

    private static string OutputExtensionFor(Preset preset, string sourcePath)
    {
        if (preset.TargetFormat != BuiltInData.SameAsSource)
            return preset.TargetFormat;
        var ext = Path.GetExtension(sourcePath).TrimStart('.');
        return ext.Length > 0 ? ext : FolderOutputExtension;
    }

    private static string Detail(int exitCode, string standardError)
    {
        var message = $"exit code {exitCode}";
        var error = standardError?.Trim();
        if (string.IsNullOrEmpty(error))
            return message;
        error = error.Length > MaxErrorDetail ? error[^MaxErrorDetail..] : error;
        return $"{message}: {error}";
    }
}
