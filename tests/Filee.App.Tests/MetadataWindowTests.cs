// The Metadata window: every field grouped (Location first, File last), searchable, lists one entry per line; with
// ExifTool, for a kind of file it writes, a value is edited, removed and put back, fields are added, Remove location /
// Remove everything clear many at once, and Save starts a conversion carrying exactly what changed; for a kind of file
// it doesn't write, every field is read-only and the window says why; without it no field is read, whatever the file
// holds, and it is offered, with Remove location and Remove everything for the pictures Filee cleans itself. The keys, the names a screen reader says, the summary of files that failed, the texts in
// every language. ExifTool is a stand-in here.

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Filee.App.Services;
using Filee.App.ViewModels;
using Filee.App.Views;
using Filee.Core.Localization;
using Filee.Core.Presets;
using Filee.Core.Settings;
using Filee.Engines.Metadata;

namespace Filee.App.Tests;

public sealed class MetadataWindowTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("filee-metadata-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
    }

    private static readonly MetadataField[] Photo =
    [
        new("File", "File", "FileType", "JPEG", false),
        new("File", "System", "FileName", "photo.jpg", false),
        new("EXIF", "IFD0", "Make", "Apple", true),
        new("EXIF", "IFD0", "Model", "iPhone 15 Pro", true),
        new("EXIF", "IFD0", "Orientation", "Rotate 90 CW", true),
        new("EXIF", "IFD0", "Software", "iOS 26.6", true),
        new("EXIF", "ExifIFD", "DateTimeOriginal", "2026:08:12 18:42:10", true),
        new("EXIF", "ExifIFD", "ExifImageWidth", "4032", false),
        new("EXIF", "GPS", "GPSLatitude", "45 deg 30' 6.12\" N", true),
        new("EXIF", "GPS", "GPSLongitude", "73 deg 34' 2.28\" W", true),
        new("XMP", "XMP-dc", "Title", "Old Port at sunset", true),
        new("XMP", "XMP-dc", "Creator", ["Smith, John", "Kim"], true, true),
        new("XMP", "XMP-photoshop", "City", "Montréal", true),
        new("XMP", "XMP-tiff", "Orientation", "Rotate 90 CW", true),
        new("QuickTime", "UserData", "LocationInformation", "Lat=45.5", true),
        new("IPTC", "IPTC", "Keywords", ["harbour", "summer"], true, true),
        new("Composite", "Composite", "GPSPosition", "45 deg …", false),
    ];

    private sealed class FakeExifTool
    {
        public bool Installed { get; set; } = true;

        /// <summary>ExifTool fails on every file.</summary>
        public bool Fails { get; set; }

        /// <summary>Files ExifTool can't read.</summary>
        public HashSet<string> Unreadable { get; } = [];

        /// <summary>What Filee sees in every file itself; null: it can't read one.</summary>
        public MetadataLook? Looks { get; init; }

        /// <summary>The fields Filee reads itself; null: it can't read one.</summary>
        public OwnFields? Own { get; init; }

        public MetadataEngines Engines => new()
        {
            Locate = () => Installed ? "/fake/exiftool" : null,
            Read = (_, path, _) => Fails || Unreadable.Contains(Path.GetFileName(path))
                ? Task.FromException<IReadOnlyList<MetadataField>>(new IOException("bad file"))
                : Task.FromResult<IReadOnlyList<MetadataField>>(Photo),
            Look = (_, _) => Looks is { } look ? Task.FromResult(look) : Task.FromException<MetadataLook>(new IOException("no picture")),
            ReadOwn = (_, _) => Own is { } own ? Task.FromResult(own) : Task.FromException<OwnFields>(new IOException("no picture")),
        };
    }

    private static Preset Tool()
    {
        TestServices.EnsureInitialized("en");
        var tool = AppHost.Get<UserDataStore>().FindPreset(BuiltInData.MetadataId) ?? BuiltInData.MetadataPresets().Single();
        tool.Output.ReplaceOriginal = false;
        return tool;
    }

    private List<string> Files(params string[] names) => [.. names.Select(name =>
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllText(path, "x");
        return path;
    })];

    private (MetadataViewModel Vm, FakeExifTool ExifTool, List<(string Path, Preset Conversion)> Exported) Create(int files = 1, bool installed = true,
        string extension = "jpg", Action<string, Preset>? export = null)
    {
        var tool = Tool();
        var exifTool = new FakeExifTool { Installed = installed };
        var exported = new List<(string, Preset)>();
        var vm = new MetadataViewModel(Files([.. Enumerable.Range(1, files).Select(i => $"photo{i}.{extension}")]), tool, AppHost.Get<ILocalizer>(),
            AppHost.Get<UserDataStore>(), exifTool.Engines, export ?? ((path, conversion) => exported.Add((path, conversion))));
        Wait(() => !vm.IsBusy && (vm.Groups.Count > 0 || !installed));
        return (vm, exifTool, exported);
    }

    private (MetadataWindow Window, MetadataViewModel Vm, List<(string Path, Preset Conversion)> Exported) Open(int files = 1, bool installed = true,
        string extension = "jpg", Avalonia.Media.FlowDirection direction = Avalonia.Media.FlowDirection.LeftToRight)
    {
        var (vm, _, exported) = Create(files, installed, extension);
        return (Shown(vm, direction), vm, exported);
    }

    private static MetadataWindow Shown(MetadataViewModel vm, Avalonia.Media.FlowDirection direction = Avalonia.Media.FlowDirection.LeftToRight)
    {
        var window = new MetadataWindow { DataContext = vm, Width = 760, Height = 820, FlowDirection = direction };
        window.Show();
        RenderTests.Pump();
        return window;
    }

    private static void Wait(Func<bool> done, int seconds = 5)
    {
        for (var i = 0; i < seconds * 200 && !done(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.True(done());
    }

    /// <summary>A key pressed and let go, as on a keyboard.</summary>
    private static void Key(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        window.KeyPress(key, modifiers, PhysicalKey.None, null);
        if (window.IsVisible)
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static MetadataRowViewModel Row(MetadataViewModel vm, string key) =>
        vm.Groups.SelectMany(g => g.Rows).Single(r => r.Field.Key == key);

    private static Button ValueButton(Window window, string key) =>
        window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("value") && b.DataContext is MetadataRowViewModel row
                                                                   && row.Field.Key == key && b.IsEffectivelyVisible);

    private static object? Focused(Window window) => window.FocusManager?.GetFocusedElement();

    [AvaloniaFact]
    public void Fields_are_grouped_with_location_first_and_file_last_and_worked_out_ones_left_out()
    {
        var (vm, _, _) = Create();
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal(loc["metadata.group.location"], vm.Groups[0].Title);
        Assert.Equal(loc["metadata.location_warning"], vm.Groups[0].Warning);
        Assert.Equal(loc["metadata.group.file"], vm.Groups[^1].Title);
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Group is "Composite" or "System");
        // IPTC's own fields come as a group of their own, a list one entry per line.
        var keywords = Row(vm, "IPTC:Keywords");
        Assert.Equal((true, "harbour\nsummer"), (keywords.IsList, keywords.Value));
        Assert.Contains(vm.Groups, g => g.Title == loc["metadata.group.keywords"] && g.Origin == "IPTC");
        // The named groups in their own order, the others in the file's (not UserData, XMP-photoshop, XMP-tiff).
        Assert.Equal(["GPS", "IFD0", "ExifIFD", "XMP-dc", "IPTC", "XMP-photoshop", "XMP-tiff", "UserData", "File"], vm.Groups.Select(g => g.Raw));
        Assert.Equal("Date Time Original", MetadataViewModel.LabelOf("DateTimeOriginal"));
        Assert.Equal("GPS Latitude", MetadataViewModel.LabelOf("GPSLatitude"));
        // What the file decides shows a lock while the rest can be edited.
        Assert.True(Row(vm, "ExifIFD:ExifImageWidth").ShowsLock);
        Assert.False(Row(vm, "ExifIFD:ExifImageWidth").CanEdit);

        vm.SearchText = "iphone";
        Assert.Equal(["IFD0:Model"], vm.Groups.SelectMany(g => g.Rows).Select(r => r.Field.Key));
        vm.SearchText = "nothing like it";
        Assert.True(vm.IsEmpty);
    }

    [AvaloniaFact]
    public async Task Save_starts_a_conversion_with_exactly_what_changed_and_opens_the_next_file()
    {
        var (vm, _, exported) = Create(files: 2);
        var tool = Tool();
        Assert.Equal("Save & next", vm.SaveText);
        Assert.False(vm.SaveCommand.CanExecute(null));

        var model = Row(vm, "IFD0:Model");
        model.EditCommand.Execute(null);
        model.Value = "iPhone 16";
        model.CommitCommand.Execute(null);
        Row(vm, "IFD0:Software").RemoveCommand.Execute(null);
        // A list keeps its entries whole: "Lee, Ann" is one creator.
        var creator = Row(vm, "XMP-dc:Creator");
        creator.EditCommand.Execute(null);
        creator.Value = "Smith, John\nKim\n\nLee, Ann";
        creator.CommitCommand.Execute(null);
        vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
        var rights = vm.Groups.SelectMany(g => g.Rows).Single(r => r.Field.Key == "XMP-dc:Rights");
        rights.Value = "© 2026 Alex Kim";
        rights.CommitCommand.Execute(null);
        Assert.Equal(4, vm.ChangeCount);
        Assert.Equal("4 changes", vm.ChangesText);

        await vm.SaveCommand.ExecuteAsync(null);

        var (path, conversion) = Assert.Single(exported);
        Assert.Equal("photo1.jpg", Path.GetFileName(path));
        Assert.Equal((PresetKind.Convert, BuiltInData.SameAsSource, "{name}_metadata", false),
            (conversion.Kind, conversion.TargetFormat, conversion.Output.FileNamePattern, conversion.Output.ReplaceOriginal));
        var edits = conversion.Metadata!;
        Assert.Equal(["iPhone 16"], edits.Set["IFD0:Model"]);
        Assert.Equal(["Smith, John", "Kim", "Lee, Ann"], edits.Set["XMP-dc:Creator"]);
        Assert.Equal(["© 2026 Alex Kim"], edits.Set["XMP-dc:Rights"]);
        Assert.Equal(["IFD0:Software"], edits.Remove);
        Assert.Equal(3, edits.Set.Count);
        Assert.False(edits.RemoveLocation || edits.RemoveAll);
        Assert.True(tool.IsMetadataTool);
        // The next file, as it is.
        Wait(() => vm.CurrentIndex == 1 && !vm.IsBusy);
        Assert.Equal(0, vm.ChangeCount);
        Assert.Equal("Save copy", vm.SaveText);
    }

    [AvaloniaFact]
    public void Putting_a_field_back_and_removing_it_again_is_Remove_everything_again_and_an_orientation_removed_goes()
    {
        var (vm, _, _) = Create();

        vm.RemoveAllCommand.Execute(null);
        Assert.True(vm.Changes().RemoveAll);
        var make = Row(vm, "IFD0:Make");
        make.UndoCommand.Execute(null);
        Assert.False(vm.Changes().RemoveAll);
        make.RemoveCommand.Execute(null);
        // The screen is as it was, and so is what happens: not field by field, which would leave the thumbnail.
        Assert.True(vm.Changes() is { RemoveAll: true, Remove.Count: 0 });

        Row(vm, "IFD0:Orientation").RemoveCommand.Execute(null);
        Assert.True(vm.Changes() is { RemoveAll: true, Remove: ["IFD0:Orientation"] });
    }

    [AvaloniaFact]
    public void A_place_in_the_maker_notes_is_named_as_staying_and_the_notice_follows_the_language()
    {
        var engines = new MetadataEngines
        {
            Locate = () => "/fake/exiftool",
            Read = (_, _, _) => Task.FromResult<IReadOnlyList<MetadataField>>(
                [new("EXIF", "GPS", "GPSLatitude", "45", true), new("MakerNotes", "Panasonic", "City", "Venice", false), new("MakerNotes", "Sony", "FocusLocation", "1", false)]),
        };
        var vm = new MetadataViewModel(Files("trip.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal(loc.Format("metadata.location_kept", "City"), vm.LocationNotice);
        var window = new MetadataWindow { DataContext = vm };
        window.Show();
        RenderTests.Pump();
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == vm.LocationNotice);

        var languages = AppHost.Get<LocalizationService>();
        languages.SetLanguage("ko");
        try
        {
            Assert.Equal(loc.Format("metadata.location_kept", "City"), vm.LocationNotice);
            Assert.Contains("위치 지우기", vm.LocationNotice, StringComparison.Ordinal);
            RenderTests.Pump();
            Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.IsEffectivelyVisible && text.Text == vm.LocationNotice);
        }
        finally
        {
            languages.SetLanguage("en");
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("ride.mp4", true)]
    [InlineData("ride.mov", true)]
    [InlineData("photo.jpg", false)]
    [InlineData("still.heic", false)]
    public void A_video_says_its_tracks_can_hold_location_that_isnt_shown(string name, bool video)
    {
        var engines = new MetadataEngines
        {
            Locate = () => "/fake/exiftool",
            Read = (_, _, _) => Task.FromResult<IReadOnlyList<MetadataField>>([new("EXIF", "IFD0", "Make", "Acme", true)]),
        };
        var vm = new MetadataViewModel(Files(name), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);

        Assert.Equal(video ? AppHost.Get<ILocalizer>()["metadata.location_tracks"] : "", vm.LocationNotice);
    }

    [AvaloniaFact]
    public void What_cant_be_saved_here_has_no_location_notice()
    {
        var harness = new FakeExifTool { Installed = false };
        var vm = new MetadataViewModel(Files("ride.mp4"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), harness.Engines, (_, _) => { });
        Wait(() => !vm.IsBusy);

        Assert.False(vm.CanEdit);
        Assert.Equal("", vm.LocationNotice);
    }

    [AvaloniaFact]
    public void ExifTool_without_Perl_shows_nothing_and_says_what_is_missing()
    {
        var harness = new FakeExifTool();
        var engines = new MetadataEngines { Locate = harness.Engines.Locate, Read = harness.Engines.Read, NeedsPerl = _ => true };
        var vm = new MetadataViewModel(Files("photo.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy);

        Assert.False(vm.CanEdit);
        Assert.Empty(vm.Groups);
        Assert.False(vm.CanInstall);
        Assert.Equal(AppHost.Get<ILocalizer>()["metadata.needs_perl"], vm.ReadOnlyNotice);
    }

    [AvaloniaFact]
    public void A_kind_of_file_ExifTool_doesnt_write_needs_Perl_to_be_read_too()
    {
        var harness = new FakeExifTool();
        var engines = new MetadataEngines { Locate = harness.Engines.Locate, Read = harness.Engines.Read, NeedsPerl = _ => true };
        var vm = new MetadataViewModel(Files("song.mp3"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy);

        Assert.Equal(AppHost.Get<ILocalizer>()["metadata.needs_perl"], vm.ReadOnlyNotice);
    }

    [AvaloniaFact]
    public async Task ExifTool_installed_on_a_computer_without_Perl_changes_the_notice_once()
    {
        var harness = new FakeExifTool { Installed = false };
        var engines = new MetadataEngines { Locate = harness.Engines.Locate, Read = harness.Engines.Read, NeedsPerl = _ => true };
        var vm = new MetadataViewModel(Files("photo.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy);
        Assert.True(vm.CanInstall);

        harness.Installed = true;
        await vm.RecheckEngineAsync();
        Wait(() => !vm.IsBusy && vm.LacksPerl);

        Assert.False(vm.CanInstall);
        Assert.Equal(AppHost.Get<ILocalizer>()["metadata.needs_perl"], vm.ReadOnlyNotice);
        var loads = 0;
        vm.PropertyChanged += (_, e) => loads += e.PropertyName == nameof(vm.IsBusy) ? 1 : 0;
        await vm.RecheckEngineAsync();
        Assert.Equal(0, loads);
    }

    [AvaloniaFact]
    public void A_file_holding_more_than_its_picture_says_so_and_doesnt_offer_Remove_everything()
    {
        var engines = new MetadataEngines
        {
            Locate = () => "/fake/exiftool",
            Read = (_, _, _) => Task.FromResult<IReadOnlyList<MetadataField>>(
                [new("EXIF", "GPS", "GPSLatitude", "45", true), new("MPF", "MPF0", "NumberOfImages", "2", false)]),
        };
        var vm = new MetadataViewModel(Files("two.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);
        var loc = AppHost.Get<ILocalizer>();

        Assert.False(vm.RemoveAllCommand.CanExecute(null));
        Assert.True(vm.RemoveLocationCommand.CanExecute(null));
        Assert.Equal(loc.Format("metadata.embedded", loc["preset.remove_metadata"]), vm.EmbeddedNotice);
        Assert.Contains(loc["preset.remove_metadata"], vm.EmbeddedNotice, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Removing_a_field_just_added_with_the_keyboard_leaves_the_focus_in_the_window()
    {
        var (window, vm, _) = Open();
        try
        {
            window.Activate();
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();
            window.KeyTextInput("x");
            Key(window, Avalonia.Input.Key.Enter);
            RenderTests.Pump();
            var remove = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("remove") && b.DataContext is MetadataRowViewModel { Field.Key: "XMP-dc:Rights" });
            remove.Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.Space);
            RenderTests.Pump();

            Assert.Same(window.FindControl<TextBox>("Search"), Focused(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Opening_the_tool_on_other_files_replaces_the_window_that_was_open()
    {
        var tool = Tool();
        var windows = AppHost.Get<WindowService>();
        var first = Files("first.jpg");
        var second = Files("second.jpg");

        windows.ShowMetadataWindow(first, tool);
        var earlier = windows.MetadataWindow!;
        RenderTests.Pump();
        windows.ShowMetadataWindow(second, tool);
        RenderTests.Pump();
        var later = windows.MetadataWindow!;

        Assert.NotSame(earlier, later);
        Assert.False(earlier.IsVisible);
        Assert.True(later.IsVisible);
        later.Close();
        RenderTests.Pump();
        Assert.Null(windows.MetadataWindow);
    }

    [AvaloniaFact]
    public void Remove_everything_is_there_when_every_row_is_locked_and_counts_as_a_change()
    {
        var engines = new MetadataEngines
        {
            Locate = () => "/fake/exiftool",
            Read = (_, _, _) => Task.FromResult<IReadOnlyList<MetadataField>>([new("PNG", "PNG", "Parameters", "A prompt", false)]),
        };
        var vm = new MetadataViewModel(Files("art.png"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);

        Assert.True(vm.RemoveAllCommand.CanExecute(null));
        vm.RemoveAllCommand.Execute(null);
        Assert.Equal(1, vm.ChangeCount);
        Assert.True(vm.SaveCommand.CanExecute(null));
        Assert.True(vm.Changes().RemoveAll);
    }

    [AvaloniaFact]
    public void A_value_changed_shows_its_arrow_and_its_cross_side_by_side()
    {
        var (window, vm, _) = Open();
        try
        {
            var row = Row(vm, "IFD0:Make");
            row.Value = "Nikon";
            RenderTests.Pump();
            var buttons = window.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.DataContext == row && !b.Classes.Contains("value")).ToList();

            Assert.Equal(2, buttons.Count);
            Assert.False(buttons[0].Bounds.Intersects(buttons[1].Bounds));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_language_changing_while_a_new_fields_box_is_open_and_empty_leaves_the_window_whole()
    {
        var (window, vm, _) = Open();
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            window.Activate();
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();
            Assert.IsType<TextBox>(Focused(window));

            languages.SetLanguage("de");
            RenderTests.Pump();

            Assert.Equal("Ort", vm.Groups[0].Title);
            Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r is { IsAdded: true, Value.Length: 0, IsEditing: false });
        }
        finally
        {
            languages.SetLanguage("en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_value_emptied_is_the_field_removed_and_a_list_with_one_entry_is_still_a_list()
    {
        var (vm, _, _) = Create();
        var title = Row(vm, "XMP-dc:Title");
        title.EditCommand.Execute(null);
        title.Value = "";
        title.CommitCommand.Execute(null);
        var keywords = Row(vm, "IPTC:Keywords");
        keywords.EditCommand.Execute(null);
        keywords.Value = "\n\n";
        keywords.CommitCommand.Execute(null);

        var changes = vm.Changes();
        Assert.Equal(["IPTC:Keywords", "XMP-dc:Title"], changes.Remove.Order());
        Assert.Empty(changes.Set);
        Assert.Equal(2, vm.ChangeCount);

        var creator = Row(vm, "XMP-dc:Creator");
        creator.EditCommand.Execute(null);
        creator.Value = "Lee, Ann";
        creator.CommitCommand.Execute(null);
        Assert.Equal(["Lee, Ann"], vm.Changes().Set["XMP-dc:Creator"]);
    }

    [AvaloniaFact]
    public void A_field_added_while_searching_clears_the_search_so_its_box_shows_and_Remove_everything_takes_it()
    {
        var (vm, _, _) = Create();
        vm.SearchText = "old port";
        var filtered = vm.Groups.Single(g => g.Raw == "XMP-dc");
        filtered.AddCommand.Execute("Rights");

        Assert.Equal("", vm.SearchText);
        var rights = Row(vm, "XMP-dc:Rights");
        Assert.True(rights.IsEditing);
        rights.CommitCommand.Execute(null);
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Key == "XMP-dc:Rights");

        vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
        vm.RemoveAllCommand.Execute(null);
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Key == "XMP-dc:Rights");
    }

    [AvaloniaFact]
    public void A_field_added_and_left_empty_or_removed_again_is_no_field()
    {
        var (vm, _, _) = Create();
        var description = vm.Groups.Single(g => g.Raw == "XMP-dc");
        description.AddCommand.Execute("Description");
        var row = vm.Groups.SelectMany(g => g.Rows).Single(r => r.Field.Key == "XMP-dc:Description");
        Assert.True(row.IsEditing);
        row.CommitCommand.Execute(null);
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Key == "XMP-dc:Description");
        Assert.Equal(0, vm.ChangeCount);

        vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Description");
        row = vm.Groups.SelectMany(g => g.Rows).Single(r => r.Field.Key == "XMP-dc:Description");
        row.Value = "Kept";
        row.CommitCommand.Execute(null);
        Assert.Equal(1, vm.ChangeCount);
        Assert.False(row.CanUndo);
        row.RemoveCommand.Execute(null);
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Key == "XMP-dc:Description");
        Assert.Equal(0, vm.ChangeCount);

        // Taken by Remove everything too: counted once, not as a change of its own.
        vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Description");
        row = vm.Groups.SelectMany(g => g.Rows).Single(r => r.Field.Key == "XMP-dc:Description");
        row.Value = "Gone";
        row.CommitCommand.Execute(null);
        vm.RemoveAllCommand.Execute(null);
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Key == "XMP-dc:Description");
        Assert.False(vm.Changes().Set.ContainsKey("XMP-dc:Description"));
    }

    [AvaloniaFact]
    public void Remove_location_takes_the_place_fields_and_putting_one_back_removes_the_others_one_by_one()
    {
        var (vm, _, _) = Create();

        vm.RemoveLocationCommand.Execute(null);

        Assert.True(Row(vm, "GPS:GPSLatitude").IsRemoved);
        Assert.True(Row(vm, "XMP-photoshop:City").IsRemoved);
        Assert.False(Row(vm, "IFD0:Make").IsRemoved);
        // One rule with the writer: all the place fields go, and each counts, not one more for the button.
        Assert.True(Row(vm, "UserData:LocationInformation").IsRemoved);
        Assert.True(vm.Changes() is { RemoveLocation: true, Remove.Count: 0 });
        Assert.Equal(4, vm.ChangeCount);

        Row(vm, "GPS:GPSLatitude").UndoCommand.Execute(null);

        var changes = vm.Changes();
        Assert.False(changes.RemoveLocation);
        Assert.Equal(["GPS:GPSLongitude", "UserData:LocationInformation", "XMP-photoshop:City"], changes.Remove.Order());
    }

    [AvaloniaFact]
    public void Remove_everything_keeps_the_orientation_and_Replace_the_original_is_the_tools_rule_kept_on_disk()
    {
        var (vm, _, exported) = Create();
        var store = AppHost.Get<UserDataStore>();

        vm.RemoveAllCommand.Execute(null);
        Assert.False(Row(vm, "IFD0:Orientation").IsRemoved);
        Assert.True(Row(vm, "IFD0:Make").IsRemoved);
        // Wherever it is kept, it goes back there.
        Assert.False(Row(vm, "XMP-tiff:Orientation").IsRemoved);
        vm.ReplaceOriginal = true;
        Assert.Equal("Save", vm.SaveText);
        vm.SaveCommand.Execute(null);

        var conversion = Assert.Single(exported).Conversion;
        Assert.True(conversion.Metadata!.RemoveAll);
        Assert.Empty(conversion.Metadata.Remove);
        Assert.True(conversion.Output.ReplaceOriginal);
        // Kept in the tool, so the next window starts ticked; and on disk.
        Assert.True(store.FindPreset(BuiltInData.MetadataId)!.Output.ReplaceOriginal);
        var reread = new UserDataStore(store.Directory);
        reread.Load();
        Assert.True(reread.FindPreset(BuiltInData.MetadataId)!.Output.ReplaceOriginal);
        var next = new MetadataViewModel(Files("again.jpg"), store.FindPreset(BuiltInData.MetadataId)!, AppHost.Get<ILocalizer>(), store,
            new FakeExifTool().Engines, (_, _) => { });
        Assert.True(next.ReplaceOriginal);
        next.ReplaceOriginal = false;
        Assert.False(store.FindPreset(BuiltInData.MetadataId)!.Output.ReplaceOriginal);
    }

    [AvaloniaFact]
    public async Task Without_ExifTool_nothing_is_read_and_it_is_offered_until_it_is_installed()
    {
        var (vm, exifTool, _) = Create(installed: false);
        var installs = 0;
        vm.InstallRequested += () => installs++;

        Assert.False(vm.CanEdit);
        Assert.True(vm.NeedsExifTool);
        Assert.True(vm.CanInstall);
        Assert.Equal(AppHost.Get<ILocalizer>()["metadata.needs_exiftool"], vm.ReadOnlyNotice);
        Assert.Empty(vm.Groups);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsFinished);
        Assert.Empty(vm.Problems);
        Assert.False(vm.RemoveAllCommand.CanExecute(null));
        vm.InstallCommand.Execute(null);
        Assert.Equal(1, installs);

        exifTool.Installed = true;
        await vm.RecheckEngineAsync();

        Assert.True(vm.CanEdit);
        Assert.False(vm.NeedsExifTool);
        Assert.Equal("", vm.ReadOnlyNotice);
        Assert.True(Row(vm, "IFD0:Make").CanEdit);
    }

    /// <summary>The window on pictures Filee cleans itself, without ExifTool.</summary>
    private (MetadataViewModel Vm, FakeExifTool ExifTool, List<(string Path, Preset Conversion)> Exported) CreateWithout(MetadataLook? look, int files = 1,
        string extension = "jpg", OwnFields? own = null)
    {
        var tool = Tool();
        var exifTool = new FakeExifTool { Installed = false, Looks = look, Own = own };
        var exported = new List<(string, Preset)>();
        var vm = new MetadataViewModel(Files([.. Enumerable.Range(1, files).Select(i => $"own{i}.{extension}")]), tool, AppHost.Get<ILocalizer>(),
            AppHost.Get<UserDataStore>(), exifTool.Engines, (path, conversion) => exported.Add((path, conversion)));
        Wait(() => !vm.IsBusy);
        return (vm, exifTool, exported);
    }

    [AvaloniaFact]
    public async Task Without_ExifTool_a_picture_still_loses_its_location_or_everything_and_the_window_says_what_needs_it()
    {
        var (vm, exifTool, exported) = CreateWithout(new MetadataLook(HasPlace: true, HoldsMore: false, HoldsUnseen: true), files: 2);
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal((false, true, true), (vm.CanEdit, vm.CanClear, vm.CanInstall));
        Assert.Equal(loc["metadata.needs_exiftool"] + " “Remove location” and “Remove everything” work without ExifTool.", vm.ReadOnlyNotice);
        Assert.Equal([loc["metadata.location_warning"], loc.Format("metadata.location_unseen", "Remove location")], vm.LocationNotice.Split('\n'));
        Assert.Empty(vm.Groups); // no field, and none to add
        Assert.DoesNotContain("0 fields", vm.Details, StringComparison.Ordinal);
        Assert.False(vm.SaveCommand.CanExecute(null));

        // What is pressed is what the window says will change; pressed again, it is taken back.
        vm.RemoveLocationCommand.Execute(null);
        Assert.Equal((true, "Remove location"), (vm.HasChanges, vm.ChangesText));
        vm.RemoveAllCommand.Execute(null);
        Assert.Equal((true, "Remove everything"), (vm.HasChanges, vm.ChangesText));
        vm.RemoveAllCommand.Execute(null);
        Assert.Equal("Remove location", vm.ChangesText);
        vm.RemoveLocationCommand.Execute(null);
        Assert.False(vm.HasChanges);
        Assert.False(vm.SaveCommand.CanExecute(null));

        vm.RemoveLocationCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        var edits = Assert.Single(exported).Conversion.Metadata!;
        Assert.Equal((true, false, true), (edits.RemoveLocation, edits.RemoveAll, edits.RemovesOnly));

        // The next file starts with nothing pressed.
        Assert.Equal((1, false), (vm.CurrentIndex, vm.HasChanges));
        vm.RemoveAllCommand.Execute(null);
        exifTool.Installed = true;
        await vm.RecheckEngineAsync();
        Assert.True(vm.CanEdit);
        Assert.False(vm.HasChanges);
        Assert.Equal("", vm.ReadOnlyNotice);
        Assert.NotEmpty(vm.Groups);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_ExifTool_the_information_of_a_PDF_shows_and_can_be_changed_unless_it_is_locked(bool canWrite)
    {
        var own = new OwnFields(
            [new("File", "File", "FileType", "PDF", false), new("PDF", "PDF", "Title", "Report", canWrite), new("PDF", "PDF", "PageCount", "3", false)], canWrite);
        var (vm, _, exported) = CreateWithout(null, extension: "pdf", own: own);
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal((canWrite, canWrite, true, true), (vm.CanEdit, vm.CanClear, vm.CanInstall, vm.IsPdf));
        Assert.Equal(loc["metadata.common_only"] + (canWrite ? "" : " " + loc["metadata.common_locked"]), vm.ReadOnlyNotice);
        Assert.Equal((canWrite, false), (Row(vm, "PDF:Title").CanEdit, Row(vm, "PDF:PageCount").CanEdit));
        if (!canWrite)
            return;
        Row(vm, "PDF:Title").Value = "New";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(["New"], Assert.Single(exported).Conversion.Metadata!.Set["PDF:Title"]);
    }

    /// <summary>What Filee reads of a photo itself: common fields, one of them its maker's structure.</summary>
    private static OwnFields Common(bool canWrite = true) => new(
        [
            new("File", "File", "FileType", "JPEG", false),
            new("EXIF", "IFD0", "Make", "Apple", canWrite),
            new("EXIF", "IFD0", "Model", "iPhone 15 Pro", canWrite),
            new("EXIF", "IFD0", "Orientation", "Rotate 90 CW", canWrite),
            new("EXIF", "ExifIFD", "ExposureTime", "1/120", canWrite),
            new("EXIF", "GPS", "GPSLatitude", "45 deg 30' 6.12\"", canWrite),
            new("EXIF", "GPS", "GPSLongitude", "73 deg 34' 2.28\"", canWrite),
            new("XMP", "XMP-dc", "Title", "Old Port at sunset", canWrite),
            new("XMP", "XMP-iptcExt", "LocationCreatedCity", "Montréal", false),
        ], canWrite);

    [AvaloniaFact]
    public async Task Without_ExifTool_the_common_fields_show_and_can_be_changed_and_the_window_says_there_can_be_more()
    {
        var (vm, _, exported) = CreateWithout(new MetadataLook(HasPlace: true, HoldsMore: false, HoldsUnseen: false), own: Common());
        var loc = AppHost.Get<ILocalizer>();

        Assert.Equal((true, true, true, true), (vm.CanEdit, vm.CanClear, vm.CanInstall, vm.HasNotice));
        Assert.Equal(loc["metadata.common_only"], vm.ReadOnlyNotice);
        Assert.DoesNotContain("fields", vm.Details, StringComparison.Ordinal); // nobody counted them all
        Assert.Equal("", vm.LocationNotice); // the GPS group says it
        Assert.True(Row(vm, "IFD0:Make").CanEdit);
        Assert.Equal((false, true), (Row(vm, "XMP-iptcExt:LocationCreatedCity").CanEdit, Row(vm, "XMP-iptcExt:LocationCreatedCity").ShowsLock));
        Assert.Contains(vm.Groups, g => g is { Raw: "IPTC", CanAdd: true });

        Row(vm, "IFD0:Model").Value = "iPhone 16";
        Row(vm, "XMP-dc:Title").RemoveCommand.Execute(null);
        Assert.Equal(loc.Format("metadata.changes", 2), vm.ChangesText);
        await vm.SaveCommand.ExecuteAsync(null);

        var edits = Assert.Single(exported).Conversion.Metadata!;
        Assert.Equal((false, false), (edits.RemoveLocation, edits.RemoveAll));
        Assert.Equal(["iPhone 16"], edits.Set["IFD0:Model"]);
        Assert.Equal(["XMP-dc:Title"], edits.Remove);
    }

    [AvaloniaFact]
    public void Without_ExifTool_a_button_strikes_the_fields_it_takes_through_and_pressed_again_puts_them_back()
    {
        var (vm, _, _) = CreateWithout(new MetadataLook(HasPlace: true, HoldsMore: false, HoldsUnseen: false), own: Common());
        string[] Struck() => [.. vm.Groups.SelectMany(g => g.Rows).Where(r => r.IsRemoved).Select(r => r.Field.Key)];
        string[] places = ["GPS:GPSLatitude", "GPS:GPSLongitude", "XMP-iptcExt:LocationCreatedCity"];

        vm.RemoveLocationCommand.Execute(null);
        // A locked field goes too, and has no arrow of its own.
        Assert.Equal(places, Struck());
        Assert.False(Row(vm, "XMP-iptcExt:LocationCreatedCity").CanUndo);
        Assert.Equal("Remove location", vm.ChangesText);
        Assert.Equal((true, true, 0), (vm.Changes().RemoveLocation, vm.Changes().RemovesOnly, vm.Changes().Remove.Count));

        vm.RemoveAllCommand.Execute(null);
        Assert.Equal("Remove everything", vm.ChangesText);
        Assert.DoesNotContain("IFD0:Orientation", Struck());
        Assert.DoesNotContain("File:FileType", Struck());
        Assert.Contains("IFD0:Make", Struck());
        vm.RemoveAllCommand.Execute(null);
        Assert.Equal(places, Struck());

        // One put back: the others go one by one, and the locked one stays.
        Row(vm, "GPS:GPSLatitude").UndoCommand.Execute(null);
        Assert.Equal(["GPS:GPSLongitude"], Struck());
        Assert.Equal((false, "GPS:GPSLongitude"), (vm.Changes().RemoveLocation, string.Join(",", vm.Changes().Remove)));
        vm.RemoveLocationCommand.Execute(null);
        Assert.Equal(places, Struck());
        vm.RemoveLocationCommand.Execute(null);
        Assert.Empty(Struck());
        Assert.False(vm.HasChanges);

        // With another change it is one of several, and both are saved.
        vm.RemoveLocationCommand.Execute(null);
        Row(vm, "IFD0:Make").Value = "x";
        Assert.Equal(AppHost.Get<ILocalizer>().Format("metadata.changes", 4), vm.ChangesText);
        Assert.Equal((true, false), (vm.Changes().RemoveLocation, vm.Changes().RemovesOnly));
    }

    [AvaloniaFact]
    public void Without_ExifTool_the_fields_of_a_picture_Filee_doesnt_change_are_shown_and_locked()
    {
        var heic = CreateWithout(new MetadataLook(true, false, false), extension: "heic", own: Common(canWrite: false)).Vm;
        var loc = AppHost.Get<ILocalizer>();
        Assert.Equal((false, true), (heic.CanEdit, heic.CanClear));
        Assert.Equal($"{loc["metadata.common_only"]} {loc["metadata.common_locked"]} “Remove location” and “Remove everything” work without ExifTool.", heic.ReadOnlyNotice);
        Assert.DoesNotContain(heic.Groups.SelectMany(g => g.Rows), r => r.CanEdit || r.ShowsLock);
        Assert.DoesNotContain(heic.Groups, g => g.CanAdd);
        heic.RemoveLocationCommand.Execute(null);
        Assert.True(Row(heic, "GPS:GPSLatitude").IsRemoved);
        Assert.True(heic.Changes() is { RemovesOnly: true, RemoveLocation: true });
        heic.RemoveLocationCommand.Execute(null);
        Assert.False(Row(heic, "GPS:GPSLatitude").IsRemoved);

        // Without Perl it is Perl that's missing.
        var engines = new FakeExifTool { Looks = new MetadataLook(false, false, false), Own = Common() }.Engines;
        var vm = new MetadataViewModel(Files("photo.jpg"), Tool(), loc, AppHost.Get<UserDataStore>(),
            new MetadataEngines { Locate = engines.Locate, Read = engines.Read, Look = engines.Look, ReadOwn = engines.ReadOwn, NeedsPerl = _ => true }, (_, _) => { });
        Wait(() => !vm.IsBusy);
        Assert.Equal((loc["metadata.common_only_perl"], false, true), (vm.ReadOnlyNotice, vm.CanInstall, vm.CanEdit));
    }

    [AvaloniaFact]
    public async Task ExifTool_installed_while_a_value_was_typed_doesnt_take_it_away()
    {
        var (vm, exifTool, exported) = CreateWithout(new MetadataLook(false, false, false), files: 2, own: Common());
        Row(vm, "IFD0:Make").Value = "Me";
        exifTool.Installed = true;

        await vm.RecheckEngineAsync();
        Assert.Equal("Me", Row(vm, "IFD0:Make").Value);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(["Me"], Assert.Single(exported).Conversion.Metadata!.Set["IFD0:Make"]);
        // The next file is ExifTool's.
        Assert.Equal((false, "", 1), (vm.NeedsExifTool, vm.ReadOnlyNotice, vm.CurrentIndex));
    }

    [AvaloniaFact]
    public void Without_ExifTool_what_isnt_there_or_cant_be_done_whole_isnt_offered()
    {
        var plain = CreateWithout(new MetadataLook(false, false, false)).Vm;
        Assert.False(plain.RemoveLocationCommand.CanExecute(null));
        Assert.True(plain.RemoveAllCommand.CanExecute(null));
        Assert.Equal("", plain.LocationNotice);

        var motion = CreateWithout(new MetadataLook(true, true, false), extension: "heic").Vm;
        Assert.True(motion.RemoveLocationCommand.CanExecute(null));
        Assert.False(motion.RemoveAllCommand.CanExecute(null));
        Assert.NotEqual("", motion.EmbeddedNotice);

        // Another kind of file is ExifTool's alone, whatever is in it.
        var pdf = CreateWithout(new MetadataLook(true, false, false), extension: "pdf").Vm;
        Assert.Equal((false, AppHost.Get<ILocalizer>()["metadata.needs_exiftool"]), (pdf.CanClear, pdf.ReadOnlyNotice));
        Assert.False(pdf.RemoveLocationCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public void Without_ExifTool_a_real_picture_is_looked_through_and_the_buttons_show()
    {
        // A JPEG's start, an EXIF whose first directory points at an empty GPS directory, a scan of nothing.
        byte[] exif = [.. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 1, 0x88, 0x25, 0, 4, 0, 0, 0, 1, 0, 0, 0, 26, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var path = Path.Combine(_folder, "real.jpg");
        File.WriteAllBytes(path, [0xFF, 0xD8, 0xFF, 0xE1, 0, (byte)(exif.Length + 2), .. exif, 0xFF, 0xDA, 0, 8, 1, 1, 0, 0, 63, 0, 1, 2, 3, 0xFF, 0xD9]);
        var vm = new MetadataViewModel([path], Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), new MetadataEngines { Locate = () => null }, (_, _) => { });
        Wait(() => !vm.IsBusy);
        var window = Shown(vm);

        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled).Select(b => b.Content as string).ToList();
        Assert.Contains("Remove location", buttons);
        Assert.Contains("Remove everything", buttons);
        Assert.Contains("Install ExifTool", buttons);
        Assert.False(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);
        vm.RemoveLocationCommand.Execute(null);
        RenderTests.Pump();
        Assert.True(window.FindControl<Button>("SaveButton")!.IsEffectivelyEnabled);
        RenderTests.Save(window, "metadata-without-exiftool.png");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData("pdf", true)]
    [InlineData("mkv", false)]
    public async Task Any_kind_of_file_is_read_once_ExifTool_is_installed(string extension, bool writes)
    {
        var (vm, exifTool, _) = Create(installed: false, extension: extension);
        Assert.True(vm.CanInstall);
        Assert.Equal(AppHost.Get<ILocalizer>()["metadata.needs_exiftool"], vm.ReadOnlyNotice);

        exifTool.Installed = true;
        await vm.RecheckEngineAsync();

        Assert.NotEmpty(vm.Groups);
        Assert.Equal(writes, vm.CanEdit);
        Assert.False(vm.CanInstall);
    }

    [AvaloniaTheory]
    [InlineData("nested.jpg")]
    [InlineData("nested.png")]
    [InlineData("packed.png")]
    public void A_file_made_to_hang_a_reader_or_fill_the_memory_costs_nothing_without_ExifTool(string name)
    {
        var path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, name switch
        {
            "nested.jpg" => JpegOf(NestedXmp(40)),
            "nested.png" => PngWith("iTXt", [.. "XML:com.adobe.xmp\0\0\0\0\0"u8, .. NestedXmp(40)]),
            _ => PngWith("zTXt", [.. "Comment\0\0"u8, .. PackedZeros(1400)]),
        });
        var allocated = GC.GetTotalAllocatedBytes(true);

        var vm = new MetadataViewModel([path], Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), new MetadataEngines { Locate = () => null }, (_, _) => { });
        Wait(() => !vm.IsBusy);

        Assert.True(vm.CanInstall);
        Assert.Empty(vm.Problems);
        // The rest of the file at most: what it says of itself.
        Assert.All(vm.Groups, g => Assert.Contains(g.Family, new[] { "File", "PNG", "" }));
        Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Tag == "Comment");
        var used = GC.GetTotalAllocatedBytes(true) - allocated;
        Assert.True(used < 500L * 1024 * 1024, $"{used} bytes allocated");
    }

    [AvaloniaFact]
    public void ExifTool_printing_without_end_puts_the_file_in_the_summary()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "A shell script stands in for it.");
        var spy = Path.Combine(_folder, "exiftool");
        File.WriteAllText(spy, "#!/bin/sh\nexec yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(spy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var engines = new MetadataEngines { Locate = () => spy, NeedsPerl = _ => false };

        var vm = new MetadataViewModel(Files("packed.png"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => vm.IsFinished, 30);

        Assert.Equal(1, vm.FailedCount);
        Assert.Equal("packed.png: " + AppHost.Get<ILocalizer>()["metadata.too_much"], Assert.Single(vm.Problems));
    }

    [AvaloniaFact]
    public void ExifTool_filling_the_memory_puts_the_file_in_the_summary_as_too_much()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "A shell script stands in for it.");
        var spy = Path.Combine(_folder, "exiftool");
        // Half a JSON array first, as ExifTool stopped part way would have printed.
        File.WriteAllText(spy, "#!/bin/sh\nexec perl -e '$| = 1; print q([{\"SourceFile\": \"x\",); my @held; push @held, q(a) x 10_000_000 for 1..300; sleep 300'\n");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(spy, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var engines = new MetadataEngines { Locate = () => spy, NeedsPerl = _ => false };

        var vm = new MetadataViewModel(Files("packed.png"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => vm.IsFinished, 60);

        Assert.Equal(1, vm.FailedCount);
        Assert.Equal("packed.png: " + AppHost.Get<ILocalizer>()["metadata.too_much"], Assert.Single(vm.Problems));
    }

    private MetadataViewModel Reading(IReadOnlyList<MetadataField> fields, params string[] files) => new(Files(files), Tool(),
        AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(),
        new MetadataEngines { Locate = () => "/fake/exiftool", Read = (_, _, _) => Task.FromResult(fields) }, (_, _) => { });

    [AvaloniaTheory]
    [InlineData(MetadataViewModel.FieldLimit, 0)]
    [InlineData(MetadataViewModel.FieldLimit + 1, 1)]
    public void A_file_with_more_fields_than_the_window_can_take_goes_to_the_summary(int count, int failed)
    {
        var vm = Reading(OneGroupOf(count, "x"), "many.jpg");

        Wait(() => !vm.IsBusy);

        Assert.Equal(failed, vm.Problems.Count);
        if (failed > 0)
            Assert.Equal("many.jpg: " + AppHost.Get<ILocalizer>()["metadata.too_much"], vm.Problems[0]);
    }

    [AvaloniaTheory]
    [InlineData(128, 32 * 1024, 0)]
    [InlineData(129, 32 * 1024, 1)]
    [InlineData(128, 40_000, 0)] // each row counted up to what it shows
    [InlineData(5000, 838, 0)]
    [InlineData(5000, 839, 1)]
    public void A_file_with_more_text_than_the_window_opens_goes_to_the_summary(int rows, int length, int failed)
    {
        var value = new string('a', length);
        var vm = Reading(OneGroupOf(rows, value), "text.jpg");

        Wait(() => !vm.IsBusy, 30);

        Assert.Equal(failed, vm.Problems.Count);
    }

    [AvaloniaTheory]
    [InlineData(MetadataViewModel.LongestName, 0)]
    [InlineData(MetadataViewModel.LongestName + 1, 1)]
    public void A_field_name_no_real_file_has_goes_to_the_summary(int length, int failed)
    {
        var vm = Reading([new MetadataField("PNG", "PNG", "GPS" + new string('a', length - "PNG:GPS".Length), "x", false)], "name.png");

        Wait(() => !vm.IsBusy);

        Assert.Equal(failed, vm.Problems.Count);
    }

    [AvaloniaFact]
    public void The_notice_of_what_stays_names_a_dozen_fields_and_no_more()
    {
        var vm = Reading([.. Enumerable.Range(0, 200).Select(i => new MetadataField("PNG", "PNG", $"Location{i}", "here", false))], "many.png");

        Wait(() => !vm.IsBusy);

        Assert.Contains("Location11", vm.LocationNotice, StringComparison.Ordinal);
        Assert.DoesNotContain("Location12", vm.LocationNotice, StringComparison.Ordinal);
        Assert.Contains(", …", vm.LocationNotice, StringComparison.Ordinal);
    }

    [AvaloniaTheory]
    [InlineData(2000, 1)] // past what a row shows
    [InlineData(40_000, 0)] // past what is searched
    public void Search_looks_at_the_start_of_a_long_value(int before, int groups)
    {
        var vm = Reading([new MetadataField("XMP", "XMP-dc", "Description", new string('a', before) + " needle", true)], "long.jpg");
        Wait(() => !vm.IsBusy);

        vm.SearchText = "needle";
        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }

        Assert.Equal(groups, vm.Groups.Count);
    }

    [AvaloniaFact]
    public void Above_500_rows_search_waits_for_a_pause_in_the_typing()
    {
        var vm = Reading([.. Enumerable.Range(0, 501).Select(i => new MetadataField("XMP", $"XMP-g{i}", "Title", $"value{i}", true))], "many.jpg");
        Wait(() => !vm.IsBusy);
        var groups = vm.Groups.Count;

        vm.SearchText = "value1";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(groups, vm.Groups.Count);
        Wait(() => vm.Groups.Count < groups);
    }

    [AvaloniaFact]
    public void Closing_twice_is_closing_once()
    {
        var (vm, _, _) = Create();

        vm.Dispose();
        vm.Dispose();
    }

    [AvaloniaFact]
    public void A_value_of_megabytes_is_shown_and_spoken_cut_short_and_stays_whole_in_the_file()
    {
        var value = new string('a', 4 * 1024 * 1024);
        var vm = Reading([new MetadataField("XMP", "XMP-dc", "Title", value, true)], "long.jpg");
        Wait(() => !vm.IsBusy);

        var row = Row(vm, "XMP-dc:Title");

        Assert.True(row.ShownValue.Length < 33_000);
        Assert.True(row.SpokenValue.Length < 1100);
        Assert.Equal(value, row.Value);
        Assert.False(row.IsChanged);
    }

    [AvaloniaTheory]
    [InlineData(1, 32 * 1024, true)]
    [InlineData(1, 32 * 1024 + 1, false)]
    [InlineData(100, 1024, false)] // a list counts whole: the box holds all of it
    [InlineData(1000, 1, true)]
    public void A_value_too_long_for_a_text_box_is_locked_and_can_still_be_removed(int entries, int length, bool editable)
    {
        string[] items = [.. Enumerable.Repeat(new string('a', length), entries)];
        var vm = Reading([new MetadataField("XMP", "XMP-dc", "Subject", items, entries > 1, true)], "long.jpg");
        Wait(() => !vm.IsBusy);
        var row = Row(vm, "XMP-dc:Subject");

        row.EditCommand.Execute(null);

        Assert.Equal(editable, row.IsEditing);
        Assert.False(row.ShowsLock); // the × beside it works
        Assert.Equal(editable, row.CanType);
        Assert.Equal(editable, row.TooLongNote is null);
        Assert.Equal(!editable, row.SpokenValue.Contains(AppHost.Get<ILocalizer>()["metadata.too_long"], StringComparison.Ordinal));
        row.IsEditing = false;
        vm.RemoveAllCommand.Execute(null);
        Assert.True(row.IsRemoved);
        Assert.True(vm.RemovesAll);
    }

    [AvaloniaFact]
    public void A_field_of_a_list_ExifTool_read_only_part_of_says_why_it_cant_be_typed_in_and_can_still_be_removed()
    {
        var vm = Reading(
        [
            new MetadataField("XMP", "XMP-xmpMM", "HistorySoftwareAgent", "Camera app 1.0", true) { CutShortList = "XMP-xmpMM:History" },
            new MetadataField("XMP", "XMP-dc", "Title", "Long history", true),
        ], "long-history.png");
        var loc = AppHost.Get<ILocalizer>();
        Wait(() => !vm.IsBusy);
        var row = Row(vm, "XMP-xmpMM:HistorySoftwareAgent");

        row.EditCommand.Execute(null);

        Assert.False(row.IsEditing);
        Assert.False(row.CanType);
        Assert.False(row.ShowsLock); // the × beside it works
        Assert.Equal(loc.Format("metadata.list_cut_short", "XMP-xmpMM:History"), row.Note);
        Assert.Contains(row.Note!, row.SpokenValue, StringComparison.Ordinal);
        Assert.True(Row(vm, "XMP-dc:Title").CanType);
        // Remove location can't check what wasn't read for a place, and says so before anything is saved.
        Assert.Equal(loc.Format("metadata.location_unread", "XMP-xmpMM:History"), vm.LocationNotice);
        row.RemoveCommand.Execute(null);
        Assert.Equal(["XMP-xmpMM:HistorySoftwareAgent"], vm.Changes().Remove);
    }

    [AvaloniaFact]
    public void A_long_value_removed_is_struck_through_like_any_other()
    {
        var vm = Reading([new MetadataField("XMP", "XMP-dc", "Title", new string('a', 40_000), true)], "long.jpg");
        Wait(() => !vm.IsBusy);
        var window = new MetadataWindow { DataContext = vm };
        window.Show();
        try
        {
            Row(vm, "XMP-dc:Title").RemoveCommand.Execute(null);
            RenderTests.Pump();

            var value = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(text => text.IsEffectivelyVisible);
            Assert.NotNull(value.TextDecorations);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_long_prompt_in_a_picture_stays_whole_to_copy()
    {
        var prompt = new string('a', 30_000);
        var vm = Reading([new MetadataField("PNG", "PNG", "Parameters", prompt, false)], "ai.png");
        Wait(() => !vm.IsBusy);

        Assert.Equal(prompt, Row(vm, "PNG:Parameters").ShownValue);
    }

    [AvaloniaFact]
    public void A_value_cut_short_doesnt_cut_a_letter_in_two()
    {
        var vm = Reading([new MetadataField("XMP", "XMP-dc", "Title", "a" + string.Concat(Enumerable.Repeat("😀", 20_000)), true)], "long.jpg");
        Wait(() => !vm.IsBusy);

        var shown = Row(vm, "XMP-dc:Title").ShownValue;

        Assert.EndsWith("😀…", shown, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public void Closing_the_window_stops_the_read()
    {
        var started = false;
        var stopped = new TaskCompletionSource();
        var engines = new MetadataEngines
        {
            Locate = () => "/fake/exiftool",
            Read = async (_, _, token) =>
            {
                started = true;
                try
                {
                    await Task.Delay(Timeout.Infinite, token);
                }
                finally
                {
                    stopped.TrySetResult();
                }
                return [];
            },
        };
        var vm = new MetadataViewModel(Files("slow.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => started);

        vm.Dispose();

        Wait(() => stopped.Task.IsCompleted);
    }

    [AvaloniaFact]
    public void A_window_closed_while_the_picture_loads_starts_no_read()
    {
        var looked = 0;
        var engines = new MetadataEngines
        {
            Locate = () =>
            {
                looked++;
                return "/fake/exiftool";
            },
            Read = (_, _, _) => Task.FromResult<IReadOnlyList<MetadataField>>([]),
        };
        var vm = new MetadataViewModel(Files("slow.jpg"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });

        vm.Dispose();

        for (var i = 0; i < 40; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Assert.Equal(0, looked);
    }

    /// <summary>XMP nested in itself: a reader that walks it takes about twice as long for every level and a half.</summary>
    private static byte[] NestedXmp(int levels) => Encoding.UTF8.GetBytes(
        "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:a='a:'>"
        + string.Concat(Enumerable.Repeat("<a:p rdf:parseType='Resource'>", levels)) + "<a:q>x</a:q>" + string.Concat(Enumerable.Repeat("</a:p>", levels))
        + "</rdf:Description></rdf:RDF></x:xmpmeta>");

    private static byte[] JpegOf(byte[] xmp)
    {
        byte[] segment = [.. "http://ns.adobe.com/xap/1.0/\0"u8, .. xmp];
        var length = segment.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. segment, 0xFF, 0xD9];
    }

    /// <summary>One pixel, and the chunk.</summary>
    private static byte[] PngWith(string type, byte[] chunk)
    {
        using var pixels = new MemoryStream();
        using (var zlib = new ZLibStream(pixels, CompressionLevel.Fastest, leaveOpen: true))
            zlib.Write([0, 0]);
        return
        [
            0x89, .. "PNG\r\n\u001a\n"u8,
            .. PngChunk("IHDR", [0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0]),
            .. PngChunk(type, chunk),
            .. PngChunk("IDAT", pixels.ToArray()),
            .. PngChunk("IEND", []),
        ];
    }

    private static byte[] PngChunk(string type, byte[] data)
    {
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. data];
        var crc = uint.MaxValue;
        foreach (var value in typed)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        var length = new byte[4];
        var sum = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        BinaryPrimitives.WriteUInt32BigEndian(sum, ~crc);
        return [.. length, .. typed, .. sum];
    }

    /// <summary>Zeros that unpack to <paramref name="megabytes"/> MB from about a thousandth of that.</summary>
    private static byte[] PackedZeros(int megabytes)
    {
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            var zeros = new byte[1024 * 1024];
            for (var i = 0; i < megabytes; i++)
                zlib.Write(zeros);
        }
        return packed.ToArray();
    }

    [AvaloniaFact]
    public void A_kind_of_file_ExifTool_doesnt_write_is_read_only_and_says_so_without_offering_ExifTool()
    {
        var (vm, _, _) = Create(extension: "mp3");

        Assert.False(vm.CanEdit);
        Assert.True(vm.IsUnwritable);
        Assert.False(vm.CanInstall);
        Assert.Equal(AppHost.Get<ILocalizer>()["metadata.unwritable"], vm.ReadOnlyNotice);
        Assert.All(vm.Groups.SelectMany(g => g.Rows), r => Assert.False(r.CanEdit));
        Assert.False(vm.SaveCommand.CanExecute(null));
    }

    [AvaloniaTheory]
    [InlineData("flv")]
    [InlineData("mkv")]
    public void A_file_ExifTool_doesnt_write_is_told_by_its_own_extension(string extension)
    {
        var (vm, _, _) = Create(extension: extension);

        Assert.True(vm.IsUnwritable);
        Assert.False(vm.CanEdit);
    }

    [AvaloniaFact]
    public void Camera_RAW_keeps_Remove_location_but_not_Remove_everything()
    {
        var (vm, _, _) = Create(extension: "cr2");

        Assert.True(vm.CanEdit);
        Assert.True(vm.RemoveLocationCommand.CanExecute(null));
        Assert.False(vm.RemoveAllCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task ExifTool_failing_on_a_file_says_so_without_offering_ExifTool_or_reading_it_again()
    {
        var tool = Tool();
        var reads = 0;
        var exifTool = new FakeExifTool { Fails = true };
        var engines = exifTool.Engines;
        var vm = new MetadataViewModel(Files("bad.jpg"), tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), new MetadataEngines
        {
            Locate = engines.Locate,
            Read = (path, file, token) =>
            {
                reads++;
                return engines.Read(path, file, token);
            },
        }, (_, _) => { });
        Wait(() => vm.IsFinished);

        Assert.False(vm.CanEdit);
        Assert.False(vm.CanInstall);
        Assert.Contains(AppHost.Get<ILocalizer>()["metadata.unreadable"], Assert.Single(vm.Problems), StringComparison.Ordinal);
        await vm.RecheckEngineAsync();
        Assert.Equal(1, reads);
    }

    [AvaloniaFact]
    public void Remove_location_is_offered_only_where_there_is_a_place()
    {
        var tool = Tool();
        var engines = new MetadataEngines
        {
            Locate = () => "/fake/exiftool",
            Read = (_, _, _) => Task.FromResult<IReadOnlyList<MetadataField>>([new("EXIF", "IFD0", "Make", "Apple", true)]),
        };
        var vm = new MetadataViewModel(Files("plain.jpg"), tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), engines, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);

        Assert.False(vm.RemoveLocationCommand.CanExecute(null));
        Assert.True(vm.RemoveAllCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task The_thumbnail_is_the_caches_and_stays_whole_when_the_file_is_read_again_or_the_window_closes()
    {
        var tool = Tool();
        var path = Path.Combine(_folder, "shot.png");
        using (var image = new ImageMagick.MagickImage(ImageMagick.MagickColors.Coral, 32, 32))
            image.Write(path);
        var exifTool = new FakeExifTool { Installed = false };
        var vm = new MetadataViewModel([path], tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), exifTool.Engines, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Thumbnail is not null);
        var shown = vm.Thumbnail!;

        exifTool.Installed = true;
        await vm.RecheckEngineAsync();
        Assert.Same(shown, vm.Thumbnail);
        Assert.True(shown.PixelSize.Width > 0);
        using var copy = new MemoryStream();
        shown.Save(copy);

        vm.Dispose();
        var again = new MetadataViewModel([path], tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), exifTool.Engines, (_, _) => { });
        Wait(() => !again.IsBusy && again.Thumbnail is not null);
        using var saved = new MemoryStream();
        again.Thumbnail!.Save(saved);
        Assert.True(saved.Length > 0);
        again.Dispose();
    }

    [AvaloniaTheory]
    [InlineData("jpg", new[] { "XMP-dc", "IPTC" })]
    [InlineData("png", new[] { "XMP-dc" })]
    [InlineData("mp4", new[] { "XMP-dc" })]
    [InlineData("pdf", new[] { "PDF" })]
    public void Add_field_offers_the_places_the_kind_of_file_has(string extension, string[] groups)
    {
        var (vm, _, _) = Create(extension: extension);

        Assert.Equal(groups.Order(), vm.Groups.Where(g => g.CanAdd).Select(g => g.Raw).Order());
        // A list added is a list.
        if (groups.Contains("IPTC"))
            Assert.DoesNotContain("Keywords", vm.Groups.Single(g => g.Raw == "IPTC").Addable);
        if (groups.Contains("XMP-dc"))
        {
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Subject");
            Assert.True(vm.Groups.SelectMany(g => g.Rows).Single(r => r.Field.Key == "XMP-dc:Subject").IsList);
        }
    }

    [AvaloniaFact]
    public void A_file_that_cannot_be_read_is_said_and_the_run_ends_on_a_summary_that_Enter_closes()
    {
        var tool = Tool();
        var exifTool = new FakeExifTool();
        exifTool.Unreadable.Add("photo1.jpg");
        var exported = new List<(string, Preset)>();
        var vm = new MetadataViewModel(Files("photo1.jpg", "photo2.jpg"), tool, AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(), exifTool.Engines,
            (path, conversion) => exported.Add((path, conversion)));
        var window = new MetadataWindow { DataContext = vm };
        window.Show();
        try
        {
            Wait(() => !vm.IsBusy && vm.CurrentIndex == 1);
            Assert.Equal("photo1.jpg: " + AppHost.Get<ILocalizer>()["metadata.unreadable"], vm.StatusNotice);

            Row(vm, "IFD0:Software").RemoveCommand.Execute(null);
            vm.SaveCommand.Execute(null);

            Wait(() => vm.IsFinished);
            Assert.Equal((1, 1, 0), (vm.FailedCount, vm.DoneCount, vm.SkippedCount));
            Assert.Single(vm.Problems);
            Assert.Single(exported);
            Key(window, Avalonia.Input.Key.Enter);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_save_that_cannot_start_keeps_the_file_and_one_that_works_the_second_time_leaves_no_failure()
    {
        var fail = true;
        var exported = new List<string>();
        var (vm, _, _) = Create(export: (path, _) =>
        {
            if (fail)
                throw new InvalidOperationException("queue gone");
            exported.Add(path);
        });
        Row(vm, "IFD0:Software").RemoveCommand.Execute(null);

        vm.SaveCommand.Execute(null);
        Assert.Equal(0, vm.CurrentIndex);
        Assert.False(vm.IsFinished);
        Assert.Single(vm.Problems);
        Assert.True(Row(vm, "IFD0:Software").IsRemoved);

        fail = false;
        vm.SaveCommand.Execute(null);
        Assert.Single(exported);
        Assert.Empty(vm.Problems);
    }

    [AvaloniaFact]
    public void The_values_the_buttons_and_the_search_say_their_names_to_a_screen_reader()
    {
        var (window, vm, _) = Open();
        try
        {
            Assert.Equal("Make: Apple", Avalonia.Automation.AutomationProperties.GetName(ValueButton(window, "IFD0:Make")));
            Assert.Equal("Creator: Smith, John, Kim", Avalonia.Automation.AutomationProperties.GetName(ValueButton(window, "XMP-dc:Creator")));
            var remove = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("remove") && b.DataContext is MetadataRowViewModel { Field.Key: "IFD0:Make" });
            Assert.Equal("Remove Make", Avalonia.Automation.AutomationProperties.GetName(remove));
            Row(vm, "IFD0:Make").RemoveCommand.Execute(null);
            RenderTests.Pump();
            Assert.Equal("Make: Apple, removed", Avalonia.Automation.AutomationProperties.GetName(ValueButton(window, "IFD0:Make")));
            var undo = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.DataContext is MetadataRowViewModel { Field.Key: "IFD0:Make" }
                                                                              && b.Command == Row(vm, "IFD0:Make").UndoCommand);
            Assert.Equal("Put Make back", Avalonia.Automation.AutomationProperties.GetName(undo));
            Assert.Equal(AppHost.Get<ILocalizer>()["metadata.search"], Avalonia.Automation.AutomationProperties.GetName(window.FindControl<TextBox>("Search")!));
            // Read-only values are texts that can be selected, named all the same.
            var width = window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.DataContext is MetadataRowViewModel { Field.Key: "ExifIFD:ExifImageWidth" });
            Assert.Equal("Exif Image Width: 4032", Avalonia.Automation.AutomationProperties.GetName(width));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Tab_reaches_a_value_Enter_opens_it_Enter_keeps_it_and_the_focus_comes_back_to_it()
    {
        var (window, vm, _) = Open();
        try
        {
            window.Activate();
            var make = ValueButton(window, "IFD0:Make");
            make.Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.Enter);
            RenderTests.Pump();
            var row = Row(vm, "IFD0:Make");
            Assert.True(row.IsEditing);
            var editor = Assert.IsType<TextBox>(Focused(window));
            Assert.Same(row, editor.DataContext);

            editor.SelectAll();
            window.KeyTextInput("Nikon");
            Key(window, Avalonia.Input.Key.Enter);
            RenderTests.Pump();

            Assert.False(row.IsEditing);
            Assert.Equal("Nikon", row.Value);
            Assert.Same(ValueButton(window, "IFD0:Make"), Focused(window));
            // Enter on the value again opens it again, it doesn't save.
            Key(window, Avalonia.Input.Key.Enter);
            Assert.True(row.IsEditing);
            Assert.Equal(1, vm.ChangeCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_field_added_takes_the_keyboard_as_its_box_appears()
    {
        var (window, vm, _) = Open();
        try
        {
            window.Activate();
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();

            var box = Assert.IsType<TextBox>(Focused(window));
            window.KeyTextInput("© Kim");
            Key(window, Avalonia.Input.Key.Enter);

            Assert.Equal("© Kim", Row(vm, "XMP-dc:Rights").Value);
            Assert.Equal(1, vm.ChangeCount);
            Assert.NotNull(box);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Save_is_there_for_the_first_change_while_it_is_typed_and_a_click_on_it_saves_it()
    {
        var (window, vm, exported) = Open();
        try
        {
            window.Activate();
            var row = Row(vm, "IFD0:Make");
            row.EditCommand.Execute(null);
            RenderTests.Pump();
            Assert.False(vm.SaveCommand.CanExecute(null));
            var editor = Assert.IsType<TextBox>(Focused(window));
            editor.SelectAll();
            window.KeyTextInput("Nikon");
            Assert.True(vm.SaveCommand.CanExecute(null));

            var save = window.FindControl<Button>("SaveButton")!;
            var at = save.TranslatePoint(new Point(save.Bounds.Width / 2, save.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(["Nikon"], Assert.Single(exported).Conversion.Metadata!.Set["IFD0:Make"]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Esc_puts_the_value_back_and_Shift_Enter_starts_a_new_line_in_a_list()
    {
        var (window, vm, _) = Open();
        try
        {
            window.Activate();
            var row = Row(vm, "XMP-dc:Creator");
            row.EditCommand.Execute(null);
            RenderTests.Pump();
            var editor = Assert.IsType<TextBox>(Focused(window));
            editor.CaretIndex = editor.Text!.Length;
            Key(window, Avalonia.Input.Key.Enter, RawInputModifiers.Shift);
            window.KeyTextInput("Lee, Ann");
            Assert.Equal("Smith, John\nKim\nLee, Ann", editor.Text!.Replace("\r\n", "\n", StringComparison.Ordinal));
            Assert.True(row.IsEditing);

            Key(window, Avalonia.Input.Key.Escape);
            RenderTests.Pump();

            Assert.False(row.IsEditing);
            Assert.Equal("Smith, John\nKim", row.Value);
            Assert.True(window.IsVisible);
            Assert.Same(ValueButton(window, "XMP-dc:Creator"), Focused(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Enter_saves_but_not_from_the_search_Esc_clears_the_search_then_closes_and_Ctrl_F_searches()
    {
        var (window, vm, exported) = Open(files: 2);
        try
        {
            window.Activate();
            Key(window, Avalonia.Input.Key.F, RawInputModifiers.Control);
            var search = window.FindControl<TextBox>("Search")!;
            Assert.Same(search, Focused(window));
            window.KeyTextInput("make");
            Assert.Equal("make", vm.SearchText);

            Row(vm, "IFD0:Make").RemoveCommand.Execute(null);
            search.Focus();
            Key(window, Avalonia.Input.Key.Enter);
            Assert.Empty(exported);
            Key(window, Avalonia.Input.Key.Escape);
            Assert.Equal("", vm.SearchText);
            Assert.True(window.IsVisible);

            window.FindControl<Button>("CloseButton")!.Focus(NavigationMethod.Pointer);
            Key(window, Avalonia.Input.Key.Enter);
            Assert.Single(exported);
            Wait(() => vm.CurrentIndex == 1 && !vm.IsBusy);

            Key(window, Avalonia.Input.Key.Escape);
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Removing_and_putting_back_with_the_keyboard_keeps_the_focus_on_the_row()
    {
        var (window, vm, _) = Open();
        try
        {
            window.Activate();
            var remove = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("remove") && b.DataContext is MetadataRowViewModel { Field.Key: "IFD0:Make" });
            remove.Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.Space);
            RenderTests.Pump();
            var row = Row(vm, "IFD0:Make");
            Assert.True(row.IsRemoved);
            Assert.True(Focused(window) is Button undo && undo.Command == row.UndoCommand, $"focus on {Focused(window)}");

            Key(window, Avalonia.Input.Key.Space);
            RenderTests.Pump();
            Assert.False(row.IsRemoved);
            Assert.True(Focused(window) is Button again && again.Classes.Contains("remove") && again.DataContext == row, $"focus on {Focused(window)}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Its_texts_follow_a_language_change()
    {
        var (window, vm, _) = Open(files: 2);
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            Row(vm, "IFD0:Make").RemoveCommand.Execute(null);
            languages.SetLanguage("de");
            RenderTests.Pump();
            var loc = AppHost.Get<ILocalizer>();
            Assert.Equal(loc["metadata.group.location"], vm.Groups[0].Title);
            Assert.Equal("Ort", vm.Groups[0].Title);
            Assert.Equal(loc["metadata.save_next"], vm.SaveText);
            Assert.Equal(loc["metadata.changes_one"], vm.ChangesText);
            Assert.Contains(loc.Format("metadata.fields", 15), vm.Details, StringComparison.Ordinal);
            // What a screen reader says, on the button itself.
            var undo = window.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible && b.DataContext is MetadataRowViewModel { Field.Key: "IFD0:Make" }
                                                                              && b.Command == Row(vm, "IFD0:Make").UndoCommand);
            Assert.Equal(loc.Format("metadata.undo_named", "Make"), Avalonia.Automation.AutomationProperties.GetName(undo));
            Assert.Equal("Make wiederherstellen", Avalonia.Automation.AutomationProperties.GetName(undo));
            Assert.Equal(loc.Format("crop.page_counter", 1, 2), vm.CounterText);
            // An edit isn't lost with it.
            Assert.True(Row(vm, "IFD0:Make").IsRemoved);
        }
        finally
        {
            languages.SetLanguage("en");
            window.Close();
        }
    }

    public static TheoryData<string> Languages => new(LocalizationService.Languages.Select(l => l.Code));

    [AvaloniaTheory]
    [MemberData(nameof(Languages))]
    public void Every_text_of_the_window_shows_whole_in_every_language(string language)
    {
        var rightToLeft = language == "ar" ? Avalonia.Media.FlowDirection.RightToLeft : Avalonia.Media.FlowDirection.LeftToRight;
        foreach (var (installed, cleans, own) in new[] { (true, false, null), (false, false, null), (false, true, null), (false, true, Common()), (false, true, Common(canWrite: false)) })
        {
            MetadataWindow window;
            MetadataViewModel vm;
            if (cleans)
                (window, vm) = OpenWithout(own);
            else
                (window, vm, _) = Open(files: 2, installed, direction: rightToLeft);
            var languages = AppHost.Get<LocalizationService>();
            try
            {
                // After opening: the tool's set-up starts from English.
                languages.SetLanguage(language);
                if (installed)
                    Row(vm, "IFD0:Make").RemoveCommand.Execute(null);
                if (cleans)
                    vm.RemoveLocationCommand.Execute(null);
                RenderTests.Pump();
                if (language != "en")
                    Assert.NotEqual("Remove everything", AppHost.Get<ILocalizer>()["metadata.remove_all"]);
                var footer = window.GetVisualDescendants().OfType<Border>().First(b => b.IsEffectivelyVisible && DockPanel.GetDock(b) == Dock.Bottom);
                foreach (var text in footer.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)))
                {
                    var what = $"{language}, {(installed ? "edit" : "read-only")}: '{text.Text}'";
                    Assert.All(text.TextLayout.TextLines, line => Assert.False(line.HasCollapsed, what + " is cut off"));
                    Assert.True(text.TextLayout.Width <= text.Bounds.Width + 1, what + " is wider than its place");
                    var holder = text.GetVisualAncestors().OfType<Control>().FirstOrDefault(c => c is Button or CheckBox) ?? footer;
                    var bounds = new Rect(text.Bounds.Size).TransformToAABB(text.TransformToVisual(holder)!.Value);
                    Assert.True(bounds.Left >= -1 && bounds.Right <= holder.Bounds.Width + 1, what + " runs out of " + holder.GetType().Name);
                    if (holder is Button)
                        Assert.True(text.TextLayout.TextLines.Count == 1, what + " breaks onto another line");
                }
                // Every button and box in the window is inside it.
                foreach (var control in window.GetVisualDescendants().OfType<Control>().Where(c => c is Button or CheckBox or TextBox && c.IsEffectivelyVisible
                             && c.GetVisualAncestors().OfType<ScrollViewer>().FirstOrDefault()?.Name != "Fields"))
                {
                    var at = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);
                    Assert.True(at.Left >= -1 && at.Right <= window.Bounds.Width + 1, $"{language}: {control} runs out of the window");
                }
                RenderTests.Save(window, $"metadata-{(installed ? "edit" : own is not null ? own.CanWrite ? "common" : "common-locked" : cleans ? "clean" : "readonly")}-{language}.png");
            }
            finally
            {
                languages.SetLanguage("en");
                window.Close();
            }
        }

        (MetadataWindow, MetadataViewModel) OpenWithout(OwnFields? own)
        {
            var vm = CreateWithout(new MetadataLook(true, true, true), files: 2, own: own).Vm;
            return (Shown(vm, rightToLeft), vm);
        }
    }

    [AvaloniaFact]
    public void Values_keep_their_own_order_in_a_right_to_left_UI_and_are_plain_left_to_right()
    {
        var (vm, _, _) = Create();
        var latitude = Row(vm, "GPS:GPSLatitude");
        Assert.Equal(latitude.Value, latitude.ShownValue);

        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = new System.Globalization.CultureInfo("ar");
            Assert.Equal("\u206845 deg 30' 6.12\" N\u2069", latitude.ShownValue);
            Assert.Equal("\u2068Smith, John\u2069\n\u2068Kim\u2069", Row(vm, "XMP-dc:Creator").ShownValue);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentUICulture = culture;
        }
    }

    // ───────── Many fields: only the rows on screen are laid out ─────────

    /// <summary>One line, six lines (as many as a row shows), and a list of three, by turns.</summary>
    private static List<MetadataField> MixedHeights(int count) =>
    [
        .. Enumerable.Range(0, count).Select(i => (i % 3) switch
        {
            0 => new MetadataField("XMP", "XMP-dc", $"Tag{i}", $"value {i}", true),
            1 => new MetadataField("XMP", "XMP-dc", $"Tag{i}", string.Join("\n", Enumerable.Range(1, 6).Select(line => $"line {line} of {i}")), true),
            _ => new MetadataField("XMP", "XMP-dc", $"Tag{i}", ["one", "two", $"three of {i}"], true, true),
        }),
    ];

    /// <summary>The row at the top of what the list shows, and how far below the list's top it starts.</summary>
    private static (string Key, double Y) TopRow(Window window)
    {
        var row = RowsLaidOut(window).Where(row => OnScreen(window, row)).MinBy(row => row.TranslatePoint(default, FieldList(window))!.Value.Y)!;
        return (KeyOf(row), row.TranslatePoint(default, FieldList(window))!.Value.Y);
    }

    private static string? FocusedKey(Window window) => ((Focused(window) as Control)?.DataContext as MetadataRowViewModel)?.Field.Key;

    [AvaloniaFact]
    public void A_change_keeps_the_rows_shown_among_rows_of_different_heights()
    {
        var (window, vm) = Showing(MixedHeights(600));
        try
        {
            var list = FieldList(window);
            list.Offset = new Vector(0, 12_345);
            RenderTests.Pump();
            var top = TopRow(window);

            // The list made again: the language changed and back, a field added and dropped.
            var languages = AppHost.Get<LocalizationService>();
            languages.SetLanguage("de");
            RenderTests.Pump();
            Assert.Equal(top, TopRow(window));
            languages.SetLanguage("en");
            RenderTests.Pump();
            Assert.Equal(top, TopRow(window));

            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();
            list.Offset = new Vector(0, 12_345);
            RenderTests.Pump();
            top = TopRow(window);
            vm.Items.OfType<MetadataRowViewModel>().Single(r => r.Field.Key == "XMP-dc:Rights").CancelEditCommand.Execute(null);
            RenderTests.Pump();
            Assert.DoesNotContain(vm.Items, item => item is MetadataRowViewModel { Field.Key: "XMP-dc:Rights" });
            Assert.Equal(top, TopRow(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(0)]
    [InlineData(20)]
    public void A_change_near_the_top_keeps_the_first_group_header_where_it_was(int scrolled)
    {
        // The item at the top is a group's header (taller than a row here: GPS's has its warning), above the first row.
        var (window, _, _) = Open(files: 2, installed: true);
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            var list = FieldList(window);
            var items = window.FindControl<ItemsControl>("FieldItems")!;
            list.Offset = new Vector(0, scrolled);
            RenderTests.Pump();
            foreach (var language in new[] { "de", "en" })
            {
                languages.SetLanguage(language);
                RenderTests.Pump();
                Assert.Equal(scrolled, list.Offset.Y, 1);
                Assert.Equal(-scrolled, items.ContainerFromIndex(0)!.TranslatePoint(default, list)!.Value.Y, 1);
            }
        }
        finally
        {
            languages.SetLanguage("en");
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_rows_shown_stay_when_the_item_at_the_top_is_the_one_that_goes()
    {
        // An added field left empty is dropped when its box closes: here it is the item at the top of what is shown. A
        // group after Dublin Core leaves room below it to be scrolled to the top.
        var (window, vm) = Showing([.. MixedHeights(600), .. MixedHeights(600).Select(f => f with { Group = "XMP-xmp" })], "many.png");
        try
        {
            var list = FieldList(window);
            var items = window.FindControl<ItemsControl>("FieldItems")!;
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();
            var added = vm.Items.OfType<MetadataRowViewModel>().Single(r => r.Field.Key == "XMP-dc:Rights");
            var index = vm.Items.ToList().IndexOf(added);
            var at = items.ContainerFromIndex(index)!.TranslatePoint(default, list)!.Value.Y;
            list.Offset = new Vector(0, list.Offset.Y + at);
            RenderTests.Pump();
            Assert.Equal("XMP-dc:Rights", TopRow(window).Key);
            var below = RowsLaidOut(window).Where(row => OnScreen(window, row) && KeyOf(row) != "XMP-dc:Rights")
                .Select(row => (Key: KeyOf(row), Y: row.TranslatePoint(default, list)!.Value.Y)).MinBy(row => row.Y);

            added.CancelEditCommand.Execute(null);
            RenderTests.Pump();

            Assert.DoesNotContain(vm.Items, item => item is MetadataRowViewModel { Field.Key: "XMP-dc:Rights" });
            var row = RowsLaidOut(window).SingleOrDefault(r => KeyOf(r) == below.Key && OnScreen(window, r));
            Assert.True(row is not null, $"{below.Key} is no longer on screen; {TopRow(window).Key} is at the top");
            Assert.Equal(below.Y, row.TranslatePoint(default, list)!.Value.Y, 1);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void The_row_with_the_keyboard_keeps_it_while_scrolled_away()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            var list = FieldList(window);
            ValueButton(window, "XMP-dc:Tag0").Focus(NavigationMethod.Tab);
            // A little at a time, as a wheel does.
            for (var y = 0; y <= 20_000; y += 340)
            {
                list.Offset = new Vector(0, y);
                RenderTests.Pump();
            }
            Assert.Equal("XMP-dc:Tag0", FocusedKey(window));

            // Tab goes on from it, in the list.
            Key(window, Avalonia.Input.Key.Tab);
            RenderTests.Pump();
            Assert.True(InTheList(window), $"Tab after a scroll went to {Focused(window)}");
            Assert.True(FocusedKey(window) is "XMP-dc:Tag0" or "XMP-dc:Tag1", $"focus on {FocusedKey(window)}");
            Assert.True(OnScreen(window, (Control)Focused(window)!));

            // Page Down, again and again.
            for (var i = 0; i < 3; i++)
            {
                var before = list.Offset.Y;
                Key(window, Avalonia.Input.Key.PageDown);
                RenderTests.Pump();
                Assert.True(list.Offset.Y > before, $"Page Down {i + 1} left the list at {list.Offset.Y}");
            }
            Assert.Equal(0, vm.ChangeCount);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// A key pressed on the row with the keyboard while it is scrolled away, and where the focus goes.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("Enter in the box")]
    [InlineData("Esc in the box")]
    [InlineData("Enter on the value")]
    [InlineData("Space on the value")]
    [InlineData("Space on ×, then on the arrow")]
    [InlineData("Space on Add field")]
    public void A_key_on_the_row_with_the_keyboard_while_scrolled_away_keeps_it_there(string what)
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            if (what == "Space on Add field")
            {
                // The group's end, at the list's end, and the menu it opens beside it, not off screen.
                var bottom = FieldList(window);
                bottom.ScrollToEnd();
                RenderTests.Pump();
                var add = window.GetVisualDescendants().OfType<Button>().Single(b => b.DataContext is MetadataGroupEndViewModel { Group.Raw: "XMP-dc" } && b.IsEffectivelyVisible);
                add.Focus(NavigationMethod.Tab);
                for (var y = bottom.Offset.Y; y >= bottom.Offset.Y - 20_000; y -= 340)
                {
                    bottom.Offset = new Vector(0, Math.Max(0, y));
                    RenderTests.Pump();
                }
                Assert.False(OnScreen(window, add));
                Key(window, Avalonia.Input.Key.Space);
                RenderTests.Pump();
                Assert.True(add.Flyout?.IsOpen, "Space didn't open the menu");
                Assert.True(OnScreen(window, add), "the menu opened beside Add field off screen");
                add.Flyout!.Hide();
                return;
            }
            var row = Row(vm, "XMP-dc:Tag0");
            var inTheBox = what.EndsWith("in the box", StringComparison.Ordinal);
            if (what.StartsWith("Space on ×", StringComparison.Ordinal))
                window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("remove") && b.DataContext == row).Focus(NavigationMethod.Tab);
            else
                ValueButton(window, "XMP-dc:Tag0").Focus(NavigationMethod.Tab);
            if (inTheBox)
            {
                Key(window, Avalonia.Input.Key.Enter);
                RenderTests.Pump();
                Assert.IsType<TextBox>(Focused(window)).SelectAll();
                window.KeyTextInput("Nikon");
            }
            var list = FieldList(window);
            for (var y = 0; y <= 20_000; y += 340)
            {
                list.Offset = new Vector(0, y);
                RenderTests.Pump();
            }

            void Then(Func<object?, bool> focusIsRight)
            {
                RenderTests.Pump();
                Assert.True(focusIsRight(Focused(window)), $"{what}: focus on {Focused(window)}");
                Assert.True(OnScreen(window, (Control)Focused(window)!), $"{what}: the focus is off screen");
            }
            var onTheValue = (object? f) => f is Button b && b.Classes.Contains("value") && b.DataContext == row;
            switch (what)
            {
                case "Enter in the box":
                    Key(window, Avalonia.Input.Key.Enter);
                    Then(onTheValue);
                    Assert.Equal("Nikon", row.Value);
                    break;
                case "Esc in the box":
                    Key(window, Avalonia.Input.Key.Escape);
                    Then(onTheValue);
                    Assert.Equal("value 0", row.Value);
                    break;
                case "Enter on the value":
                    Key(window, Avalonia.Input.Key.Enter);
                    Then(f => f is TextBox { DataContext: MetadataRowViewModel { IsEditing: true } r } && r == row);
                    break;
                case "Space on the value":
                    Key(window, Avalonia.Input.Key.Space);
                    Then(f => f is TextBox { DataContext: MetadataRowViewModel { IsEditing: true } r } && r == row);
                    break;
                default:
                    Key(window, Avalonia.Input.Key.Space);
                    Then(f => f is Button b && b.Command == row.UndoCommand);
                    Assert.True(row.IsRemoved);
                    for (var y = list.Offset.Y; y <= list.Offset.Y + 20_000; y += 340)
                    {
                        list.Offset = new Vector(0, y);
                        RenderTests.Pump();
                    }
                    Key(window, Avalonia.Input.Key.Space);
                    Then(f => f is Button b && b.Classes.Contains("remove") && b.DataContext == row);
                    Assert.False(row.IsRemoved);
                    break;
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(20)]
    [InlineData(40)]
    public void A_click_on_x_of_a_tall_row_with_the_keyboard_partly_scrolled_away_removes_it(double hidden)
    {
        var (window, vm) = Showing(MixedHeights(90));
        try
        {
            window.Activate();
            var row = Row(vm, "XMP-dc:Tag22");
            FieldList(window).Offset = new Vector(0, 1500);
            RenderTests.Pump();
            ValueButton(window, "XMP-dc:Tag22").Focus(NavigationMethod.Tab);
            RenderTests.Pump();
            var list = FieldList(window);
            var grid = RowsLaidOut(window).Single(g => KeyOf(g) == "XMP-dc:Tag22");
            var top = grid.TranslatePoint(default, list)!.Value.Y + list.Offset.Y;
            // Its lower part below the list's bottom edge, × still whole on screen.
            list.Offset = new Vector(0, Math.Max(0, top + grid.Bounds.Height - hidden - list.Viewport.Height));
            RenderTests.Pump();
            var remove = window.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("remove") && b.DataContext == row);
            Assert.True(OnScreen(window, remove), "× is off screen");
            // Its left edge: at its middle the list's scroll bar lies over it.
            var at = remove.TranslatePoint(new Point(3, remove.Bounds.Height / 2), window)!.Value;
            var before = list.Offset.Y;
            window.MouseMove(at);
            window.MouseDown(at, MouseButton.Left);
            RenderTests.Pump();
            window.MouseUp(at, MouseButton.Left);
            RenderTests.Pump();
            Assert.True(row.IsRemoved, $"the click on × did nothing (the list moved from {before} to {list.Offset.Y})");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void An_empty_field_just_added_and_scrolled_out_of_view_stays_with_its_box_open()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            var list = FieldList(window);
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();
            Assert.IsType<TextBox>(Focused(window));

            // Up a little at a time, until it has gone, and back.
            var start = list.Offset.Y;
            for (var y = start; y >= start - 3000; y -= 100)
            {
                list.Offset = new Vector(0, y);
                RenderTests.Pump();
            }
            Assert.Contains(vm.Items, item => item is MetadataRowViewModel { Field.Key: "XMP-dc:Rights", IsEditing: true });
            Assert.Equal("XMP-dc:Rights", FocusedKey(window));
            list.ScrollToEnd();
            RenderTests.Pump();
            Assert.IsType<TextBox>(Focused(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(Avalonia.Input.Key.Down)]
    [InlineData(Avalonia.Input.Key.Up)]
    [InlineData(Avalonia.Input.Key.Home)]
    [InlineData(Avalonia.Input.Key.End)]
    public void Arrow_keys_Home_and_End_in_a_row_leave_the_list_as_it_is(Key key)
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            var list = FieldList(window);
            // On a value, and in its box (one line: the caret has nowhere to go up or down).
            foreach (var inBox in new[] { false, true })
            {
                ValueButton(window, "XMP-dc:Tag3").Focus(NavigationMethod.Tab);
                if (inBox)
                {
                    Key(window, Avalonia.Input.Key.Enter);
                    RenderTests.Pump();
                    Assert.IsType<TextBox>(Focused(window));
                }
                var focused = Focused(window);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Key(window, key);
                RenderTests.Pump();
                Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"{key} took {clock.Elapsed}");
                Assert.Equal(0, list.Offset.Y);
                Assert.Same(focused, Focused(window));
                if (inBox)
                    Key(window, Avalonia.Input.Key.Escape);
            }
            Assert.Equal(0, vm.ChangeCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Tab_from_a_search_that_matches_nothing_goes_on_to_the_footer()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            ValueButton(window, "XMP-dc:Tag2").Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.F, RawInputModifiers.Meta);
            var search = window.FindControl<TextBox>("Search")!;
            Assert.Same(search, Focused(window));
            window.KeyTextInput("nothing has this");
            Wait(() => vm.Items.Count < 3000);
            RenderTests.Pump();

            Key(window, Avalonia.Input.Key.Tab);
            Assert.NotSame(search, Focused(window));
            Assert.False(InTheList(window));
            Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
            Assert.Same(search, Focused(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Much_text_on_few_rows_waits_for_a_pause_in_the_typing()
    {
        var vm = Reading(OneGroupOf(100, new string('a', 32 * 1024)), "text.jpg");
        Wait(() => !vm.IsBusy, 30);
        var items = vm.Items.Count;

        vm.SearchText = "b";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(items, vm.Items.Count);
        Wait(() => vm.Items.Count < items);
    }

    [AvaloniaFact]
    public void A_file_at_the_text_limit_opens_in_the_window_and_scrolls()
    {
        // Mixed scripts, each value as long as a row shows: the most text, and the costliest to lay out.
        string[] parts = ["Old Port at sunset ", "مرحبا بالعالم ", "नमस्ते दुनिया ", "東京の夕焼け ", "สวัสดีชาวโลก ", "😀🌇 "];
        var value = string.Concat(Enumerable.Range(0, 4000).Select(i => parts[i % parts.Length]))[..MetadataRowViewModel.LongestShown];
        var count = MetadataViewModel.ShownTextLimit / MetadataRowViewModel.LongestShown;
        var (window, vm) = Showing(OneGroupOf(count, value));
        try
        {
            Assert.Empty(vm.Problems);
            FieldList(window).ScrollToEnd();
            RenderTests.Pump();
            Assert.Contains(RowsLaidOut(window), row => KeyOf(row) == $"XMP-dc:Tag{count - 1}" && OnScreen(window, row));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_screen_reader_gets_the_rows_on_screen_in_the_lists_order_after_a_scroll()
    {
        var (window, _) = Showing(OneGroupOf(3000));
        try
        {
            // The values a screen reader reaches, in the order it reaches them.
            var spoken = new List<string>();
            void Walk(Avalonia.Automation.Peers.AutomationPeer peer)
            {
                if (peer.GetName() is { } name && name.StartsWith("Tag", StringComparison.Ordinal) && name.Contains(':'))
                    spoken.Add(name);
                foreach (var child in peer.GetChildren())
                    Walk(child);
            }
            var items = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(window.FindControl<ItemsControl>("FieldItems")!);
            var list = FieldList(window);
            list.Offset = new Vector(0, 20_000);
            RenderTests.Pump();
            // Read once already, as a screen reader would have, before the rows are laid out again.
            Walk(items);
            // Up a little at a time: rows laid out above the others, in the panel's own order.
            for (var y = 20_000; y >= 18_000; y -= 340)
            {
                list.Offset = new Vector(0, y);
                RenderTests.Pump();
            }
            spoken.Clear();
            Walk(items);
            Assert.True(spoken.Count > 10, $"{spoken.Count} rows given");
            Assert.Equal(spoken.OrderBy(name => int.Parse(name["Tag".Length..name.IndexOf(':')])), spoken);

            // And nothing between the list and its rows, as with any panel: no unnamed element to pass on the way.
            var panel = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(window.FindControl<ItemsControl>("FieldItems")!.ItemsPanelRoot!);
            Assert.False(panel.IsControlElement());
            Assert.False(panel.IsContentElement());
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary><paramref name="count"/> Dublin Core fields, each <paramref name="value"/> or "value n".</summary>
    private static List<MetadataField> OneGroupOf(int count, string? value = null) =>
        [.. Enumerable.Range(0, count).Select(i => new MetadataField("XMP", "XMP-dc", $"Tag{i}", value ?? $"value {i}", true))];

    private static readonly string[] PageTags =
    [
        "ImageWidth", "ImageHeight", "BitsPerSample", "Compression", "PhotometricInterpretation", "FillOrder", "StripOffsets",
        "Orientation", "SamplesPerPixel", "RowsPerStrip", "StripByteCounts", "PlanarConfiguration", "ResolutionUnit", "Predictor",
        "SampleFormat",
    ];

    /// <summary>
    /// What ExifTool 12.58 reads from a TIFF of <paramref name="pages"/> pages, each with its colour profile, in its
    /// order (of 200 pages, 10,804 fields shown, here 10,801): File first, then each page's IFD with its 15 tags and
    /// the profile's 39 in four groups of their own, numbered from the second page.
    /// </summary>
    private static List<MetadataField> TiffOf(int pages)
    {
        var fields = new List<MetadataField> { new("File", "File", "FileType", "TIFF", false) };
        for (var page = 0; page < pages; page++)
        {
            fields.AddRange(PageTags.Select(tag => new MetadataField("EXIF", $"IFD{page}", tag, "1", true)));
            var n = page == 0 ? "" : $"{page + 1}";
            foreach (var (group, tags) in new[] { ($"ICC-header{n}", 16), ($"ICC_Profile{n}", 15), ($"ICC-view{n}", 3), ($"ICC-meas{n}", 5) })
                fields.AddRange(Enumerable.Range(0, tags).Select(i => new MetadataField("ICC_Profile", group, $"Profile{i}", "x", false)));
        }
        return fields;
    }

    private (MetadataWindow Window, MetadataViewModel Vm) Showing(IReadOnlyList<MetadataField> fields, params string[] files)
    {
        var vm = Reading(fields, files.Length > 0 ? files : ["many.jpg"]);
        Wait(() => !vm.IsBusy, 60);
        return (Shown(vm), vm);
    }

    /// <summary>The rows the window has laid out (each a row of the list on screen, or next to it).</summary>
    private static List<Grid> RowsLaidOut(Window window) =>
        [.. window.GetVisualDescendants().OfType<Grid>().Where(g => g.Classes.Contains("row") && g.IsEffectivelyVisible)];

    private static ScrollViewer FieldList(Window window) => window.FindControl<ScrollViewer>("Fields")!;

    /// <summary><paramref name="control"/> is inside what the field list shows.</summary>
    private static bool OnScreen(Window window, Control control)
    {
        var list = FieldList(window);
        var at = new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(list)!.Value);
        return at.Top >= -1 && at.Bottom <= list.Viewport.Height + 1;
    }

    private static string KeyOf(Grid row) => ((MetadataRowViewModel)row.DataContext!).Field.Key;

    [AvaloniaFact]
    public void Three_thousand_fields_in_one_group_open_with_only_the_rows_on_screen_laid_out()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            Assert.Empty(vm.Problems);
            var laidOut = RowsLaidOut(window);
            Assert.InRange(laidOut.Count, 1, 100);
            Assert.Contains(laidOut, row => KeyOf(row) == "XMP-dc:Tag0");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_TIFF_of_200_pages_opens_with_every_page_and_its_end_is_reached()
    {
        var (window, vm) = Showing(TiffOf(200), "scan.tif");
        try
        {
            Assert.Empty(vm.Problems);
            Assert.InRange(RowsLaidOut(window).Count, 1, 100);

            FieldList(window).ScrollToEnd();
            RenderTests.Pump();

            // Every page's group, File last and the last page's profile before it, on screen at the end.
            Assert.Equal(200, vm.Groups.Count(g => g.Raw.StartsWith("IFD", StringComparison.Ordinal)));
            var lastProfile = vm.Items.OfType<MetadataRowViewModel>().Last(r => r.Field.Group == "ICC-meas200").Field.Key;
            var laidOut = RowsLaidOut(window);
            Assert.Contains(laidOut, row => KeyOf(row) == "File:FileType" && OnScreen(window, row));
            Assert.Contains(laidOut, row => KeyOf(row) == lastProfile && OnScreen(window, row));
            Assert.InRange(laidOut.Count, 1, 100);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(12)]
    [InlineData(200)]
    public void A_TIFF_of_many_pages_lists_them_in_order_each_followed_by_its_profile(int pages)
    {
        var vm = Reading(TiffOf(pages), "scan.tif");
        Wait(() => !vm.IsBusy, 60);

        Assert.Equal(PagesInOrder(pages), vm.Groups.Select(g => g.Raw));

        // A search keeps the order: one line per page (after a pause in the typing, for this many rows).
        vm.SearchText = "Image Width";
        Wait(() => vm.Groups.Count == pages);
        Assert.Equal(Enumerable.Range(0, pages).Select(page => $"IFD{page}"), vm.Groups.Select(g => g.Raw));
        vm.Dispose();
    }

    /// <summary>
    /// The groups of <see cref="TiffOf"/> as the window lists them: the named groups first (the first page's IFD is
    /// Camera, then Description and Keywords to add to), the first page's profile, then each other page with its own,
    /// as in the file (not IFD1, IFD10, IFD11, IFD2 …, with every profile before them), and File last.
    /// </summary>
    private static string[] PagesInOrder(int pages)
    {
        static string[] Profile(string n) => [$"ICC-header{n}", $"ICC_Profile{n}", $"ICC-view{n}", $"ICC-meas{n}"];
        return
        [
            "IFD0", "XMP-dc", "IPTC", .. Profile(""),
            .. Enumerable.Range(1, pages - 1).SelectMany(page => Profile($"{page + 1}").Prepend($"IFD{page}")),
            "File",
        ];
    }

    /// <summary>
    /// What ExifTool 12.58 reads from an MP4 of ten tracks (a picture and nine sounds), in its order: two groups Filee
    /// leaves out, File, the movie's own fields, each track's, the encoder, and another group left out.
    /// </summary>
    private static List<MetadataField> VideoOf10Tracks()
    {
        static IEnumerable<MetadataField> Group(string family, string group, int tags) =>
            Enumerable.Range(0, tags).Select(i => new MetadataField(family, group, $"Tag{i}", "1", false));
        return
        [
            new("ExifTool", "ExifTool", "ExifToolVersion", "12.58", false), .. Group("File", "System", 7),
            .. Group("File", "File", 3), .. Group("QuickTime", "QuickTime", 22), .. Group("QuickTime", "Track1", 32),
            .. Enumerable.Range(2, 9).SelectMany(track => Group("QuickTime", $"Track{track}", 21)),
            .. Group("QuickTime", "ItemList", 1), .. Group("Composite", "Composite", 4),
        ];
    }

    [AvaloniaFact]
    public void A_video_of_ten_tracks_lists_them_in_order()
    {
        var vm = Reading(VideoOf10Tracks(), "clip.mp4");
        Wait(() => !vm.IsBusy);

        // Description (to add to) first, then the tracks as in the file: Track10 after Track9, not after Track1.
        Assert.Equal(["XMP-dc", "QuickTime", .. Enumerable.Range(1, 10).Select(track => $"Track{track}"), "ItemList", "File"], vm.Groups.Select(g => g.Raw));
        vm.Dispose();
    }

    [AvaloniaFact]
    public void The_files_order_stays_when_the_list_is_made_again()
    {
        var vm = Reading(TiffOf(12), "scan.tif");
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);
        void SameOrder() => Assert.Equal(PagesInOrder(12), vm.Groups.Select(g => g.Raw));
        SameOrder();
        var languages = AppHost.Get<LocalizationService>();
        try
        {
            // What makes the list again: a field added, that field removed, another language.
            var groups = vm.Groups;
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Title");
            Assert.NotSame(groups, vm.Groups);
            SameOrder();
            var title = Row(vm, "XMP-dc:Title");
            title.Value = "Scan";
            title.CommitCommand.Execute(null);
            groups = vm.Groups;
            title.RemoveCommand.Execute(null);
            Assert.NotSame(groups, vm.Groups);
            Assert.DoesNotContain(vm.Groups.SelectMany(g => g.Rows), r => r.Field.Key == "XMP-dc:Title");
            SameOrder();
            groups = vm.Groups;
            languages.SetLanguage("de");
            Assert.NotSame(groups, vm.Groups);
            Assert.Equal("Kamera", vm.Groups[0].Title);
            SameOrder();
        }
        finally
        {
            languages.SetLanguage("en");
        }
        SameOrder();
        vm.Dispose();
    }

    [AvaloniaFact]
    public void Each_file_is_listed_in_its_own_order()
    {
        var reads = new Dictionary<string, List<MetadataField>> { ["scan.tif"] = TiffOf(12), ["clip.mp4"] = VideoOf10Tracks() };
        var vm = new MetadataViewModel(Files("scan.tif", "clip.mp4"), Tool(), AppHost.Get<ILocalizer>(), AppHost.Get<UserDataStore>(),
            new MetadataEngines
            {
                Locate = () => "/fake/exiftool",
                Read = (_, file, _) => Task.FromResult<IReadOnlyList<MetadataField>>(reads[Path.GetFileName(file)]),
            }, (_, _) => { });
        Wait(() => !vm.IsBusy && vm.Groups.Count > 0);
        Assert.Equal(PagesInOrder(12), vm.Groups.Select(g => g.Raw));

        vm.SkipCommand.Execute(null);
        Wait(() => vm.CurrentIndex == 1 && !vm.IsBusy);

        Assert.Equal(["XMP-dc", "QuickTime", .. Enumerable.Range(1, 10).Select(track => $"Track{track}"), "ItemList", "File"], vm.Groups.Select(g => g.Raw));
        vm.Dispose();
    }

    [AvaloniaFact]
    public void Search_filters_the_one_list_keeping_the_headers_of_groups_with_a_match()
    {
        var (vm, _, _) = Create();
        string Describe(object item) => item switch
        {
            MetadataGroupViewModel group => $"[{group.Raw}]",
            MetadataRowViewModel row => row.Field.Key,
            MetadataGroupEndViewModel end => $"[/{end.Group.Raw}]",
            _ => item.GetType().Name,
        };

        vm.SearchText = "iphone";

        Assert.Equal(["[IFD0]", "IFD0:Model", "[/IFD0]"], vm.Items.Select(Describe));

        vm.SearchText = "orientation";

        Assert.Equal(["[IFD0]", "IFD0:Orientation", "[/IFD0]", "[XMP-tiff]", "XMP-tiff:Orientation", "[/XMP-tiff]"], vm.Items.Select(Describe));

        vm.SearchText = "";

        // Every row of every group, each group between its header and its end.
        Assert.Equal(vm.Groups.SelectMany(g => new[] { $"[{g.Raw}]" }.Concat(g.Rows.Select(r => r.Field.Key)).Append($"[/{g.Raw}]")), vm.Items.Select(Describe));
    }

    [AvaloniaFact]
    public void A_new_list_starts_at_its_top_but_a_change_to_a_row_keeps_the_place()
    {
        var (window, vm) = Showing(OneGroupOf(3000), "first.jpg", "second.jpg");
        try
        {
            var list = FieldList(window);
            void ScrollDown()
            {
                list.Offset = new Vector(0, 20_000);
                RenderTests.Pump();
                Assert.Equal(20_000, list.Offset.Y, 1);
            }

            ScrollDown();
            vm.SearchText = "Tag1";
            Wait(() => vm.Items.Count < 3000);
            RenderTests.Pump();
            Assert.Equal(0, list.Offset.Y);

            list.Offset = new Vector(0, 2_000);
            RenderTests.Pump();
            Assert.True(list.Offset.Y > 0);
            vm.SearchText = "";
            Wait(() => vm.Items.Count > 3000);
            RenderTests.Pump();
            Assert.Equal(0, list.Offset.Y);

            ScrollDown();
            var row = Row(vm, "XMP-dc:Tag5");
            row.RemoveCommand.Execute(null);
            row.UndoCommand.Execute(null);
            row.Value = "changed";
            RenderTests.Pump();
            Assert.Equal(20_000, list.Offset.Y, 1);

            // The list made again, in the same order: the language changed, a field added and left empty. The same rows
            // stay on screen (the offset may move by what the rows not laid out are reckoned to take).
            var top = TopRow(window);
            var languages = AppHost.Get<LocalizationService>();
            languages.SetLanguage("de");
            try
            {
                RenderTests.Pump();
                Assert.Equal(top, TopRow(window));
            }
            finally
            {
                languages.SetLanguage("en");
            }
            RenderTests.Pump();
            Assert.Equal(top, TopRow(window));
            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();
            ScrollDown();
            top = TopRow(window);
            vm.Items.OfType<MetadataRowViewModel>().Single(r => r.Field.Key == "XMP-dc:Rights").CancelEditCommand.Execute(null);
            RenderTests.Pump();
            Assert.DoesNotContain(vm.Items, item => item is MetadataRowViewModel { Field.Key: "XMP-dc:Rights" });
            Assert.Equal(top, TopRow(window));

            vm.SkipCommand.Execute(null);
            Wait(() => vm.CurrentIndex == 1 && !vm.IsBusy, 60);
            RenderTests.Pump();
            Assert.Equal(0, list.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Rows_of_different_heights_are_all_reached_scrolling_down_and_back()
    {
        var (window, _) = Showing(MixedHeights(600));
        try
        {
            var list = FieldList(window);
            // A part of a screen at a time, down and back up: each row comes on screen, in the list's order.
            foreach (var down in new[] { true, false })
            {
                var seen = new List<string>();
                for (var step = 0; step < 2000; step++)
                {
                    foreach (var row in RowsLaidOut(window).Where(row => OnScreen(window, row)).OrderBy(row => row.TranslatePoint(default, list)!.Value.Y))
                        if (!seen.Contains(KeyOf(row)))
                            seen.Add(KeyOf(row));
                    var end = down ? list.Extent.Height - list.Viewport.Height : 0;
                    if (Math.Abs(list.Offset.Y - end) < 1)
                        break;
                    list.Offset = new Vector(0, down ? Math.Min(end, list.Offset.Y + list.Viewport.Height / 3) : Math.Max(0, list.Offset.Y - list.Viewport.Height / 3));
                    RenderTests.Pump();
                }
                // Down, in the list's order; up, each again (seen from the bottom of each screen up).
                var order = Enumerable.Range(0, 600).Select(i => $"XMP-dc:Tag{i}").ToList();
                Assert.Equal(order, down ? seen : [.. seen.OrderBy(key => int.Parse(key["XMP-dc:Tag".Length..]))]);
            }

            list.ScrollToEnd();
            RenderTests.Pump();
            Assert.Contains(RowsLaidOut(window), row => KeyOf(row) == "XMP-dc:Tag599" && OnScreen(window, row));
            Assert.Equal(list.Extent.Height - list.Viewport.Height, list.Offset.Y, 1);

            list.ScrollToHome();
            RenderTests.Pump();
            Assert.Contains(RowsLaidOut(window), row => KeyOf(row) == "XMP-dc:Tag0" && OnScreen(window, row));
            Assert.Equal(0, list.Offset.Y);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_row_removed_stays_struck_through_and_the_rows_that_reuse_its_place_dont()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            var list = FieldList(window);
            void EachRowShowsItsOwnState()
            {
                foreach (var grid in RowsLaidOut(window))
                {
                    var row = (MetadataRowViewModel)grid.DataContext!;
                    Assert.Equal(row.IsRemoved, grid.Classes.Contains("removed"));
                    var value = grid.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("value"));
                    Assert.Equal(row.IsChanged, value.Classes.Contains("changed"));
                }
            }

            Row(vm, "XMP-dc:Tag0").RemoveCommand.Execute(null);
            Row(vm, "XMP-dc:Tag22").Value = "edited";
            RenderTests.Pump();
            EachRowShowsItsOwnState();

            list.ScrollToEnd();
            RenderTests.Pump();
            Assert.DoesNotContain(RowsLaidOut(window), row => KeyOf(row) is "XMP-dc:Tag0" or "XMP-dc:Tag1" && OnScreen(window, row));
            EachRowShowsItsOwnState();

            list.ScrollToHome();
            RenderTests.Pump();
            Assert.Contains(RowsLaidOut(window), row => KeyOf(row) == "XMP-dc:Tag0" && row.Classes.Contains("removed"));
            EachRowShowsItsOwnState();

            // Remove everything takes the rows not laid out yet too.
            vm.RemoveAllCommand.Execute(null);
            list.ScrollToEnd();
            RenderTests.Pump();
            Assert.All(RowsLaidOut(window), row => Assert.True(row.Classes.Contains("removed"), KeyOf(row)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_value_being_typed_is_kept_when_its_row_scrolls_away()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            ValueButton(window, "XMP-dc:Tag0").Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.Enter);
            RenderTests.Pump();
            Assert.IsType<TextBox>(Focused(window)).SelectAll();
            window.KeyTextInput("Nikon");

            var list = FieldList(window);
            list.ScrollToEnd();
            RenderTests.Pump();
            list.ScrollToHome();
            RenderTests.Pump();

            // Still in its box, which Esc can still undo.
            Assert.Equal("Nikon", Assert.IsType<TextBox>(Focused(window)).Text);
            Assert.Equal("Nikon", Row(vm, "XMP-dc:Tag0").Value);
            Assert.Equal(1, vm.ChangeCount);
            Key(window, Avalonia.Input.Key.Escape);
            Assert.Equal("value 0", Row(vm, "XMP-dc:Tag0").Value);
            Assert.Equal(0, vm.ChangeCount);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void A_field_added_to_a_long_list_while_searching_takes_the_keyboard()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            vm.SearchText = "Tag2999";
            Wait(() => vm.Items.Count < 10);

            vm.Groups.Single(g => g.Raw == "XMP-dc").AddCommand.Execute("Rights");
            RenderTests.Pump();

            var box = Assert.IsType<TextBox>(Focused(window));
            Assert.Same(Row(vm, "XMP-dc:Rights"), box.DataContext);
            Assert.True(OnScreen(window, box));
            window.KeyTextInput("© Kim");
            Key(window, Avalonia.Input.Key.Enter);
            Assert.Equal("© Kim", Row(vm, "XMP-dc:Rights").Value);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Tab_goes_on_past_the_rows_laid_out_and_brings_each_on_screen()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            var first = RowsLaidOut(window).Select(KeyOf).ToHashSet();
            ValueButton(window, "XMP-dc:Tag0").Focus(NavigationMethod.Tab);

            // Each row has its value and its ×.
            for (var i = 0; i < 200; i++)
            {
                Key(window, Avalonia.Input.Key.Tab);
                RenderTests.Pump();
                var focused = Assert.IsAssignableFrom<Control>(Focused(window));
                Assert.True(focused.DataContext is MetadataRowViewModel, $"Tab {i + 1} left the rows for {focused}");
                Assert.True(OnScreen(window, focused), $"Tab {i + 1}: {((MetadataRowViewModel)focused.DataContext!).Field.Key} is off screen");
            }
            var reached = ((MetadataRowViewModel)((Control)Focused(window)!).DataContext!).Field.Key;
            Assert.Equal("XMP-dc:Tag100", reached);
            Assert.DoesNotContain(reached, first);
            // What a screen reader says for it, as for any row.
            Assert.Equal("Tag100: value 100", Avalonia.Automation.AutomationProperties.GetName(ValueButton(window, "XMP-dc:Tag100")));

            for (var i = 0; i < 200; i++)
            {
                Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
                RenderTests.Pump();
                var focused = Assert.IsAssignableFrom<Control>(Focused(window));
                Assert.True(OnScreen(window, focused), $"Shift+Tab {i + 1}: {focused} is off screen");
            }
            Assert.Same(ValueButton(window, "XMP-dc:Tag0"), Focused(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Tab_and_Shift_Tab_cross_a_group_header()
    {
        // Two groups with rows: Tab goes from the first group's last row, past its Add field and the second group's
        // header, to that group's first value; Shift+Tab goes back over the header.
        var fields = OneGroupOf(60).Concat(Enumerable.Range(0, 60).Select(i => new MetadataField("XMP", "XMP-xmp", $"Other{i}", $"other {i}", true))).ToList();
        var (window, vm) = Showing(fields, "many.png");
        try
        {
            window.Activate();
            Assert.Equal(2, vm.Groups.Count);
            var (first, second) = (vm.Groups[0], vm.Groups[1]);
            var firstStart = first.Rows[0].Field.Key;
            var (firstLast, firstBeforeLast) = (first.Rows[^1].Field.Key, first.Rows[^2].Field.Key);
            var (secondStart, secondNext) = (second.Rows[0].Field.Key, second.Rows[1].Field.Key);
            ValueButton(window, firstStart).Focus(NavigationMethod.Tab);
            var keys = new List<string>();
            for (var i = 0; i < 200 && keys.LastOrDefault() != secondNext; i++)
            {
                Key(window, Avalonia.Input.Key.Tab);
                RenderTests.Pump();
                var focused = Assert.IsAssignableFrom<Control>(Focused(window));
                Assert.True(InTheList(window), $"Tab {i + 1} left the list for {focused}");
                Assert.True(OnScreen(window, focused), $"Tab {i + 1}: {focused} is off screen");
                keys.Add(focused.DataContext switch { MetadataRowViewModel row => row.Field.Key, MetadataGroupEndViewModel end => "end " + end.Group.Raw, var other => $"{other}" });
            }
            Assert.Equal(secondNext, keys[^1]);
            var crossing = keys.IndexOf("end " + first.Raw);
            Assert.True(crossing > 0, string.Join(", ", keys));
            Assert.Equal([firstLast, "end " + first.Raw, secondStart], keys[(crossing - 1)..(crossing + 2)]);

            var back = new List<string>();
            for (var i = 0; i < 200 && back.LastOrDefault() != firstBeforeLast; i++)
            {
                Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
                RenderTests.Pump();
                var focused = Assert.IsAssignableFrom<Control>(Focused(window));
                Assert.True(InTheList(window), $"Shift+Tab {i + 1} left the list for {focused}");
                Assert.True(OnScreen(window, focused), $"Shift+Tab {i + 1}: {focused} is off screen");
                back.Add(focused.DataContext switch { MetadataRowViewModel row => row.Field.Key, MetadataGroupEndViewModel end => "end " + end.Group.Raw, var other => $"{other}" });
            }
            var over = back.IndexOf("end " + first.Raw);
            Assert.True(over > 0, string.Join(", ", back));
            Assert.Equal([secondStart, "end " + first.Raw, firstLast], back[(over - 1)..(over + 2)]);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Tab_goes_through_a_read_only_files_rows()
    {
        // A file Filee can't write: each row's value is selectable text, its only stop.
        var (window, vm) = Showing(OneGroupOf(3000), "song.mp3");
        try
        {
            window.Activate();
            Assert.False(vm.CanEdit);
            SelectableTextBlock Text(string key) => window.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Single(t => t.DataContext is MetadataRowViewModel row && row.Field.Key == key);
            Text("XMP-dc:Tag0").Focus(NavigationMethod.Tab);
            for (var i = 1; i <= 100; i++)
            {
                Key(window, Avalonia.Input.Key.Tab);
                RenderTests.Pump();
                var focused = Assert.IsType<SelectableTextBlock>(Focused(window));
                Assert.Equal($"XMP-dc:Tag{i}", ((MetadataRowViewModel)focused.DataContext!).Field.Key);
                Assert.True(OnScreen(window, focused), $"Tab {i}: off screen");
            }
            for (var i = 99; i >= 0; i--)
            {
                Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
                RenderTests.Pump();
                var focused = Assert.IsType<SelectableTextBlock>(Focused(window));
                Assert.Equal($"XMP-dc:Tag{i}", ((MetadataRowViewModel)focused.DataContext!).Field.Key);
                Assert.True(OnScreen(window, focused), $"Shift+Tab back to {i}: off screen");
            }
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>The control with the focus is one of the list's.</summary>
    private static bool InTheList(Window window) =>
        Focused(window) is Visual focused && focused.GetVisualAncestors().Contains(FieldList(window));

    [AvaloniaFact]
    public void Tab_comes_into_the_list_at_the_rows_on_screen_and_leaves_it_at_either_end_after_a_scroll()
    {
        var (window, vm) = Showing(OneGroupOf(3000));
        try
        {
            window.Activate();
            var list = FieldList(window);
            var search = window.FindControl<TextBox>("Search")!;
            // Scrolled a little at a time, so the rows laid out take each other's places in the panel.
            for (var y = 0; y <= 20_000; y += 340)
            {
                list.Offset = new Vector(0, y);
                RenderTests.Pump();
            }
            var top = RowsLaidOut(window).Where(row => OnScreen(window, row)).OrderBy(row => row.TranslatePoint(default, list)!.Value.Y).First();

            search.Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.Tab);
            RenderTests.Pump();
            Assert.True(InTheList(window), $"Tab from the search went to {Focused(window)}");
            Assert.Equal(KeyOf(top), ((MetadataRowViewModel)((Control)Focused(window)!).DataContext!).Field.Key);

            // Back, the row above it, in the list's order.
            Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
            RenderTests.Pump();
            var above = $"XMP-dc:Tag{int.Parse(KeyOf(top)["XMP-dc:Tag".Length..]) - 1}";
            Assert.Equal(above, ((MetadataRowViewModel)((Control)Focused(window)!).DataContext!).Field.Key);

            // The last row, its ×, the Add fields of the groups after it, and out.
            list.ScrollToEnd();
            RenderTests.Pump();
            ValueButton(window, "XMP-dc:Tag2999").Focus(NavigationMethod.Tab);
            object? last = null;
            for (var i = 0; i < 10 && InTheList(window); i++)
            {
                last = ((Control)Focused(window)!).DataContext;
                Key(window, Avalonia.Input.Key.Tab);
                RenderTests.Pump();
            }
            Assert.False(InTheList(window), $"Tab after the last row stayed in the list, on {Focused(window)}");
            Assert.Same(vm.Items[^1], last);

            // Back in at the bottom of what is on screen.
            Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
            RenderTests.Pump();
            Assert.Same(vm.Items[^1], ((Control)Focused(window)!).DataContext);

            // Out again, the list scrolled meanwhile, and back in: at the bottom of what it shows now, not where the
            // focus was.
            Key(window, Avalonia.Input.Key.Tab);
            RenderTests.Pump();
            Assert.False(InTheList(window));
            list.Offset = new Vector(0, 30_000);
            RenderTests.Pump();
            var bottom = RowsLaidOut(window).Where(row => OnScreen(window, row)).MaxBy(row => row.TranslatePoint(default, list)!.Value.Y)!;
            Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
            RenderTests.Pump();
            Assert.Equal(KeyOf(bottom), FocusedKey(window));

            // The first row, and out to the search.
            list.ScrollToHome();
            RenderTests.Pump();
            ValueButton(window, "XMP-dc:Tag0").Focus(NavigationMethod.Tab);
            Key(window, Avalonia.Input.Key.Tab, RawInputModifiers.Shift);
            RenderTests.Pump();
            Assert.Same(search, Focused(window));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Saving_after_Remove_everything_on_the_most_fields_goes_through_them_once()
    {
        var vm = Reading(OneGroupOf(MetadataViewModel.FieldLimit), "many.jpg");
        Wait(() => !vm.IsBusy, 60);
        vm.RemoveAllCommand.Execute(null);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var changes = vm.Changes();
        clock.Stop();

        Assert.True(changes is { RemoveAll: true, Remove.Count: 0 });
        // Every row against every other was about a minute (61.8 s).
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"{clock.Elapsed.TotalSeconds:0.0} s");
    }

    [AvaloniaFact]
    public void A_key_typed_among_the_most_fields_doesnt_make_every_value_again()
    {
        // As many lists of two entries as the window opens: each value is made from its entries.
        var vm = Reading([.. Enumerable.Range(0, MetadataViewModel.FieldLimit).Select(i => new MetadataField("XMP", "XMP-dc", $"Tag{i}", ["one", $"two {i}"], true, true))],
            "lists.jpg");
        Wait(() => !vm.IsBusy, 60);
        var row = Row(vm, "XMP-dc:Tag0");
        row.Value = "one\ntwo";

        var before = GC.GetAllocatedBytesForCurrentThread();
        row.Value = "one\ntwo x";
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(1, vm.ChangeCount);
        Assert.True(allocated < 1024 * 1024, $"{allocated:N0} bytes for one key");
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Light, true)]
    [InlineData(ThemeMode.Dark, false)]
    public void Screenshot(ThemeMode mode, bool installed)
    {
        TestServices.EnsureInitialized("en");
        var theme = AppHost.Get<ThemeService>();
        theme.Apply(new ThemeSettings { Mode = mode }, "en");
        try
        {
            var (vm, _, _) = Create(files: 3, installed);
            if (installed)
            {
                Row(vm, "IFD0:Software").RemoveCommand.Execute(null);
                var title = Row(vm, "XMP-dc:Title");
                title.EditCommand.Execute(null);
                title.Value = "Old Port at sunset, Montréal";
                title.CommitCommand.Execute(null);
            }
            var window = new MetadataWindow { DataContext = vm };
            theme.ApplyWindowClass(window);
            window.Show();
            RenderTests.Pump();
            if (installed)
            {
                var warning = window.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == AppHost.Get<ILocalizer>()["metadata.location_warning"]);
                // The privacy warning stands out from the captions around it.
                Assert.True(window.TryFindResource("WarningBrush", window.ActualThemeVariant, out var brush));
                Assert.Equal(brush, warning.Foreground);
            }
            RenderTests.Save(window, $"metadata-{(installed ? "edit" : "needs-exiftool")}-{mode.ToString().ToLowerInvariant()}.png");
            window.Close();
        }
        finally
        {
            theme.Apply(new ThemeSettings { Mode = ThemeMode.Light }, "en");
        }
    }
}
