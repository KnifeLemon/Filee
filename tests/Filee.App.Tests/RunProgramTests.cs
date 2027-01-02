// "Run a program" on the app side: the confirmation step (run only after the command was approved on this
// computer), the editor's inline refusals, accepted formats, watch folders, and the donut's sources and slices.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.ViewModels.Pages;
using Filee.App.Views;
using Filee.App.Views.Pages;
using Filee.Core.Conversion;
using Filee.Core.Formats;
using Filee.Core.Localization;
using Filee.Core.Platform;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Core.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Filee.App.Tests;

public class RunProgramTests
{
    private static string ProgramPath => Path.Combine(Path.GetTempPath(), "filee-programs", "convert.exe");

    private static Preset RunProgramPreset(string? executable = null, string arguments = "{input} -o {output}") =>
        new()
        {
            Id = "test-run-program",
            Name = "Run a program",
            Kind = PresetKind.RunProgram,
            TargetFormat = "txt",
            Program = new ProgramOptions { Executable = executable ?? ProgramPath, Arguments = arguments },
        };

    private static ConversionService Service(string dir) =>
        new(new JobQueue(new ConverterCatalog([])), new UserDataStore(dir), AppHost.Get<ILocalizer>(),
            AppHost.Get<IPlatformServices>(), new WebDownloader());

    private static string TempDir() => Directory.CreateTempSubdirectory("filee-runprogram-").FullName;

    // ───────── Confirmation ─────────

