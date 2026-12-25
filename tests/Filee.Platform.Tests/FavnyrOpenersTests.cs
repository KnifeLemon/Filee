// Filee's entry in Favnyr's openers.toml: added, updated and removed without changing the user's own commands.

using Filee.Platform.Linux;
using Tomlyn;
using Tomlyn.Model;

namespace Filee.Platform.Tests;

public sealed class FavnyrOpenersTests
{
    // As Favnyr saves it (toml::to_string_pretty), with a comment the user added by hand. Always with \n, whichever line
    // endings this source file was checked out with.
    private static readonly string UserFile = """
        # my commands
        [[openers]]
        id = "op-1797708059-0"
        label = "Edit"
        program = "/usr/bin/gedit"
        args = []
        use_count = 3
        ctx_menu = 1
        ctx_exts = ["txt"]

        """.ReplaceLineEndings("\n");

    [Fact]
    public void Adds_one_entry_that_Favnyr_reads_and_keeps_the_users_commands()
    {
        var updated = FavnyrOpeners.Update(UserFile, true, "/opt/Filee's app/Filee", "Filee로 변환 & \"test\"");

        Assert.StartsWith(UserFile, updated);
        var openers = Openers(updated);
        Assert.Equal(2, openers.Count);
        var filee = openers[1];
        Assert.Equal(FavnyrOpeners.Id, filee["id"]);
        Assert.Equal("Filee로 변환 & \"test\"", filee["label"]);
        Assert.Equal("/opt/Filee's app/Filee", filee["program"]);
        Assert.Equal(["--convert", "{files}"], ((TomlArray)filee["args"]).Cast<string>());
        Assert.Equal(1L, filee["ctx_menu"]);
        Assert.Equal(["*"], ((TomlArray)filee["ctx_exts"]).Cast<string>());
    }

    [Fact]
    public void Round_trip_restores_the_file_and_an_unchanged_entry_is_not_rewritten()
    {
        var added = FavnyrOpeners.Update(UserFile, true, "/opt/Filee/Filee", "Convert");
        Assert.Same(added, FavnyrOpeners.Update(added, true, "/opt/Filee/Filee", "Convert"));

        var moved = FavnyrOpeners.Update(added, true, "/opt/new/Filee", "Convert");
        Assert.Equal(["/usr/bin/gedit", "/opt/new/Filee"], Openers(moved).Select(o => (string)o["program"]));

        Assert.Equal(UserFile, FavnyrOpeners.Update(moved, false, "", ""));
        Assert.Equal("", FavnyrOpeners.Update(FavnyrOpeners.Update("", true, "/opt/Filee/Filee", "Convert"), false, "", ""));
    }

    [Fact]
    public void An_entry_Favnyr_saved_again_keeps_its_counters()
    {
        // Favnyr writes every field back, in its own order, with what it learned from use.
        var saved = UserFile + """

            [[openers]]
            id = "filee-convert"
            label = "Convert"
            program = "/opt/Filee/Filee"
            archive_dialog = false
            args = [
                "--convert",
                "{files}",
            ]
            default_exts = []
            default_no_ext = false
            used_exts = ["heic"]
            use_count = 7
            last_used = 1797708059
            elevated = false
            ctx_menu = 1
            ctx_exts = ["*"]

            """.ReplaceLineEndings("\n");

        Assert.Same(saved, FavnyrOpeners.Update(saved, true, "/opt/Filee/Filee", "Convert"));
        // A new label replaces the entry; the user's command stays first.
        var relabeled = FavnyrOpeners.Update(saved, true, "/opt/Filee/Filee", "Convertir");
        Assert.Equal(["Edit", "Convertir"], Openers(relabeled).Select(o => (string)o["label"]));
    }

    [Theory]
    [InlineData("[[openers]]\nid = ")] // not TOML
    [InlineData("openers = []\n")] // can't take an [[openers]] header
    [InlineData("[openers]\nid = \"x\"\n")]
    public void A_file_Favnyr_couldnt_read_after_the_change_is_refused(string contents)
    {
        Assert.Throws<InvalidDataException>(() => FavnyrOpeners.Update(contents, true, "/opt/Filee/Filee", "Convert"));
        Assert.Null(FavnyrOpeners.RemoveOwned(contents, "/opt/Filee/Filee"));
    }

    [Theory]
    [InlineData("/opt/$HOME/Filee", false)]
    [InlineData("/opt/${HOME}/Filee", false)]
    [InlineData("/opt/$_x/Filee", false)]
    [InlineData("/opt/Filee's portable % $ copy/Filee", true)]
    [InlineData("/opt/$1/Filee", true)]
    [InlineData("/opt/Filee$", true)]
    public void Paths_Favnyr_would_expand_get_no_entry(string executable, bool launches)
    {
        Assert.Equal(launches, FavnyrOpeners.CanLaunch(executable));
        var updated = FavnyrOpeners.Update(UserFile, true, executable, "Convert");
        Assert.Equal(launches ? 2 : 1, Openers(updated).Count);
        // A stale entry from before the move goes too.
        var stale = FavnyrOpeners.Update(UserFile, true, "/opt/Filee/Filee", "Convert");
        Assert.Equal(launches ? 2 : 1, Openers(FavnyrOpeners.Update(stale, true, executable, "Convert")).Count);
    }

    [Fact]
    public void Cleanup_removes_only_this_copys_entry()
    {
        var added = FavnyrOpeners.Update(UserFile, true, "/opt/Filee/Filee", "Convert");

        Assert.Null(FavnyrOpeners.RemoveOwned(added, "/opt/Other/Filee"));
        Assert.Null(FavnyrOpeners.RemoveOwned(UserFile, "/opt/Filee/Filee"));
        Assert.Equal(UserFile, FavnyrOpeners.RemoveOwned(added, "/opt/Filee/Filee"));
    }

    [Fact]
    public void Quoting_escapes_what_a_basic_string_cant_hold()
    {
        const string value = "a\\b\"c\nd\te\u0001f\u007f한";
        var parsed = TomlSerializer.Deserialize<TomlTable>("v = " + FavnyrOpeners.Quote(value))!;
        Assert.Equal(value, parsed["v"]);
    }

    private static List<TomlTable> Openers(string contents) =>
        [.. (TomlSerializer.Deserialize<TomlTable>(contents)?["openers"] as TomlTableArray ?? [])];
}
