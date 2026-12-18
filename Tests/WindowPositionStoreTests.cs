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

    private (Canvas, FakeWindowApi, WindowManager, WindowPositionStore) CreateWm(string? dir = null)
    {
        var canvas = new Canvas();
        var api = new FakeWindowApi();
        var store = new WindowPositionStore(dir ?? NewTempDir());
        var wm = new WindowManager(canvas, api, new FakeAppConfig(), new FakeInputRouter(),
            new FakeClock(), positions: store);
        return (canvas, api, wm, store);
    }
}
