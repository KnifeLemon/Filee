// Lua, PowerShell, AutoHotkey and batch scripts, SQL and HiveQL, DBML database schemas, INI files, RouterOS exports, CSS
// style sheets, C, C++, C#, Dart and Java source files, Arduino / Processing sketches, JavaServer Pages templates and
// React components are plain text (issues #388, #368, #442, #607, #536, #630, #661, #660, #864, #828, #980, #997, #854,
// #1176, #1789, #2233, #2510), patches (#2500) and Tekla Structures reports (#2603), and so are CrossOver logs (#1383):
// recognised, and learnt by existing text donuts.

using Filee.Core.Formats;
using Filee.Core.Presets;
using Filee.Core.Profiles;
using Filee.Core.Settings;

namespace Filee.Core.Tests;

public class ScriptTextTests
{
    [Theory]
    [InlineData("init.lua")]
    [InlineData("site.css")]
    [InlineData("Backup.ps1")]
    [InlineData("Hotkeys.AHK")]
    [InlineData("desktop.ini")]
    [InlineData("router-export.rsc")]
    [InlineData("install.cmd")]
    [InlineData("query.sql")]
    [InlineData("main.c")]
    [InlineData("stdio.h")]
    [InlineData("Widget.CPP")]
    [InlineData("parser.cc")]
    [InlineData("parser.cxx")]
    [InlineData("vector.hpp")]
    [InlineData("vector.hh")]
    [InlineData("vector.hxx")]
    [InlineData("MyBot.cs")]
    [InlineData("main.dart")]
    [InlineData("daily_report.HQL")]
    [InlineData("shop.dbml")]
    [InlineData("HelloWorld.java")]
    [InlineData("Legacy.JAVA")]
    [InlineData("Blink.ino")]
    [InlineData("OldSketch.PDE")]
    [InlineData("Steam.cxlog")]
    [InlineData("Wine.CXLOG")]
    [InlineData("index.jsp")]
    [InlineData("Error.JSP")]
    [InlineData("App.jsx")]
    [InlineData("Widget.JSX")]
    [InlineData("App.tsx")]
    [InlineData("Widget.TSX")]
    [InlineData("logon.vbs")]
    [InlineData("0001-fix.patch")]
    [InlineData("changes.DIFF")]
    [InlineData("report.xsr")]
    [InlineData("REPORT.XSR")]
    public void Scripts_and_style_sheets_are_text(string name) => Assert.Equal("txt", FormatRegistry.Detect(name)?.Id);

    [Fact]
    public void Version_33_text_donuts_learn_them_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.RemoveAll(e => e is "lua" or "css");
        profiles.Insert(0, new ToolbarProfile { Id = "my-web", Name = "Web", Extensions = ["css"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(33, presets, profiles));

        var text = profiles.Single(p => p.Id == "text").Extensions;
        Assert.Contains("lua", text);
        Assert.DoesNotContain("css", text); // the user's own donut has it
        Assert.False(SettingsMigrations.ApplyToLibrary(33, presets, profiles));
    }

    [Fact]
    public void Version_38_text_donuts_learn_powershell_scripts()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.Remove("ps1");

        Assert.True(SettingsMigrations.ApplyToLibrary(38, presets, profiles));

        Assert.Contains("ps1", profiles.Single(p => p.Id == "text").Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(39, presets, profiles));
    }