    [AvaloniaFact]
    public void A_preset_runs_only_after_its_command_was_confirmed()
    {
        TestServices.EnsureInitialized("en");
        var dir = TempDir();
        try
        {
            var service = Service(dir);
            var preset = RunProgramPreset();

            Assert.False(service.ProgramConfirmed(preset));
            service.ConfirmProgram(preset);
            Assert.True(service.ProgramConfirmed(preset));

            // A changed command (or mode) is a different command: it asks again.
            preset.Program.Arguments = "{input} --fast -o {output}";
            Assert.False(service.ProgramConfirmed(preset));
            preset.Program.Arguments = "{input} -o {output}";
            preset.Program.AllFiles = true;
            Assert.False(service.ProgramConfirmed(preset));
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void An_empty_or_unreadable_program_is_never_confirmed_and_start_refuses_with_a_clear_message()
    {
        TestServices.EnsureInitialized("en");
        var dir = TempDir();
        try
        {
            var service = Service(dir);
            var preset = RunProgramPreset(executable: "");
            Assert.False(service.ProgramConfirmed(preset));
            service.ConfirmProgram(preset); // must not throw
            Assert.False(service.ProgramConfirmed(preset));

            var source = Path.Combine(dir, "a.txt");
            File.WriteAllText(source, "a");
            Assert.Null(service.Start([source], preset));
            Assert.Equal(AppHost.Get<ILocalizer>()["error.program_not_absolute"], service.LastRefusalText);

            preset.Program.Executable = Path.Combine(dir, "bad\0name.exe");
            Assert.Null(service.Start([source], preset));
            Assert.Equal(AppHost.Get<ILocalizer>()["error.program_not_absolute"], service.LastRefusalText);

            preset.Program.Executable = ProgramPath;
            Assert.Null(service.Start([source], preset));
            Assert.Equal(AppHost.Get<ILocalizer>()["error.program_not_confirmed"], service.LastRefusalText);
        }
        finally { Directory.Delete(dir, true); }
    }

    [AvaloniaFact]
    public void The_confirmation_text_cuts_a_long_file_list_to_five_paths_and_keeps_output_placeholders_visible()
    {
        TestServices.EnsureInitialized("en");
        var dir = TempDir();
        try
        {
            var service = Service(dir);
            var preset = RunProgramPreset(arguments: "{inputs} -o {output} --dir {outputDir}");
            var files = Enumerable.Range(1, 7).Select(i => $"C:\\drop\\file {i}.jpg").ToList();

            var text = service.ProgramConfirmText(preset, files);

            Assert.Contains("file 1.jpg", text);
            Assert.Contains("file 5.jpg", text);
            Assert.DoesNotContain("file 6.jpg", text);
            Assert.DoesNotContain("file 7.jpg", text);
            Assert.Contains("{output}", text);
            Assert.Contains("{outputDir}", text);
            var more = AppHost.Get<ILocalizer>().Format("confirm.program_more", 2);
            Assert.Contains(more, text);

            // The common one- to three-file drop keeps every path in one readable command, without the cut line.
            var shortText = service.ProgramConfirmText(preset, files.Take(3).ToList());
            Assert.Contains("file 3.jpg", shortText);
            Assert.DoesNotContain(more, shortText);
        }
        finally { Directory.Delete(dir, true); }
    }

    // ───────── The editor ─────────

    private static PresetEditorViewModel Editor(Preset preset) =>
        new(preset, AppHost.Get<ILocalizer>());

    [AvaloniaFact]
    public void The_editor_refuses_an_empty_program()
    {
        TestServices.EnsureInitialized("en");
        var editor = Editor(RunProgramPreset());
        editor.ProgramExecutable = "   ";

        Assert.False(editor.Apply());
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.program_need_program"], editor.ProgramExecutableError);
    }

    [AvaloniaFact]
    public void The_editor_refuses_a_relative_program()
    {
        TestServices.EnsureInitialized("en");
        var editor = Editor(RunProgramPreset());
        editor.ProgramExecutable = Path.Combine("tools", "convert.exe");

        Assert.False(editor.Apply());
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.program_need_absolute"], editor.ProgramExecutableError);
    }

    [AvaloniaFact]
    public void The_editor_refuses_inputs_glued_into_a_longer_argument()
    {
        TestServices.EnsureInitialized("en");
        var editor = Editor(RunProgramPreset());
        editor.ProgramArguments = "--files={inputs}";

        Assert.False(editor.Apply());
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.program_inputs_alone"], editor.ProgramArgumentsError);

        // Standing alone it is fine again.
        editor.ProgramArguments = "--in {inputs}";
        Assert.Null(editor.ProgramArgumentsError);
    }

    [AvaloniaFact]
    public void The_editor_refuses_an_output_extension_with_other_characters()
    {
        TestServices.EnsureInitialized("en");
        var editor = Editor(RunProgramPreset());
        editor.ProgramOutputExt = "a/b";

        Assert.False(editor.Apply());
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.program_bad_ext"], editor.ProgramOutputExtError);

        // Letters, digits and empty are fine; empty round-trips as empty, not "*".
        editor.ProgramOutputExt = "txt";
        Assert.Null(editor.ProgramOutputExtError);
        editor.ProgramOutputExt = "";
        var keepSource = RunProgramPreset();
        var keepEditor = Editor(keepSource);
        keepEditor.ProgramOutputExt = "";
        Assert.True(keepEditor.Apply());
        Assert.Equal("*", keepSource.TargetFormat);
        Assert.Equal("", Editor(keepSource).ProgramOutputExt);
    }

    [AvaloniaFact]
    public void The_accepted_formats_field_round_trips_through_extensions_and_folder()
    {
        TestServices.EnsureInitialized("en");
        var preset = RunProgramPreset();
        var editor = Editor(preset);
        editor.ProgramAccepts = " .XLSX, docx, , Folder ";

        Assert.Null(editor.ProgramAcceptsError);
        Assert.True(editor.Apply());

        Assert.Equal(["xlsx", "docx", "folder"], preset.Program.Accepts);
        Assert.False(preset.Program.AcceptsEverything);
        Assert.True(preset.Program.AcceptsFolders);
        Assert.True(BuiltInData.AcceptsFolders(preset));

        // Editing the saved preset shows the list again, and emptying it takes every file.
        var reopened = Editor(preset);
        Assert.Equal("xlsx, docx, folder", reopened.ProgramAccepts);
        reopened.ProgramAccepts = "";
        Assert.True(reopened.Apply());
        Assert.True(preset.Program.AcceptsEverything);
    }

    [AvaloniaFact]
    public void The_editor_refuses_an_unknown_accepted_format()
    {
        TestServices.EnsureInitialized("en");
        var editor = Editor(RunProgramPreset());
        editor.ProgramAccepts = "xlsx, jpeg, not-a-format";

        Assert.False(editor.Apply());
        Assert.Equal(AppHost.Get<ILocalizer>()["presets.program_bad_accepts"], editor.ProgramAcceptsError);
    }

    [AvaloniaFact]
    public void A_valid_run_program_preset_applies()
    {
        TestServices.EnsureInitialized("en");
        var preset = RunProgramPreset();
        var editor = Editor(preset);

        Assert.True(editor.Apply());
        Assert.Equal(ProgramPath, preset.Program.Executable);
    }

    // ───────── Donut sources and availability ─────────

    [AvaloniaFact]
    public void Folder_is_passed_as_a_path_only_when_accepted_and_formats_filter_the_drop()
    {
        TestServices.EnsureInitialized("en");
        var dir = Directory.CreateTempSubdirectory("filee-runprogram-").FullName;
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(dir, "project")).FullName;
            var sheet = Path.Combine(folder, "report.xlsx");
            var doc = Path.Combine(folder, "note.docx");
            File.WriteAllText(sheet, "x");
            File.WriteAllText(doc, "x");

            var preset = RunProgramPreset();
            preset.Program.Accepts = ["xlsx"];
            Assert.Equal([sheet], RadialController.SourcesFor(preset, [folder, sheet, doc]));

            preset.Program.Accepts = ["xlsx", "folder"];
            Assert.Equal([folder, sheet], RadialController.SourcesFor(preset, [folder, sheet, doc]));

            var availability = AppHost.Get<PresetAvailability>();
            Assert.Null(availability.Check(preset, [FormatRegistry.FindById("folder")!, FormatRegistry.FindById("xlsx")!], [folder, sheet]));
            Assert.NotNull(availability.Check(preset, [FormatRegistry.FindById("docx")!], [doc]));
        }
        finally { Directory.Delete(dir, true); }
    }

