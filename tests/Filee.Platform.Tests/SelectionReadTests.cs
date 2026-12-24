using Filee.Platform.Windows;

// Plain string and file work: no Windows call is made.
#pragma warning disable CA1416

namespace Filee.Platform.Tests;

/// <summary>The selection shortcut's log says how many selected items were dropped as not files (#2432).</summary>
public sealed class SelectionReadTests
{
    /// <summary>Stands for a shell item: Explorer's items and the desktop's answer to <c>Path</c> the same way.</summary>
    public sealed class ShellItem(string path)
    {
        public string Path { get; } = path;
    }

    [Fact]
    public void Items_that_arent_files_are_counted_but_not_kept()
    {
        var file = System.IO.Path.GetTempFileName();
        try
        {
            // A search result or Home item can give a shell path such as "::{GUID}\..." instead of a file.
            object items = new List<object> { new ShellItem(file), new ShellItem(@"::{031E4825-7B94-4DC3-B131-E946B44C8DD5}\x.pdf") };

            var (paths, reported) = WindowsPlatformServices.ExistingFiles(items);

            Assert.Equal([file], paths);
            Assert.Equal(2, reported);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_log_line_has_counts_and_place_but_no_path()
    {
        var read = new WindowsPlatformServices.SelectionRead([@"C:\Secret\a.pdf"], 2, "the active tab");

        Assert.Equal("1 of 2 selected item(s) are files, read from the active tab", read.Describe());
    }
}
