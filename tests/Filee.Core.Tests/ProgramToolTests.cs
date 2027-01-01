// "Run a program": the command line of a preset — the argument template with its placeholders expanded,
// what asks for the output path, and the hash the confirmation step of an imported preset goes by.

using Filee.Core.Presets;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ProgramToolTests
{
    private static string TempPath(params string[] parts) => Path.Combine([Path.GetTempPath(), .. parts]);
    private static string Program(string name = "convert.exe") => TempPath("filee-programs", name);

    // ───────── BuildArguments ─────────

    [Fact]
    public void An_empty_template_gives_no_arguments()
    {
        Assert.Equal([], ProgramTool.BuildArguments("", [TempPath("a.jpg")], null));
        Assert.Equal([], ProgramTool.BuildArguments(null, [TempPath("a.jpg")], null));
    }

    [Fact]
    public void Plain_words_become_one_argument_each_and_quotes_group()
    {
        Assert.Equal(["--fast", "-o", "out.txt"], ProgramTool.BuildArguments("--fast -o out.txt", [], null));
        Assert.Equal(["--title", "my file"], ProgramTool.BuildArguments("--title \"my file\"", [], null));
        // Quotes inside the grouped text are not re-split, and spaces inside quotes survive.
        Assert.Equal(["a b  c"], ProgramTool.BuildArguments("\"a b  c\"", [], null));
    }

    [Fact]
    public void A_path_with_spaces_or_non_ascii_letters_stays_one_argument()
    {
        var spaced = TempPath("my dir", "my file.jpg");
        var unicode = TempPath("가나다", "файл.jpg");
        Assert.Equal([spaced], ProgramTool.BuildArguments("{input}", [spaced], null));
        Assert.Equal([unicode], ProgramTool.BuildArguments("{input}", [unicode], null));
    }

    [Fact]
    public void Inputs_expands_to_one_argument_per_path()
    {
        var inputs = new[] { TempPath("a.jpg"), TempPath("b.jpg"), TempPath("c.jpg") };
        Assert.Equal(inputs, ProgramTool.BuildArguments("{inputs}", inputs, null));
        // Mixed with other words: the placeholder expands where it stands, in order.
        Assert.Equal(["--in", inputs[0], inputs[1], "--out", "x.zip"],
            ProgramTool.BuildArguments("--in {inputs} --out x.zip", inputs[..2], null));
    }

    [Fact]
    public void Input_name_ext_and_dir_expand_from_the_first_file()
    {
        var first = TempPath("my dir", "photo.JPG");
        var args = ProgramTool.BuildArguments("{dir} {name} {ext} {input}", [first], null);
        Assert.Equal([Path.GetDirectoryName(Path.GetFullPath(first))!, "photo", "JPG", first], args);
    }

    [Fact]
    public void Placeholders_expand_inside_one_argument_without_splitting_it()
    {
        var first = TempPath("my dir", "photo.jpg");
        Assert.Equal(["--in=" + first], ProgramTool.BuildArguments("--in={input}", [first], null));
        Assert.Equal(["photo_out.png"], ProgramTool.BuildArguments("{name}_out.png", [first], null));
    }

    [Fact]
    public void Output_and_outputDir_expand_to_the_path_and_its_folder()
    {
        var output = TempPath("out", "photo.png");
        Assert.Equal([output], ProgramTool.BuildArguments("{output}", [TempPath("d", "photo.jpg")], output));
        Assert.Equal([Path.GetDirectoryName(Path.GetFullPath(output))!],
            ProgramTool.BuildArguments("{outputDir}", [TempPath("d", "photo.jpg")], output));
        // Without an output (a program that makes its own files) they expand to empty arguments.
        Assert.Equal([""], ProgramTool.BuildArguments("{output}", [TempPath("d", "photo.jpg")], null));
        Assert.Equal([""], ProgramTool.BuildArguments("{outputDir}", [TempPath("d", "photo.jpg")], null));
    }

    [Fact]
    public void PreviewArguments_keeps_output_placeholders_visible()
    {
        var preview = ProgramTool.PreviewArguments("{input} -o {output} --dir {outputDir}", [TempPath("a.jpg")]);
        Assert.Equal([TempPath("a.jpg"), "-o", "{output}", "--dir", "{outputDir}"], preview);
    }

    [Fact]
    public void Placeholders_are_matched_without_case()
    {
        var first = TempPath("d", "photo.jpg");
        Assert.Equal([first], ProgramTool.BuildArguments("{INPUT}", [first], null));
        Assert.Equal([first, first], ProgramTool.BuildArguments("{Inputs} {inputs}", [first], null));
    }

    [Fact]
    public void The_expansion_runs_in_one_pass_so_a_path_bearing_a_placeholder_stays_as_typed()
    {
        // A file literally named "{name}.jpg" is never expanded again: one pass over the token, not a loop.
        var first = TempPath("d", "{name}.jpg");
        Assert.Equal(["{name}", "-o", "{name}.png"], ProgramTool.BuildArguments("{name} -o {name}.png", [first], null));
        Assert.Equal(["--in=" + TempPath("d", "{input}.jpg")],
            ProgramTool.BuildArguments("--in={input}", [TempPath("d", "{input}.jpg")], null));
        // Even {output} text a path brings in is not expanded a second time.
        Assert.Equal([TempPath("d", "{output}.jpg")],
            ProgramTool.BuildArguments("{input}", [TempPath("d", "{output}.jpg")], TempPath("out", "x.png")));
    }

    // ───────── InputsAlone ─────────

    [Fact]
    public void InputsAlone_only_accepts_inputs_standing_as_its_own_argument()
    {
        Assert.True(ProgramTool.InputsAlone(null));
        Assert.True(ProgramTool.InputsAlone(""));
        Assert.True(ProgramTool.InputsAlone("{inputs}"));
        Assert.True(ProgramTool.InputsAlone("--in {inputs} --out x.zip"));
        Assert.True(ProgramTool.InputsAlone("\"{inputs}\"")); // the quotes only group the argument, they fall away
        Assert.False(ProgramTool.InputsAlone("--files={inputs}"));
        Assert.False(ProgramTool.InputsAlone("{inputs},")); // no separator suits every program: refuse, don't guess
    }

    [Fact]
    public void BuildArguments_refuses_inputs_inside_a_longer_argument()
    {
        Assert.Throws<ArgumentException>(() => ProgramTool.BuildArguments("--files={inputs}", [TempPath("a.jpg")], null));
        Assert.Equal([TempPath("a.jpg"), TempPath("b.jpg")],
            ProgramTool.BuildArguments("\"{inputs}\"", [TempPath("a.jpg"), TempPath("b.jpg")], null));
    }

    // ───────── ReferencesOutput ─────────

    [Fact]
    public void ReferencesOutput_says_which_templates_ask_for_the_output()
    {
        Assert.True(ProgramTool.ReferencesOutput("-o {output}"));
        Assert.True(ProgramTool.ReferencesOutput("--out-dir {outputDir}"));
        Assert.True(ProgramTool.ReferencesOutput("{OUTPUT}")); // without case
        Assert.False(ProgramTool.ReferencesOutput("{input} {inputs} {name}"));
        Assert.False(ProgramTool.ReferencesOutput(""));
        Assert.False(ProgramTool.ReferencesOutput(null));
    }

    // ───────── CommandHash ─────────

    [Fact]
    public void CommandHash_differs_for_a_different_program_or_command()
    {
        var a = ProgramTool.CommandHash(Program(), "{input}", allFiles: false);
        var b = ProgramTool.CommandHash(Program("other.exe"), "{input}", allFiles: false);
        var c = ProgramTool.CommandHash(Program(), "{input} --fast", allFiles: false);
        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
        Assert.NotEqual(b, c);
    }

    [Fact]
    public void CommandHash_is_stable_and_ignores_case_of_the_program_path_only_where_the_os_does()
    {
        var a = ProgramTool.CommandHash(Program(), " {input} ", allFiles: false);
        Assert.Equal(64, a.Length); // SHA-256 as hex
        Assert.Equal(a, ProgramTool.CommandHash(Program(), " {input} ", allFiles: false));
        var upper = ProgramTool.CommandHash(TempPath("Tool"), "{input}", allFiles: false);
        var lower = ProgramTool.CommandHash(TempPath("tool"), "{input}", allFiles: false);
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            Assert.Equal(upper, lower);
        else
            Assert.NotEqual(upper, lower);
    }

    [Fact]
    public void CommandHash_differs_when_the_mode_differs()
    {
        Assert.NotEqual(ProgramTool.CommandHash(Program(), "{inputs}", allFiles: true),
            ProgramTool.CommandHash(Program(), "{inputs}", allFiles: false));
    }

    [Fact]
    public void CommandHash_is_empty_for_an_empty_relative_or_unreadable_program()
    {
        Assert.Equal("", ProgramTool.CommandHash("", "{input}", allFiles: false));
        Assert.Equal("", ProgramTool.CommandHash("   ", "{input}", allFiles: false));
        Assert.Equal("", ProgramTool.CommandHash(null, "{input}", allFiles: false));
        Assert.Equal("", ProgramTool.CommandHash("tools\\convert.exe", "{input}", allFiles: false));
        Assert.Equal("", ProgramTool.CommandHash(TempPath("bad\0name.exe"), "{input}", allFiles: false));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("", ProgramTool.CommandHash("C:calc.exe", "{input}", allFiles: false));
            Assert.Equal("", ProgramTool.CommandHash("\\Tools\\x.exe", "{input}", allFiles: false));
        }
    }

    // ───────── IsConfirmed / MarkConfirmed ─────────

    [Fact]
    public void An_empty_program_is_never_confirmed_and_marking_it_does_not_throw()
    {
        var settings = new AppSettings();
        var preset = new Preset { Id = "run-x", Program = new ProgramOptions { Executable = "", Arguments = "{input}" } };
        Assert.False(ProgramTool.IsConfirmed(settings, preset));
        ProgramTool.MarkConfirmed(settings, preset);
        Assert.False(ProgramTool.IsConfirmed(settings, preset));
        preset.Program.Executable = Program();
        ProgramTool.MarkConfirmed(settings, preset);
        Assert.True(ProgramTool.IsConfirmed(settings, preset));
        preset.Program.Arguments = "{input} --fast";
        Assert.False(ProgramTool.IsConfirmed(settings, preset));
    }

    // ───────── CommandLineLength ─────────

    [Fact]
    public void CommandLineLength_grows_with_the_arguments()
    {
        var none = ProgramTool.CommandLineLength(Program(), []);
        var one = ProgramTool.CommandLineLength(Program(), ["a b"]);
        var three = ProgramTool.CommandLineLength(Program(), ["a b", "c", "dddddddddd"]);
        Assert.True(one > none);
        Assert.True(three > one);
        // The program is always quoted, the terminating null is counted, and "a b" is quoted.
        Assert.Equal(none + 1 + 5, one);
    }

    // ───────── Validation, accepts and source selection ─────────

    [Fact]
    public void IsValidOutputExtension_refuses_path_separators_and_allows_same_as_source()
    {
        Assert.True(ProgramTool.IsValidOutputExtension(""));
        Assert.True(ProgramTool.IsValidOutputExtension("*"));
        Assert.True(ProgramTool.IsValidOutputExtension("pdf"));
        Assert.True(ProgramTool.IsValidOutputExtension(".txt"));
        Assert.False(ProgramTool.IsValidOutputExtension("..\\evil"));
        Assert.False(ProgramTool.IsValidOutputExtension("a/b"));
        Assert.False(ProgramTool.IsValidOutputExtension("tar.gz"));
    }

    [Fact]
    public void NormalizeAccept_resolves_ids_extensions_and_folder()
    {
        Assert.Equal("jpg", ProgramTool.NormalizeAccept(".jpeg"));
        Assert.Equal("xlsx", ProgramTool.NormalizeAccept("XLSX"));
        Assert.Equal("folder", ProgramTool.NormalizeAccept("Folder"));
        Assert.Null(ProgramTool.NormalizeAccept("not-a-format"));
        Assert.Null(ProgramTool.NormalizeAccept(""));
    }

    [Fact]
    public void SelectSources_filters_by_accepted_formats_and_folder_choice()
    {
        var folder = TempPath("select-sources", "project");
        Directory.CreateDirectory(folder);
        var sheet = Path.Combine(folder, "report.xlsx");
        var doc = Path.Combine(folder, "note.docx");
        File.WriteAllText(sheet, "x");
        File.WriteAllText(doc, "x");
        var sources = new[] { folder, sheet, doc };
        var preset = new Preset { Kind = PresetKind.RunProgram, Program = { Accepts = ["xlsx"] } };
        Assert.Equal([sheet], ProgramTool.SelectSources(preset, sources));

        preset.Program.Accepts = ["xlsx", "folder"];
        Assert.Equal([folder, sheet], ProgramTool.SelectSources(preset, sources));

        preset.Program.Accepts = [];
        Assert.Equal([sheet, doc], ProgramTool.SelectSources(preset, sources));
    }
}