    [Fact]
    public void Version_48_text_donuts_learn_sql_ahk_ini_rsc_and_cmd_without_taking_custom_claims()
    {
        string[] added = ["sql", "ahk", "ini", "rsc", "cmd"];
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.RemoveAll(added.Contains);
        profiles.Insert(0, new ToolbarProfile { Id = "my-router", Name = "Router", Extensions = ["rsc"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(48, presets, profiles));

        var text = profiles.Single(p => p.Id == "text").Extensions;
        Assert.All(added.Where(e => e != "rsc"), e => Assert.Contains(e, text));
        Assert.DoesNotContain("rsc", text); // the user's own donut has it
        Assert.False(SettingsMigrations.ApplyToLibrary(48, presets, profiles));
    }

    [Fact]
    public void Version_57_text_donuts_learn_c_cpp_and_cs_without_taking_custom_claims()
    {
        string[] added = ["c", "h", "cpp", "cc", "cxx", "hpp", "hh", "hxx", "cs"];
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.RemoveAll(added.Contains);
        profiles.Insert(0, new ToolbarProfile { Id = "my-trading", Name = "cTrader", Extensions = ["cs"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(57, presets, profiles));

        var text = profiles.Single(p => p.Id == "text").Extensions;
        Assert.All(added.Where(e => e != "cs"), e => Assert.Contains(e, text));
        Assert.DoesNotContain("cs", text); // the user's own donut has it
        Assert.False(SettingsMigrations.ApplyToLibrary(57, presets, profiles));
    }

    [Fact]
    public void Version_60_donuts_learn_dart_hql_and_kra_without_taking_custom_claims()
    {
        string[] added = ["dart", "hql", "kra"];
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        foreach (var profile in profiles)
            profile.Extensions.RemoveAll(added.Contains);
        profiles.Insert(0, new ToolbarProfile { Id = "my-hive", Name = "Hive", Extensions = ["hql"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(60, presets, profiles));

        var text = profiles.Single(p => p.Id == "text").Extensions;
        Assert.Contains("dart", text);
        Assert.DoesNotContain("hql", text); // the user's own donut has it
        Assert.Contains("kra", profiles.Single(p => p.Id == "images").Extensions);
        Assert.False(SettingsMigrations.ApplyToLibrary(60, presets, profiles));
    }

    [Fact]
    public void Version_64_text_donuts_learn_dbml_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("dbml");

        Assert.True(SettingsMigrations.ApplyToLibrary(64, presets, profiles));
        Assert.Contains("dbml", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(64, presets, profiles));

        text.Remove("dbml");
        profiles.Insert(0, new ToolbarProfile { Id = "my-schemas", Name = "Schemas", Extensions = ["dbml"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(64, presets, profiles));
        Assert.DoesNotContain("dbml", text); // the user's own donut has it
    }

    [Fact]
    public void A_java_file_uses_the_text_donut() =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["HelloWorld.java"])?.Id);

    [Fact]
    public void Version_70_text_donuts_learn_java_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("java");

        Assert.True(SettingsMigrations.ApplyToLibrary(70, presets, profiles));
        Assert.Contains("java", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(70, presets, profiles));

        text.Remove("java");
        profiles.Insert(0, new ToolbarProfile { Id = "my-java", Name = "Java", Extensions = ["JAVA"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(70, presets, profiles));
        Assert.DoesNotContain("java", text); // the user's own donut has it
    }

    [Theory]
    [InlineData("Blink.ino")]
    [InlineData("Bounce.pde")]
    public void A_sketch_uses_the_text_donut(string name) =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), [name])?.Id);

    [Fact]
    public void Version_86_text_donuts_learn_ino_and_pde_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("ino");
        text.Remove("pde");

        Assert.True(SettingsMigrations.ApplyToLibrary(86, presets, profiles));
        Assert.Contains("ino", text);
        Assert.Contains("pde", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(86, presets, profiles));

        text.Remove("ino");
        profiles.Insert(0, new ToolbarProfile { Id = "my-arduino", Name = "Arduino", Extensions = ["INO"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(86, presets, profiles));
        Assert.DoesNotContain("ino", text); // the user's own donut has it
    }

    [Fact]
    public void A_crossover_log_uses_the_text_donut() =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["Steam.cxlog"])?.Id);

    [Fact]
    public void Version_99_text_donuts_learn_cxlog_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("cxlog");

        Assert.True(SettingsMigrations.ApplyToLibrary(98, presets, profiles));
        Assert.Contains("cxlog", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(98, presets, profiles));

        text.Remove("cxlog");
        profiles.Insert(0, new ToolbarProfile { Id = "my-logs", Name = "Logs", Extensions = ["CXLOG"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(98, presets, profiles));
        Assert.DoesNotContain("cxlog", text); // the user's own donut has it
    }

    [Fact]
    public void A_jsp_file_uses_the_text_donut() =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["index.jsp"])?.Id);

    [Fact]
    public void Version_102_text_donuts_learn_jsp_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("jsp");

        Assert.True(SettingsMigrations.ApplyToLibrary(102, presets, profiles));
        Assert.Contains("jsp", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(102, presets, profiles));

        text.Remove("jsp");
        profiles.Insert(0, new ToolbarProfile { Id = "my-jsp", Name = "JSP", Extensions = ["JSP"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(102, presets, profiles));
        Assert.DoesNotContain("jsp", text); // the user's own donut has it
    }

    [Fact]
    public void A_jsx_file_uses_the_text_donut() =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["App.jsx"])?.Id);

    [Fact]
    public void Version_121_text_donuts_learn_jsx_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("jsx");

        Assert.True(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.Contains("jsx", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));

        text.Remove("jsx");
        profiles.Insert(0, new ToolbarProfile { Id = "my-jsx", Name = "JSX", Extensions = ["JSX"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(121, presets, profiles));
        Assert.DoesNotContain("jsx", text); // the user's own donut has it
    }

    [Fact]
    public void A_tsx_file_uses_the_text_donut() =>
        Assert.Equal("text", ProfileSelector.Select(BuiltInData.CreateProfiles(), ["App.tsx"])?.Id);

    [Fact]
    public void Version_141_text_donuts_learn_tsx_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("tsx");

        Assert.True(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.Contains("tsx", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(141, presets, profiles));

        text.Remove("tsx");
        profiles.Insert(0, new ToolbarProfile { Id = "my-tsx", Name = "TSX", Extensions = ["TSX"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(141, presets, profiles));
        Assert.DoesNotContain("tsx", text); // the user's own donut has it
    }

    [Fact]
    public void Version_152_text_donuts_learn_vbscript_and_patches_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.RemoveAll(e => e is "vbs" or "patch" or "diff");
        profiles.Insert(0, new ToolbarProfile { Id = "my-patches", Name = "Patches", Extensions = ["patch"] });

        Assert.True(SettingsMigrations.ApplyToLibrary(152, presets, profiles));
        Assert.Contains("vbs", text);
        Assert.Contains("diff", text);
        Assert.DoesNotContain("patch", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(152, presets, profiles));
    }

    [Fact]
    public void Version_162_text_donuts_learn_tekla_reports_without_taking_custom_claims()
    {
        var presets = BuiltInData.CreatePresets();
        var profiles = BuiltInData.CreateProfiles();
        var text = profiles.Single(p => p.Id == "text").Extensions;
        text.Remove("xsr");

        Assert.True(SettingsMigrations.ApplyToLibrary(162, presets, profiles));
        Assert.Contains("xsr", text);
        Assert.False(SettingsMigrations.ApplyToLibrary(162, presets, profiles));

        text.Remove("xsr");
        profiles.Insert(0, new ToolbarProfile { Id = "my-reports", Name = "Reports", Extensions = ["XSR"] });
        Assert.False(SettingsMigrations.ApplyToLibrary(162, presets, profiles));
        Assert.DoesNotContain("xsr", text); // the user's own donut has it
    }
}
