// "Run a program" in the job queue: once per file or once with all files, the output path handed over as {output},
// accepted formats, older files, cancellation, Mark of the Web, and how failures mark the files.

using System.ComponentModel;
using Filee.Core.Conversion;
using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class JobQueueRunProgramTests
{
    private static string ProgramPath => Path.Combine(Path.GetTempPath(), "filee-programs", "convert.exe");

    /// <summary>A preset that runs a program next to the source, handing over {input} and {output}.</summary>
    private static Preset ProgramPreset(string arguments = "{input} -o {output}", bool allFiles = false, string targetFormat = "txt") =>
        new()
        {
            Kind = PresetKind.RunProgram,
            TargetFormat = targetFormat,
            Program = new ProgramOptions { Executable = ProgramPath, Arguments = arguments, AllFiles = allFiles },
        };

    private static async Task<ConversionJob> Run(JobQueue queue, IReadOnlyList<string> sources, Preset preset)
    {
        var job = new ConversionJob(sources, preset, "Test");
        await queue.RunAsync(job);
        return job;
    }

    /// <summary>A program runner that records what it was asked to run and does what the test wants.</summary>
    private sealed class FakeProgramRunner : IProgramRunner
    {
        public List<(string Executable, IReadOnlyList<string> Arguments)> Runs { get; } = [];

        /// <summary>What to do per run: write the file a run would make (default: the argument after "-o").</summary>
        public Func<string, IReadOnlyList<string>, Task>? OnRun { get; set; }

        public int ExitCode { get; set; }

        public TimeSpan LastTimeout { get; private set; }

        public async Task<ProgramRunResult> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            Runs.Add((executable, arguments));
            LastTimeout = timeout;
            cancellationToken.ThrowIfCancellationRequested();
            if (OnRun is { } run)
                await run(executable, arguments);
            return new ProgramRunResult(ExitCode, "");
        }

        /// <summary>Writes the file named after the argument following "-o".</summary>
        public static Task WriteDashO(string _, IReadOnlyList<string> arguments)
        {
            var output = arguments[arguments.ToList().IndexOf("-o") + 1];
            File.WriteAllText(output, "out");
            return Task.CompletedTask;
        }
    }

    private static JobQueue Queue(FakeProgramRunner runner) =>
        new(new ConverterCatalog([]), programRunner: runner);

    // ───────── Per file ─────────

    [Fact]
    public async Task Runs_once_per_file_and_collects_each_output()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var b = dir.File("b.jpg");
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);

        var job = await Run(queue, [a, b], ProgramPreset());

        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(2, runner.Runs.Count);
        Assert.Equal([ProgramPath, ProgramPath], runner.Runs.Select(r => r.Executable));
        Assert.Equal([a, "-o"], runner.Runs[0].Arguments.Take(2));
        Assert.Equal([b, "-o"], runner.Runs[1].Arguments.Take(2));
        Assert.All(job.Files, f => Assert.Equal(FileState.Done, f.State));
        Assert.Equal(2, job.Outputs.Count());
        Assert.True(File.Exists(Path.Combine(dir.Path, "a.txt")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "b.txt")));
        Assert.Equal(TimeSpan.FromMinutes(10), runner.LastTimeout);
    }

    [Fact]
    public async Task A_program_making_its_own_files_including_in_subfolders_has_them_collected()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var runner = new FakeProgramRunner
        {
            // Ignores {output} and writes two files in a folder it created itself (the #2566 workflow).
            OnRun = (_, arguments) =>
            {
                var outputDir = Path.GetFullPath(arguments[^1]);
                var made = Path.Combine(outputDir, "Печатные формы");
                Directory.CreateDirectory(made);
                File.WriteAllText(Path.Combine(made, "form.pdf"), "form");
                File.WriteAllText(Path.Combine(outputDir, "archive.zip"), "zip");
                return Task.CompletedTask;
            },
        };
        await using var queue = Queue(runner);

        var job = await Run(queue, [a], ProgramPreset(arguments: "{input} {outputDir}"));

        Assert.True(job.State == JobState.Completed, string.Join("; ", job.Files.Select(f => f.ErrorKey + ": " + f.ErrorDetail)));
        var expected = new[] { Path.Combine(dir.Path, "Печатные формы", "form.pdf"), Path.Combine(dir.Path, "archive.zip") };
        Assert.Equal(expected.OrderBy(p => p, StringComparer.Ordinal), job.Outputs.OrderBy(p => p, StringComparer.Ordinal));
    }

    [Fact]
    public async Task An_existing_file_at_output_is_not_taken_as_a_new_result()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var output = Path.Combine(dir.Path, "a.txt");
        File.WriteAllText(output, "old result");
        var runner = new FakeProgramRunner { OnRun = null }; // exits 0, writes nothing
        await using var queue = Queue(runner);

        var job = await Run(queue, [a], ProgramPreset());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_no_output", file.ErrorKey);
        Assert.Equal("old result", File.ReadAllText(output));
    }

    // ───────── All files ─────────

    [Fact]
    public async Task All_files_mode_runs_once_with_every_path_as_its_own_argument_in_name_order()
    {
        using var dir = new TempDir();
        var b = dir.File("my file.jpg"); // a path with a space stays one argument
        var a = dir.File("a.jpg");
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);

        var job = await Run(queue, [b, a], ProgramPreset(arguments: "{inputs} -o {output}", allFiles: true));

        Assert.Equal(JobState.Completed, job.State);
        var run = Assert.Single(runner.Runs);
        Assert.Equal([a, b, "-o"], run.Arguments.Take(3));
        Assert.All(job.Files, f => Assert.Equal(FileState.Done, f.State));
    }

    [Fact]
    public async Task A_single_file_runs_once_even_in_all_files_mode()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);

        var job = await Run(queue, [dir.File("a.jpg")], ProgramPreset(allFiles: true));

        Assert.Equal(JobState.Completed, job.State);
        Assert.Single(runner.Runs);
    }

    [Fact]
    public async Task A_folder_accepted_by_the_preset_is_passed_as_its_path()
    {
        using var dir = new TempDir();
        var folder = Directory.CreateDirectory(Path.Combine(dir.Path, "project")).FullName;
        File.WriteAllText(Path.Combine(folder, "note.txt"), "hello");
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);
        var preset = ProgramPreset(arguments: "{inputs} -o {output}", allFiles: true, targetFormat: "*");
        preset.Program.Accepts = ["folder"];
        preset.Program.AllFiles = true;

        var job = await Run(queue, [folder], preset);

        Assert.Equal(JobState.Completed, job.State);
        var run = Assert.Single(runner.Runs);
        Assert.Equal([folder, "-o"], run.Arguments.Take(2));
        Assert.Single(job.Outputs);
    }

    // ───────── Failure ─────────

    [Fact]
    public async Task A_non_zero_exit_code_fails_the_files_with_stderr()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner { ExitCode = 3, OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);

        var job = await Run(queue, [dir.File("a.jpg")], ProgramPreset());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_exit_code", file.ErrorKey);
        Assert.Contains("exit code 3", file.ErrorDetail);
    }

    [Fact]
    public async Task A_program_that_writes_nothing_fails_the_files()
    {
        using var dir = new TempDir();
        await using var queue = Queue(new FakeProgramRunner());

        var job = await Run(queue, [dir.File("a.jpg")], ProgramPreset());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_no_output", file.ErrorKey);
    }

    [Fact]
    public async Task A_too_slow_program_fails_the_files_with_the_timeout_error()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner { OnRun = (_, _) => throw new TimeoutException("killed after 30 s") };
        await using var queue = Queue(runner);

        var job = await Run(queue, [dir.File("a.jpg")], ProgramPreset());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_timeout", file.ErrorKey);
    }

    [Fact]
    public async Task The_preset_timeout_is_passed_to_the_runner()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);
        var preset = ProgramPreset();
        preset.Program.TimeoutSeconds = 42;

        await Run(queue, [dir.File("a.jpg")], preset);

        Assert.Equal(TimeSpan.FromSeconds(42), runner.LastTimeout);
    }

    [Fact]
    public async Task A_program_that_cannot_start_at_all_fails_the_files()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner { OnRun = (_, _) => throw new Win32Exception(2) };
        await using var queue = Queue(runner);

        var job = await Run(queue, [dir.File("a.jpg")], ProgramPreset());

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_not_found", file.ErrorKey);
    }

    [Fact]
    public async Task Without_a_program_every_file_fails()
    {
        using var dir = new TempDir();
        await using var queue = Queue(new FakeProgramRunner());
        var preset = ProgramPreset();
        preset.Program.Executable = "";

        var job = await Run(queue, [dir.File("a.jpg")], preset);

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_not_set", file.ErrorKey);
    }

    [Fact]
    public async Task Inputs_glued_into_a_longer_argument_refuses_the_job()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner();
        await using var queue = Queue(runner);

        var job = await Run(queue, [dir.File("a.jpg"), dir.File("b.jpg")],
            ProgramPreset(arguments: "--files={inputs}", allFiles: true));

        Assert.All(job.Files, f =>
        {
            Assert.Equal(FileState.Failed, f.State);
            Assert.Equal(ProgramTool.InputsAloneErrorKey, f.ErrorKey);
        });
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task A_bad_imported_output_extension_refuses_the_job()
    {
        using var dir = new TempDir();
        var runner = new FakeProgramRunner();
        await using var queue = Queue(runner);

        var job = await Run(queue, [dir.File("a.jpg")], ProgramPreset(targetFormat: "..\\evil"));

        var file = Assert.Single(job.Files);
        Assert.Equal(FileState.Failed, file.State);
        Assert.Equal("error.program_bad_ext", file.ErrorKey);
        Assert.Empty(runner.Runs);
    }

    [Fact]
    public async Task Unaccepted_formats_are_skipped_and_never_reach_the_program()
    {
        using var dir = new TempDir();
        var sheet = dir.File("report.xlsx");
        var doc = dir.File("note.docx");
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);
        var preset = ProgramPreset(allFiles: true);
        preset.Program.Accepts = ["xlsx"];

        var job = await Run(queue, [sheet, doc], preset);

        Assert.Equal(JobState.Completed, job.State);
        var run = Assert.Single(runner.Runs);
        Assert.DoesNotContain(doc, run.Arguments);
        Assert.Contains(sheet, run.Arguments);
        Assert.Equal(FileState.Skipped, job.Files.Single(f => f.SourcePath == doc).State);
    }

    [Fact]
    public async Task A_command_line_longer_than_windows_allows_refuses_the_job()
    {
        using var dir = new TempDir();
        // Long file names stack up past Windows' 32,767-character command line in all-files mode.
        var sources = new List<string>();
        for (var i = 0; i < 300; i++)
        {
            var name = new string('x', 150) + i + ".jpg";
            var path = Path.Combine(dir.Path, name);
            File.WriteAllText(path, "x");
            sources.Add(path);
        }
        var runner = new FakeProgramRunner();
        await using var queue = Queue(runner);

        var job = await Run(queue, sources, ProgramPreset(arguments: "{inputs}", allFiles: true));

        if (OperatingSystem.IsWindows())
        {
            Assert.All(job.Files, f =>
            {
                Assert.Equal(FileState.Failed, f.State);
                Assert.Equal("error.program_too_long", f.ErrorKey);
            });
            Assert.Empty(runner.Runs); // never even asked to run
        }
        else
        {
            Assert.Equal(JobState.Completed, job.State); // Linux/macOS have no CreateProcess limit
        }
    }

    [Fact]
    public async Task Cancelling_stops_the_per_file_loop()
    {
        using var dir = new TempDir();
        var files = new[] { dir.File("a.jpg"), dir.File("b.jpg"), dir.File("c.jpg") };
        ConversionJob? job = null;
        FakeProgramRunner? runner = null;
        runner = new FakeProgramRunner
        {
            OnRun = (_, arguments) =>
            {
                FakeProgramRunner.WriteDashO("", arguments).GetAwaiter().GetResult();
                if (runner!.Runs.Count == 1)
                    job!.Cancel();
                return Task.CompletedTask;
            },
        };
        await using var queue = Queue(runner);
        job = new ConversionJob(files, ProgramPreset(), "Test");

        await queue.RunAsync(job);

        Assert.Single(runner.Runs); // no program started for files 2 and 3
        Assert.Equal(FileState.Done, job.Files[0].State);
        Assert.Equal(FileState.Cancelled, job.Files[1].State);
        Assert.Equal(FileState.Cancelled, job.Files[2].State);
        Assert.Equal(JobState.Cancelled, job.State);
    }

    [Fact]
    public async Task The_sources_mark_of_the_web_is_passed_to_the_outputs()
    {
        using var dir = new TempDir();
        var a = dir.File("a.jpg");
        var runner = new FakeProgramRunner { OnRun = FakeProgramRunner.WriteDashO };
        await using var queue = Queue(runner);
        var preset = ProgramPreset();
        if (OperatingSystem.IsWindows())
            Filee.Core.Platform.MarkOfTheWeb.TryWrite(a, Filee.Core.Platform.MarkOfTheWeb.Internet());

        var job = await Run(queue, [a], preset);

        Assert.Equal(JobState.Completed, job.State);
        if (OperatingSystem.IsWindows())
        {
            var output = Assert.Single(job.Outputs);
            Assert.Contains("ZoneId=3", Filee.Core.Platform.MarkOfTheWeb.Read(output));
        }
    }

    [Fact]
    public void A_run_program_preset_survives_a_round_trip_through_presets_json()
    {
        var preset = new Preset
        {
            Id = "run-x",
            Name = "My tool",
            Kind = PresetKind.RunProgram,
            TargetFormat = "txt",
            Program = new ProgramOptions
            {
                Executable = ProgramPath,
                Arguments = "{input} -o {output}",
                AllFiles = true,
                TimeoutSeconds = 45,
                Accepts = ["xlsx", "folder"],
            },
        };

        var json = System.Text.Json.JsonSerializer.Serialize(new List<Preset> { preset }, FileeJsonContext.Default.ListPreset);
        Assert.Contains("\"kind\": \"RunProgram\"", json);
        Assert.Contains("\"executable\":", json);
        var read = System.Text.Json.JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!.Single();

        Assert.Equal(PresetKind.RunProgram, read.Kind);
        Assert.True(read.IsRunProgram);
        Assert.Equal("txt", read.TargetFormat);
        Assert.Equal(ProgramPath, read.Program.Executable);
        Assert.Equal("{input} -o {output}", read.Program.Arguments);
        Assert.True(read.Program.AllFiles);
        Assert.Equal(45, read.Program.TimeoutSeconds);
        Assert.Equal(["xlsx", "folder"], read.Program.Accepts);
        Assert.True(read.Program.AcceptsFolders);
    }

    [Fact]
    public void An_unknown_preset_kind_is_read_as_a_group_and_never_runs_as_a_conversion()
    {
        var json = """[{"id":"future","kind":"Teleport","targetFormat":"png"}]""";
        var read = System.Text.Json.JsonSerializer.Deserialize(json, FileeJsonContext.Default.ListPreset)!.Single();

        Assert.Equal(PresetKind.Group, read.Kind);
        Assert.True(read.IsGroup);
    }
}
