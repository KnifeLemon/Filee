// VBA class and standard modules (.cls, .bas, #2704): read as plain source text, convert to .bas and .cls targets,
// LaTeX class files under the same .cls extension detected as LaTeX, fields, shared preset versions and schema 168.

using System.Text;
using Filee.Core.Formats;
using Filee.Core.Gallery;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class VbaFormatTests
{
    [Theory]
    [InlineData("Class1.cls")]
    [InlineData("CLASS1.CLS")]
    [InlineData("Module1.bas")]
    [InlineData("MODULE1.BAS")]
    public void Vba_modules_are_read_as_text_and_use_the_text_donut(string name)
    {
        Assert.Equal("vba", FormatRegistry.Detect(name)?.Id);
        Assert.Equal("vba", FormatRegistry.FindByExtension(Path.GetExtension(name))?.Id);
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);
    }

    [Fact]
    public void Vba_is_read_only_and_bas_and_cls_are_output_only_targets()
    {
        var vba = FormatRegistry.Get("vba");
        Assert.Equal(("VBA module", FormatCategory.Text, false, true), (vba.DisplayName, vba.Category, vba.Writable, vba.Readable));
        Assert.Equal(["cls", "bas"], vba.Extensions);
        Assert.Equal(FormatGrade.General, FormatFields.GradeOf(vba));
        Assert.Equal(["text"], FormatFields.Of(vba).Select(f => f.Id));
        Assert.True(FormatFields.IsShown("vba", Enum.GetNames<FormatCategory>().Select(n => n.ToLowerInvariant()).ToHashSet()));

        foreach (var (id, name, extension) in new[] { ("bas", "BAS (VBA module)", "bas"), ("cls", "CLS (VBA class module)", "cls") })
        {
            var target = FormatRegistry.Get(id);
            Assert.Equal((name, FormatCategory.Text, extension, true, false),
                (target.DisplayName, target.Category, target.PrimaryExtension, target.Writable, target.Readable));
            Assert.Equal(FormatGrade.General, FormatFields.GradeOf(target));
            Assert.Equal(["text"], FormatFields.Of(target).Select(f => f.Id));
            // Plain .bas and .cls files still open as the readable VBA format, never as an output-only target.
            Assert.Equal("vba", FormatRegistry.FindByExtension(extension)?.Id);
        }
    }

    [Fact]
    public void Missing_files_detect_by_extension_and_vba_content_by_header()
    {
        using var dir = new TempDir();
        var vba = Path.Combine(dir.Path, "Ledger.cls");
        File.WriteAllText(vba, "VERSION 1.0 CLASS\r\nBEGIN\r\n  MultiUse = -1\r\nEND\r\nAttribute VB_Name = \"Ledger\"\r\nOption Explicit\r\n");
        Assert.Equal("vba", FormatRegistry.Detect(vba)?.Id);

        // A LaTeX class file under the same extension is detected as LaTeX, not as a VBA module.
        var latex = Path.Combine(dir.Path, "report.cls");
        File.WriteAllText(latex, "% report class\n\\NeedsTeXFormat{LaTeX2e}\n\\ProvidesClass{report}\n\\LoadClass{article}\n");
        Assert.Equal("tex", FormatRegistry.Detect(latex)?.Id);

        // A VBA string holding a LaTeX command does not turn it into a class file.
        var quoted = Path.Combine(dir.Path, "Quoted.cls");
        File.WriteAllText(quoted, "VERSION 1.0 CLASS\r\nAttribute VB_Name = \"Quoted\"\r\nPrivate Sub Test()\r\n    Debug.Print \"\\ProvidesClass{x}\"\r\nEnd Sub\r\n");
        Assert.Equal("vba", FormatRegistry.Detect(quoted)?.Id);

        // Without the VERSION line (for example a pasted class module) no LaTeX directive still means VBA text.
        var headerless = Path.Combine(dir.Path, "Headerless.cls");
        File.WriteAllText(headerless, "Attribute VB_Name = \"Headerless\"\r\nOption Explicit\r\nPrivate Sub Class_Initialize()\r\nEnd Sub\r\n");
        Assert.Equal("vba", FormatRegistry.Detect(headerless)?.Id);
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf16le")]
    [InlineData("utf16be")]
    [InlineData("ansi")]
    public void LaTeX_classes_are_detected_in_utf8_utf16_and_ansi(string encoding)
    {
        using var dir = new TempDir();
        const string text = "\\NeedsTeXFormat{LaTeX2e}\n\\ProvidesClass{invoice}\n";
        var path = Path.Combine(dir.Path, "invoice.cls");
        File.WriteAllBytes(path, encoding switch
        {
            "utf8" => [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(text)],
            "utf16le" => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)],
            "utf16be" => [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(text)],
            _ => Encoding.Latin1.GetBytes(text),
        });
        Assert.Equal("tex", FormatRegistry.Detect(path)?.Id);
    }

    [Fact]
    public void Bas_and_cls_presets_are_in_the_palette_only_after_txt()
    {
        var presets = BuiltInData.CreatePresets();
        var ids = presets.Select(p => p.Id).ToList();
        Assert.Equal("bas", presets.Single(p => p.Id == "to-bas").TargetFormat);
        Assert.Equal("cls", presets.Single(p => p.Id == "to-cls").TargetFormat);
        Assert.Equal(ids.IndexOf("to-txt") + 1, ids.IndexOf("to-bas"));
        Assert.Equal(ids.IndexOf("to-bas") + 1, ids.IndexOf("to-cls"));
        Assert.DoesNotContain(BuiltInData.CreateProfiles(),
            p => p.PresetIds.Concat(p.BackPresetIds ?? []).Contains("to-bas") || p.PresetIds.Concat(p.BackPresetIds ?? []).Contains("to-cls"));
    }

    [Fact]
    public void Shared_preset_versions_mark_vba_modules_and_targets_as_the_next_release()
    {
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["vba"]);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["bas"]);
        Assert.Equal(SharedPresetVersions.Next, SharedPresetVersions.Formats["cls"]);
    }

    [Fact]
    public void Version_168_libraries_learn_vba_modules_and_get_the_presets_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        presets.RemoveAll(p => p.Id is "to-bas" or "to-cls");
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.RemoveAll(e => e is "cls" or "bas");
        profiles.Insert(0, new ToolbarProfile { Id = "my-macros", Extensions = ["CLS"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        var ids = presets.Select(p => p.Id).ToList();
        Assert.Equal(ids.IndexOf("to-txt") + 1, ids.IndexOf("to-bas"));
        Assert.Equal(ids.IndexOf("to-bas") + 1, ids.IndexOf("to-cls"));
        Assert.Contains("bas", text);
        Assert.DoesNotContain("cls", text); // the user's own donut already claims .cls
        Assert.False(SettingsMigrations.ApplyToLibrary(167, presets, profiles));
        Assert.False(SettingsMigrations.ApplyToLibrary(168, presets, profiles));
    }
}
