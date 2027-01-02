// Platform bookmark defaults and macOS Trash resolution rules.

using Filee.Core.Platform;
using Filee.Platform.MacOS;

namespace Filee.Platform.Tests;

public sealed class ShelfPlatformTests
{
    [Fact]
    public void Platforms_without_bookmarks_use_paths_only()
    {
        IPlatformServices platform = new NullPlatformServices();
        Assert.Null(platform.CreateBookmark("C:\\folder\\file.txt"));
        Assert.Null(platform.ResolveBookmark("not-a-bookmark"));
    }

    [Fact]
    public void Mac_bookmark_resolution_refuses_items_in_the_trash()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).Replace('\\', '/').TrimEnd('/');
        var trash = home + "/.Trash/";
        Assert.True(MacOSShelfPaths.InTrash(trash + "deleted.png"));
        Assert.True(MacOSShelfPaths.InTrash(trash + "sub/deleted.png"));
        Assert.True(MacOSShelfPaths.InTrash("/Volumes/Drive/.Trashes/501/deleted.png"));
        Assert.False(MacOSShelfPaths.InTrash(home + "/Documents/deleted.png"));
        Assert.False(MacOSShelfPaths.InTrash(home + "/Desktop/.Trashcar.png"));
    }
}
