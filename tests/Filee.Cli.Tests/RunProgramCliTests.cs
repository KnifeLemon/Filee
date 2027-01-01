// The "filee" command with a user's "Run a program" preset: confirmation refusals, watch folders,
// accepted formats, and a real out-of-process run on Windows, Linux and macOS.

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Cli.Tests;

[Collection("Cli")]
public sealed class RunProgramCliTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-cli-program-").FullName;
    private readonly string _settings = Directory.CreateTempSubdirectory("filee-cli-program-settings-").FullName;
    private readonly string _programId = "my-program";

    public void Dispose()
    {
        foreach (var dir in new[] { _folder, _settings })
            try { Directory.Delete(dir, true); } catch (IOException) { }
    }

    private (string Shell, string Arguments) WriteCommand(string text)
    {
        var output = "{" + "output" + "}";
        return OperatingSystem.IsWindows()
            ? ("C:\\Windows\\System32\\cmd.exe", $"/c echo {text} > {output}")
            : ("/bin/sh", $"-c 'echo {text} > {output}'");
    }

    private Preset SavePreset(string? executable = null, string? arguments = null, bool allFiles = false,
        List<string>? accepts = null, string targetFormat = "txt")
    {
        var (shell, args) = WriteCommand("hello");
        var preset = new Preset
        {
            Id = _programId,
            Name = "My program",
            Kind = PresetKind.RunProgram,
            TargetFormat = targetFormat,
            Program = new ProgramOptions
            {
                Executable = executable ?? shell,
                Arguments = arguments ?? args,
                AllFiles = allFiles,
                Accepts = accepts ?? [],
            },
        };
        var store = new UserDataStore(_settings);
        store.Load();
        store.Presets.RemoveAll(p => p.Id == _programId);
        store.Presets.Add(preset);
        store.SaveLibrary();
        return preset;
    }

    private void Confirm(Preset preset)
    {
        var store = new UserDataStore(_settings);
        store.Load();
        ProgramTool.MarkConfirmed(store.Settings, preset);
        store.SaveSettings();
    }

    private async Task<(int Code, string Output, string Errors)> Run(params string[] args)
    {
        var output = new StringWriter();
        var errors = new StringWriter();
        var code = await Cli.RunAsync(args, output, errors, TestContext.Current.CancellationToken, () => CliHost.Create(_settings));
        return (code, output.ToString(), errors.ToString());
    }

    private string Source(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "source");
        return path;
    }

    [Fact]
    public async Task An_unconfirmed_program_preset_is_refused_with_a_pointer_to_the_toolbar()
    {
        SavePreset();
        var source = Source("a.txt");

        var result = await Run("convert", source, "--preset", _programId, "-o", _folder);

        Assert.Equal(Cli.UsageError, result.Code);
        Assert.Contains("not been confirmed", result.Errors);
        Assert.Contains("toolbar", result.Errors);
        Assert.False(File.Exists(Path.Combine(_folder, "a.txt.out")));
    }

    [Fact]
    public async Task A_confirmed_preset_runs_the_program_and_writes_its_output()
    {
        var preset = SavePreset();
        Confirm(preset);
        var source = Source("a.txt");
        var outDir = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;

        var result = await Run("convert", source, "--preset", _programId, "-o", outDir);

        Assert.Equal(Cli.Success, result.Code);
        Assert.Contains("hello", File.ReadAllText(Path.Combine(outDir, "a.txt")));
    }

    [Fact]
    public async Task Editing_the_command_or_mode_after_confirming_requires_approval_again()
    {
        var preset = SavePreset();
        Confirm(preset);
        var source = Source("a.txt");
        var outDir = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;

        preset.Program.Arguments += " --extra";
        var (store, updated) = (new UserDataStore(_settings), preset);
        store.Load();
        store.Presets.RemoveAll(p => p.Id == _programId);
        store.Presets.Add(updated);
        store.SaveLibrary();
        var edited = await Run("convert", source, "--preset", _programId, "-o", outDir);
        Assert.Equal(Cli.UsageError, edited.Code);
        Assert.Contains("not been confirmed", edited.Errors);

        Confirm(updated);
        updated.Program.AllFiles = true;
        store.Presets.RemoveAll(p => p.Id == _programId);
        store.Presets.Add(updated);
        store.SaveLibrary();
        var modeChanged = await Run("convert", source, "--preset", _programId, "-o", outDir);
        Assert.Equal(Cli.UsageError, modeChanged.Code);
    }

    [Fact]
    public async Task Filee_watch_refuses_a_program_preset_even_after_confirming()
    {
        var preset = SavePreset();
        Confirm(preset);

        var result = await Run("watch", _folder, "--preset", _programId);

        Assert.Equal(Cli.UsageError, result.Code);
        Assert.Contains("does not run", result.Errors);
    }

    [Fact]
    public async Task A_program_without_a_full_path_is_refused_with_a_useful_message()
    {
        SavePreset(executable: "tools\\convert.exe");

        var result = await Run("convert", Source("a.txt"), "--preset", _programId);

        Assert.Equal(Cli.UsageError, result.Code);
        Assert.Contains("no full program path", result.Errors);
        Assert.DoesNotContain("toolbar", result.Errors);
    }

    [Fact]
    public async Task Accepted_formats_filter_the_inputs_and_folder_passes_the_folder_itself()
    {
        var (shell, args) = WriteCommand("hello");
        var preset = SavePreset(executable: shell, arguments: args, allFiles: true, accepts: ["xlsx", "folder"]);
        Confirm(preset);
        var folder = Directory.CreateDirectory(Path.Combine(_folder, "project")).FullName;
        var sheet = Path.Combine(folder, "report.xlsx");
        var doc = Path.Combine(folder, "note.docx");
        File.WriteAllText(sheet, "x");
        File.WriteAllText(doc, "x");
        var outDir = Directory.CreateDirectory(Path.Combine(_folder, "out")).FullName;

        // Only the accepted XLSX is passed; the DOCX is filtered out before the job starts.
        var result = await Run("convert", sheet, doc, "--preset", _programId, "-o", outDir);
        Assert.Equal(Cli.Success, result.Code);
        Assert.Contains("Converted 1 of 1 file(s).", result.Output);
        Assert.True(File.Exists(Path.Combine(outDir, "report.xlsx")));
        Assert.False(File.Exists(Path.Combine(outDir, "note.docx")));

        // With "folder" accepted, the folder path itself goes to the program instead of its contents.
        var folderOut = Directory.CreateDirectory(Path.Combine(_folder, "folder-out")).FullName;
        var folderResult = await Run("convert", folder, "--preset", _programId, "-o", folderOut);
        Assert.Equal(Cli.Success, folderResult.Code);
        Assert.True(File.Exists(Path.Combine(folderOut, "project.txt")));
    }

    [Fact]
    public async Task Unsupported_flags_are_called_out_for_a_program_preset()
    {
        var preset = SavePreset();
        Confirm(preset);
        var source = Source("a.txt");

        var result = await Run("convert", source, "--preset", _programId, "--zip", "--keep-dates");

        Assert.Equal(Cli.Success, result.Code);
        Assert.Contains("--keep-dates and --zip do not apply", result.Errors);
    }
}