    // ───────── Visual evidence ─────────

    private static void Pump()
    {
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    [AvaloniaFact]
    public void The_program_editor_card_and_toolbar_button_render()
    {
        TestServices.EnsureInitialized("en");
        var preset = RunProgramPreset(arguments: "{inputs} -o {output}");
        preset.Program.Accepts = ["xlsx", "folder"];
        var vm = Editor(preset);
        var view = new PresetEditorView { DataContext = vm, Width = 480 };
        var window = new Window { Content = view, Width = 520, Height = 920, CanResize = false };
        window.Show();
        Pump();
        try
        {
            Assert.True(vm.ShowProgram);
            Assert.False(vm.ShowTarget || vm.ShowKeepDates || vm.ShowReplaceOriginal || vm.ShowZipResult);
            Assert.NotNull(view.FindControl<Border>("ProgramCard"));
            using (var frame = window.CaptureRenderedFrame())
            {
                Assert.NotNull(frame);
                using var stream = File.Create(TestServices.ScreenshotPath("issue-966-program-editor.png"));
                frame.Save(stream, new PngBitmapEncoderOptions());
            }
        }
        finally { window.Close(); }

        using var toolbarVm = new ToolbarPageViewModel(AppHost.Get<UserDataStore>(), AppHost.Get<ILocalizer>(),
            AppHost.Get<WindowService>(), AppHost.Get<PresetAvailability>(), AppHost.Get<ConverterCatalog>(),
            NullLogger<ToolbarPageViewModel>.Instance);
        var toolbar = new ToolbarPage { DataContext = toolbarVm };
        var toolbarWindow = new Window { Content = toolbar, Width = 1100, Height = 800 };
        toolbarWindow.Show();
        Pump();
        try
        {
            var button = toolbar.FindControl<Button>("NewRunProgramButton")!;
            Assert.Equal(AppHost.Get<ILocalizer>()["preset.run_program"], button.Content);
            Assert.NotNull(button.GetValue(Avalonia.Controls.ToolTip.TipProperty));
            button.BringIntoView();
            Pump();
            using (var frame = toolbarWindow.CaptureRenderedFrame())
            {
                Assert.NotNull(frame);
                using var stream = File.Create(TestServices.ScreenshotPath("issue-966-toolbar-button.png"));
                frame.Save(stream, new PngBitmapEncoderOptions());
            }
        }
        finally { toolbarWindow.Close(); }
    }

    // ───────── Watch folders ─────────

    [AvaloniaFact]
    public void Watch_folders_do_not_offer_a_run_program_preset()
    {
        TestServices.EnsureInitialized("en");
        var store = AppHost.Get<UserDataStore>();
        var preset = RunProgramPreset();
        store.Presets.Add(preset);
        try
        {
            var page = ActivatorUtilities.CreateInstance<WatchFoldersPageViewModel>(AppHost.Services);
            Assert.DoesNotContain(page.Presets, c => c.Value == preset.Id);
            // The page's own filter is the seam; FindConversion alone is not enough to keep it out.
            Assert.NotNull(store.FindConversion(preset.Id));
        }
        finally
        {
            store.Presets.Remove(preset);
        }
    }
}
