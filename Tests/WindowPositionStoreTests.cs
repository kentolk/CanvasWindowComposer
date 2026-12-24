using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class WindowPositionStoreTests : IDisposable
{
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cwc_positions_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    // ==================== STORE ====================

    [Fact]
    public void Set_TryGet_PrimaryKey_RoundTrips()
    {
        var store = new WindowPositionStore(NewTempDir());

        store.Set("chrome", "Inbox - Chrome", new WindowRect(100, 200, 800, 600));

        Assert.True(store.TryGet("chrome", "Inbox - Chrome", out WindowRect rect));
        Assert.Equal(new WindowRect(100, 200, 800, 600), rect);
    }

    [Fact]
    public void TryGet_FallsBackToProcessKey_WhenTitleChanged()
    {
        var store = new WindowPositionStore(NewTempDir());

        // Saved under the old title...
        store.Set("chrome", "Old Title", new WindowRect(50, 60, 300, 400));

        // ...looked up with a new title: the process-level fallback answers.
        Assert.True(store.TryGet("chrome", "New Title", out WindowRect rect));
        Assert.Equal(new WindowRect(50, 60, 300, 400), rect);
    }

    [Fact]
    public void TryGet_UnknownProcess_IsFalse()
    {
        var store = new WindowPositionStore(NewTempDir());
        store.Set("chrome", "Title", new WindowRect(1, 2, 3, 4));

        Assert.False(store.TryGet("firefox", "Title", out _));
    }

    [Fact]
    public void Set_EmptyProcess_IsSkipped()
    {
        var store = new WindowPositionStore(NewTempDir());

        store.Set("", "Title", new WindowRect(1, 2, 3, 4));

        Assert.False(store.TryGet("", "Title", out _));
    }

    [Fact]
    public void Save_Load_RoundTripsThroughDisk()
    {
        string dir = NewTempDir();
        var store = new WindowPositionStore(dir);

        store.Set("chrome", "Inbox - Chrome", new WindowRect(100, 200, 800, 600));
        store.Save();

        var reloaded = new WindowPositionStore(dir);
        reloaded.Load();

        Assert.True(reloaded.TryGet("chrome", "Inbox - Chrome", out WindowRect rect));
        Assert.Equal(new WindowRect(100, 200, 800, 600), rect);
        // The fallback tier survived too.
        Assert.True(reloaded.TryGet("chrome", "Anything", out rect));
    }

    [Fact]
    public void Load_MissingFile_IsEmpty()
    {
        var store = new WindowPositionStore(NewTempDir());
        store.Load();

        Assert.False(store.TryGet("chrome", "Title", out _));
    }

    [Fact]
    public void Load_MalformedJson_DoesNotThrow()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_positions.json"), "{ not json");

        var store = new WindowPositionStore(dir);
        store.Load(); // must not throw

        Assert.False(store.TryGet("chrome", "Title", out _));
    }

    [Fact]
    public void Save_Load_PreservesWindowPositionsAndCameraBookmarksTogether()
    {
        string dir = NewTempDir();
        var store = new WindowPositionStore(dir);
        store.Set("chrome", "Inbox", new WindowRect(100, 200, 800, 600));
        store.SaveBookmark("3", "Code", -1200, 400, 1.25);
        store.Home = new CameraPoint("Home", 10, 20, 0.75);
        store.ToggleHome(300, -400, 1.5);
        store.SetAnchors(new[] { new CanvasAnchor("anchor-1", "Docs", 2200, -300) });

        var loaded = new WindowPositionStore(dir);
        loaded.Load();

        Assert.True(loaded.TryGet("chrome", "Inbox", out WindowRect rect));
        Assert.Equal(new WindowRect(100, 200, 800, 600), rect);
        Assert.Equal(new CameraPoint("Code", -1200, 400, 1.25), loaded.GetBookmark("3"));
        Assert.Equal(new CameraPoint("Home", 10, 20, 0.75), loaded.Home);
        Assert.Equal(new CanvasAnchor("anchor-1", "Docs", 2200, -300), Assert.Single(loaded.Anchors));
        var previous = loaded.ToggleHome(10, 20, 0.75);
        Assert.Equal(300, previous.X);
        Assert.Equal(-400, previous.Y);
        Assert.Equal(1.5, previous.Zoom);
    }

    [Fact]
    public void Load_LegacyPositionDictionaryRemainsSupported()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_positions.json"),
            """{"chrome":{"X":100,"Y":200,"W":800,"H":600}}""");

        var store = new WindowPositionStore(dir);
        store.Load();

        Assert.True(store.TryGet("chrome", "Inbox", out WindowRect rect));
        Assert.Equal(new WindowRect(100, 200, 800, 600), rect);
        Assert.Empty(store.Bookmarks);
    }

    [Fact]
    public void BookmarkStore_InvalidKeyAndMalformedAnchors_AreRejectedWithoutLosingExistingData()
    {
        var store = new WindowPositionStore(NewTempDir());
        store.SaveBookmark("1", "One", 1, 2, 1);

        Assert.Throws<ArgumentOutOfRangeException>(() => store.SaveBookmark("10", "Ten", 0, 0, 1));
        Assert.Throws<ArgumentException>(() => store.SetAnchors(new[] { new CanvasAnchor("", "Bad", 0, 0) }));
        Assert.Equal("One", store.GetBookmark("1")?.Name);
    }

    [Fact]
    public void ComputeMoveWindowToBookmark_AppliesCameraDeltaWithoutChangingWindowSize()
    {
        var moved = WindowPositionStore.ComputeMoveWindowToBookmark(
            new WorldRect { X = -100, Y = 40, W = 800, H = 600 },
            new CameraPoint("Current", 200, -50, 1),
            new CameraPoint("Target", 900, 250, 1));

        Assert.Equal(600, moved.X);
        Assert.Equal(340, moved.Y);
        Assert.Equal(800, moved.W);
        Assert.Equal(600, moved.H);
    }

    // ==================== PINNED WINDOWS ====================

    [Fact]
    public void SetPinnedWindow_IsPinnedWindow_RoundTrips()
    {
        var store = new WindowPositionStore(NewTempDir());

        store.SetPinnedWindow("chrome", true);
        Assert.True(store.IsPinnedWindow("chrome"));
        // Process match is case-insensitive, like the rule matcher.
        Assert.True(store.IsPinnedWindow("CHROME"));
        Assert.False(store.IsPinnedWindow("notepad"));

        store.SetPinnedWindow("chrome", false);
        Assert.False(store.IsPinnedWindow("chrome"));
    }

    [Fact]
    public void SetPinnedWindow_KeepsOneEntryPerProcess()
    {
        var store = new WindowPositionStore(NewTempDir());

        store.SetPinnedWindow("chrome", true);
        store.SetPinnedWindow("chrome", true);
        store.SetPinnedWindow("chrome", false);
        store.SetPinnedWindow("chrome", true);

        Assert.Single(store.PinnedWindows);
    }

    [Fact]
    public void Load_LegacyTitleBearingPin_MatchesOnProcess_AndNormalisesAway()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_positions.json"),
            """{"Positions":{},"Bookmarks":{},"PinnedWindows":[{"Process":"chrome","Title":"Inbox"}]}""");

        var store = new WindowPositionStore(dir);
        store.Load();

        // An older build wrote process+title; the title tier is gone now.
        Assert.True(store.IsPinnedWindow("chrome"));

        store.SetPinnedWindow("chrome", true);
        Assert.Single(store.PinnedWindows);
        Assert.True(store.IsPinnedWindow("chrome"));
    }

    [Fact]
    public void SetPinnedWindow_EmptyProcess_IsSkipped()
    {
        var store = new WindowPositionStore(NewTempDir());

        store.SetPinnedWindow("", true);

        Assert.Empty(store.PinnedWindows);
        Assert.False(store.IsPinnedWindow(""));
    }

    [Fact]
    public void Save_Load_RoundTripsPinnedWindows()
    {
        string dir = NewTempDir();
        var store = new WindowPositionStore(dir);
        store.SetPinnedWindow("chrome", true);
        store.SetPinnedWindow("notepad", true);

        var reloaded = new WindowPositionStore(dir);
        reloaded.Load();

        Assert.Equal(2, reloaded.PinnedWindows.Count);
        Assert.True(reloaded.IsPinnedWindow("chrome"));
        Assert.True(reloaded.IsPinnedWindow("notepad"));
    }

    [Fact]
    public void Save_Load_LegacyFile_LeavesPinnedWindowsEmpty()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_positions.json"),
            """{"chrome":{"X":100,"Y":200,"W":800,"H":600}}""");

        var store = new WindowPositionStore(dir);
        store.Load();

        Assert.Empty(store.PinnedWindows);
    }

    // ==================== WM INTEGRATION ====================

    [Fact]
    public void DiscoverNewWindows_RestoresSavedWorldPosition()
    {
        var (canvas, api, wm, store) = CreateWm();
        store.Set("chrome", "Inbox - Chrome", new WindowRect(100, 200, 800, 600));
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox - Chrome");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(100, canvas.Windows[(IntPtr)1].X);
        Assert.Equal(200, canvas.Windows[(IntPtr)1].Y);
        Assert.Equal(800, canvas.Windows[(IntPtr)1].W);
        // The real window was moved to the saved spot too.
        Assert.Equal(100, api.Windows[(IntPtr)1].X);
        Assert.Equal(200, api.Windows[(IntPtr)1].Y);
    }

    [Fact]
    public void DiscoverNewWindows_RestoresViaFallback_WhenTitleChanged()
    {
        var (canvas, api, wm, store) = CreateWm();
        store.Set("chrome", "Old Title", new WindowRect(300, 400, 500, 600));
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "New Title");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(300, canvas.Windows[(IntPtr)1].X);
        Assert.Equal(400, canvas.Windows[(IntPtr)1].Y);
    }

    [Fact]
    public void DiscoverNewWindows_WithoutSavedPosition_LeavesWindowAlone()
    {
        var (canvas, api, wm, _) = CreateWm();
        api.AddWindow((IntPtr)1, 10, 20, 800, 600, pid: 7, title: "Inbox - Chrome");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.DiscoverNewWindows();

        Assert.Equal(10, canvas.Windows[(IntPtr)1].X);
        Assert.Equal(20, canvas.Windows[(IntPtr)1].Y);
    }

    [Fact]
    public void SavePositions_WritesWorldCoordinates_ForTheNextSession()
    {
        string dir = NewTempDir();
        var (canvas, api, wm, _) = CreateWm(dir);
        canvas.SetWindow((IntPtr)1, 1234, 5678, 800, 600);
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox - Chrome");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.SavePositions();

        var reloaded = new WindowPositionStore(dir);
        reloaded.Load();
        Assert.True(reloaded.TryGet("chrome", "Inbox - Chrome", out WindowRect rect));
        Assert.Equal(new WindowRect(1234, 5678, 800, 600), rect);
    }

    [Fact]
    public void DiscoverNewWindows_RestoresSavedAdHocPin()
    {
        var (canvas, api, wm, store) = CreateWm();
        store.SetPinnedWindow("chrome", true);
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox - Chrome");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.DiscoverNewWindows();

        Assert.True(canvas.IsPinnedToScreen((IntPtr)1));
    }

    [Fact]
    public void DiscoverNewWindows_RestoresSavedAdHocPin_AfterTitleChange()
    {
        // The user-facing scenario: checkbox pin in session one, relaunch,
        // the window comes back under a different title — still pinned.
        string dir = NewTempDir();
        var (canvas, api, wm, _) = CreateWm(dir);
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox - Chrome");
        api.Processes[7] = ("chrome", "chrome.exe");
        wm.SetWindowPinnedToScreen((IntPtr)1, true);

        var (canvas2, api2, wm2, store2) = CreateWm(dir);
        store2.Load(); // the real app loads the store at startup (TrayApp)
        api2.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Docs - Chrome");
        api2.Processes[7] = ("chrome", "chrome.exe");

        wm2.DiscoverNewWindows();

        Assert.True(canvas2.IsPinnedToScreen((IntPtr)1));
    }

    [Fact]
    public void SetWindowPinnedToScreen_PersistsIdentity_AndUnpinRemovesIt()
    {
        string dir = NewTempDir();
        var (canvas, api, wm, store) = CreateWm(dir);
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.SetWindowPinnedToScreen((IntPtr)1, true);
        Assert.True(store.IsPinnedWindow("chrome"));

        var reloaded = new WindowPositionStore(dir);
        reloaded.Load();
        Assert.True(reloaded.IsPinnedWindow("chrome"));

        wm.SetWindowPinnedToScreen((IntPtr)1, false);
        Assert.False(store.IsPinnedWindow("chrome"));
    }

    [Fact]
    public void PinnedRule_DoesNotWriteTheAdHocStore()
    {
        var rules = new WindowRulesStore();
        rules.SetRules(new[] { new WindowRule { ProcessName = "chrome", Pinned = true } });
        var (canvas, api, wm, store) = CreateWm(rules: rules);
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.DiscoverNewWindows();

        Assert.True(canvas.IsPinnedToScreen((IntPtr)1));
        Assert.Empty(store.PinnedWindows);
    }

    [Fact]
    public void DiscoverNewWindows_RulePinnedFalse_WinsOverSavedAdHocPin()
    {
        var rules = new WindowRulesStore();
        rules.SetRules(new[] { new WindowRule { ProcessName = "chrome", Pinned = false } });
        var (canvas, api, wm, store) = CreateWm(rules: rules);
        store.SetPinnedWindow("chrome", true);
        api.AddWindow((IntPtr)1, 0, 0, 800, 600, pid: 7, title: "Inbox");
        api.Processes[7] = ("chrome", "chrome.exe");

        wm.DiscoverNewWindows();

        Assert.False(canvas.IsPinnedToScreen((IntPtr)1));
    }

    private (Canvas, FakeWindowApi, WindowManager, WindowPositionStore) CreateWm(
        string? dir = null, WindowRulesStore? rules = null)
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var store = new WindowPositionStore(dir ?? NewTempDir());
        var wm = new WindowManager(canvas, api, new FakeAppConfig(), new FakeInputRouter(),
            new FakeClock(), positions: store, rules: rules);
        return (canvas, api, wm, store);
    }
}
