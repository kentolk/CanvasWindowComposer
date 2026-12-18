using System;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class BookmarkStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "CanvasDesktop.BookmarkStoreTests", Guid.NewGuid().ToString("N"));
    private string PathName => Path.Combine(_directory, "bookmarks.json");

    [Fact]
    public void SaveAndLoad_PersistsBookmarksHomeAndAnchors()
    {
        var store = new BookmarkStore(PathName);
        store.SaveBookmark("3", "Code", 1200, -300, 1.5);
        store.Home = new BookmarkPoint("Home", -200, 400, 0.8);
        store.AddAnchor(new CanvasAnchor("anchor-1", "Docs", 1800, 100));

        var loaded = new BookmarkStore(PathName);

        Assert.Equal(new BookmarkPoint("Code", 1200, -300, 1.5), loaded.GetBookmark("3"));
        Assert.Equal(new BookmarkPoint("Home", -200, 400, 0.8), loaded.Home);
        Assert.Equal(new CanvasAnchor("anchor-1", "Docs", 1800, 100), Assert.Single(loaded.Anchors));
        Assert.True(File.Exists(PathName));
    }

    [Fact]
    public void MissingOrMalformedJson_UsesEmptyDefaults()
    {
        var missing = new BookmarkStore(PathName);
        Assert.Equal(new BookmarkPoint("Home", 0, 0, 1), missing.Home);
        Assert.Empty(missing.Bookmarks);

        Directory.CreateDirectory(_directory);
        File.WriteAllText(PathName, "{ not valid json");

        var malformed = new BookmarkStore(PathName);

        Assert.Equal(new BookmarkPoint("Home", 0, 0, 1), malformed.Home);
        Assert.Empty(malformed.Bookmarks);
        Assert.Empty(malformed.Anchors);
    }

    [Fact]
    public void ToggleHome_ReturnsHomeThenTogglesBackAndForth()
    {
        var store = new BookmarkStore(PathName)
        {
            Home = new BookmarkPoint("Home", 0, 0, 1)
        };

        var firstTarget = store.ToggleHome(800, -200, 1.25);
        Assert.Equal(store.Home.X, firstTarget.X);
        Assert.Equal(store.Home.Y, firstTarget.Y);
        Assert.Equal(store.Home.Zoom, firstTarget.Zoom);

        var secondTarget = store.ToggleHome(0, 0, 1);
        Assert.Equal(800, secondTarget.X);
        Assert.Equal(-200, secondTarget.Y);
        Assert.Equal(1.25, secondTarget.Zoom);

        var thirdTarget = store.ToggleHome(800, -200, 1.25);
        Assert.Equal(store.Home.X, thirdTarget.X);
        Assert.Equal(store.Home.Y, thirdTarget.Y);
        Assert.Equal(store.Home.Zoom, thirdTarget.Zoom);
    }

    [Fact]
    public void ComputeMoveWindowToBookmark_AppliesCameraDeltaToWindowPosition()
    {
        var window = new WorldRect { X = 100, Y = -50, W = 400, H = 300 };

        var moved = BookmarkStore.ComputeMoveWindowToBookmark(
            window,
            new BookmarkPoint("Current", 200, 300, 1),
            new BookmarkPoint("Target", -100, 900, 1));

        Assert.Equal(-200, moved.X);
        Assert.Equal(550, moved.Y);
        Assert.Equal(400, moved.W);
        Assert.Equal(300, moved.H);
    }

    [Fact]
    public void RemoveBookmark_RemovesOnlyTheRequestedSlot()
    {
        var store = new BookmarkStore(PathName);
        store.SaveBookmark("1", "One", 10, 20, 1);
        store.SaveBookmark("2", "Two", 30, 40, 1);

        Assert.True(store.RemoveBookmark("1"));
        Assert.Null(store.GetBookmark("1"));
        Assert.Equal("Two", store.GetBookmark("2")?.Name);
        Assert.False(store.RemoveBookmark("1"));
    }

    public void Dispose()
    {
        if (File.Exists(PathName))
            File.Delete(PathName);
        if (Directory.Exists(_directory))
            Directory.Delete(_directory);
    }
}
