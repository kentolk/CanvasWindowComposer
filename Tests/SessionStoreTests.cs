using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure session store: JSON round-trips (including the nested WindowRect and
/// case-insensitive property names), atomic save (no temp file left behind),
/// PID-keyed add/remove, and the TryMatchDiscovered specificity tiers.
/// </summary>
public sealed class SessionStoreTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "session_store_tests_" + Guid.NewGuid().ToString("N"));

    public SessionStoreTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    private SessionStore NewStore() => new(_tempDir);

    private static SuspendedWindowEntry Entry(int pid, string exe, string title,
        int x = 0, int y = 0, int w = 800, int h = 600, string? snapshot = null) =>
        new(pid, exe, title, new WindowRect(x, y, w, h), snapshot);

    // ==================== load / save ====================

    [Fact]
    public void Load_MissingFile_StartsEmpty()
    {
        SessionStore store = NewStore();
        store.Load();
        Assert.Empty(store.Entries);
    }

    [Fact]
    public void Save_ThenLoad_RoundTripsEveryField()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(4242, @"C:\Apps\Canvas.exe", "Canvas", x: 100, y: -50, w: 1280, h: 720,
            snapshot: @"C:\snap\4242.png"));
        store.Add(Entry(7, "notepad.exe", "Untitled - Notepad"));

        SessionStore reloaded = NewStore();
        reloaded.Load();

        Assert.Equal(2, reloaded.Entries.Count);
        SuspendedWindowEntry first = reloaded.Entries[0];
        Assert.Equal(4242, first.Pid);
        Assert.Equal(@"C:\Apps\Canvas.exe", first.ExePath);
        Assert.Equal("Canvas", first.Title);
        Assert.Equal(100, first.Rect.X);
        Assert.Equal(-50, first.Rect.Y);
        Assert.Equal(1280, first.Rect.W);
        Assert.Equal(720, first.Rect.H);
        Assert.Equal(@"C:\snap\4242.png", first.SnapshotPath);
        Assert.Null(reloaded.Entries[1].SnapshotPath);
    }

    [Fact]
    public void Load_MalformedJson_KeepsTheLastValidEntries()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "app.exe", "App"));
        File.WriteAllText(store.FilePath, "{ not json");

        store.Load();

        Assert.Single(store.Entries);
        Assert.Equal("app.exe", store.Entries[0].ExePath);
    }

    [Fact]
    public void Load_SkipsEntriesWithoutAnExePath()
    {
        File.WriteAllText(NewStore().FilePath,
            """
            [{"Pid":1,"ExePath":"","Title":"x","Rect":{"X":0,"Y":0,"W":1,"H":1}},
             {"Pid":2,"ExePath":"ok.exe","Title":"y","Rect":{"X":0,"Y":0,"W":1,"H":1}}]
            """);
        SessionStore store = NewStore();
        store.Load();

        Assert.Single(store.Entries);
        Assert.Equal("ok.exe", store.Entries[0].ExePath);
    }

    [Fact]
    public void Load_AcceptsLowerCasePropertyNames()
    {
        File.WriteAllText(NewStore().FilePath,
            """[{"pid":5,"exepath":"a.exe","title":"T","rect":{"x":1,"y":2,"w":3,"h":4}}]""");
        SessionStore store = NewStore();
        store.Load();

        Assert.Single(store.Entries);
        Assert.Equal(5, store.Entries[0].Pid);
        Assert.Equal("a.exe", store.Entries[0].ExePath);
        Assert.Equal(new WindowRect(1, 2, 3, 4), store.Entries[0].Rect);
    }

    // ==================== save ====================

    [Fact]
    public void Save_WritesAJsonArrayOfEntriesAndLeavesNoTempFile()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(9, "nine.exe", "Nine"));

        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(store.FilePath));
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);
        Assert.Equal(9, doc.RootElement[0].GetProperty("Pid").GetInt32());
    }

    [Fact]
    public void Save_CreatesTheDirectoryWhenMissing()
    {
        string nested = Path.Combine(_tempDir, "a", "b");
        var store = new SessionStore(nested);
        store.Load();
        store.Add(Entry(1, "x.exe", "X"));

        Assert.True(File.Exists(Path.Combine(nested, "session.json")));
    }

    // ==================== add / remove ====================

    [Fact]
    public void Add_ReplacesAnEntryWithTheSamePid()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(7, "old.exe", "Old"));
        store.Add(Entry(7, "new.exe", "New"));

        Assert.Single(store.Entries);
        Assert.Equal("new.exe", store.Entries[0].ExePath);

        SessionStore reloaded = NewStore();
        reloaded.Load();
        Assert.Equal("new.exe", reloaded.Entries[0].ExePath);
    }

    [Fact]
    public void Add_PreservesInsertionOrder()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "a.exe", "A"));
        store.Add(Entry(2, "b.exe", "B"));
        store.Add(Entry(3, "c.exe", "C"));

        Assert.Equal(new[] { 1, 2, 3 }, store.Entries.Select(e => e.Pid));
    }

    [Fact]
    public void Remove_KnownPid_DropsTheEntryAndSaves()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "a.exe", "A"));
        store.Add(Entry(2, "b.exe", "B"));

        Assert.True(store.Remove(1));

        SessionStore reloaded = NewStore();
        reloaded.Load();
        Assert.Equal(new[] { 2 }, reloaded.Entries.Select(e => e.Pid));
    }

    [Fact]
    public void Remove_UnknownPid_ReturnsFalse()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "a.exe", "A"));

        Assert.False(store.Remove(99));
        Assert.Single(store.Entries);
    }

    // ==================== ReplacePid (relaunch re-key, 7.2) ====================

    [Fact]
    public void ReplacePid_RekeysTheEntryAndPersists()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "a.exe", "A"));

        Assert.True(store.ReplacePid(1, 2));
        Assert.Equal(2, store.Entries[0].Pid);

        SessionStore reloaded = NewStore();
        reloaded.Load();
        Assert.Equal(2, reloaded.Entries[0].Pid);
    }

    [Fact]
    public void ReplacePid_UnknownOldPid_ReturnsFalse()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "a.exe", "A"));

        Assert.False(store.ReplacePid(99, 2));
        Assert.Equal(1, store.Entries[0].Pid);
    }

    // ==================== TryMatchDiscovered ====================

    [Fact]
    public void Match_PrefersTheRecordedPid()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(100, "canvas.exe", "Docs"));
        store.Add(Entry(200, "canvas.exe", "Docs"));

        Assert.True(store.TryMatchDiscovered(200, "canvas.exe", "Something else",
            out SuspendedWindowEntry? match));
        Assert.Equal(200, match!.Pid);
        Assert.True(store.TryMatchDiscovered(100, "other.exe", "", out match));
        Assert.Equal(100, match!.Pid);
    }

    [Fact]
    public void Match_ExeAndTitleBeatExeAlone()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "app.exe", "Doc"));
        store.Add(Entry(2, "app.exe", "Other"));

        Assert.True(store.TryMatchDiscovered(999, "app.exe", "Doc", out SuspendedWindowEntry? match));
        Assert.Equal(1, match!.Pid);
    }

    [Fact]
    public void Match_FallsBackToExeWhenTheTitleDrifted()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, "app.exe", "Doc"));

        Assert.True(store.TryMatchDiscovered(999, "app.exe", "Doc — renamed",
            out SuspendedWindowEntry? match));
        Assert.Equal(1, match!.Pid);
    }

    [Fact]
    public void Match_ExePathIsCaseInsensitive()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(1, @"C:\Apps\App.EXE", "Doc"));

        Assert.True(store.TryMatchDiscovered(999, @"c:\apps\app.exe", "Doc",
            out SuspendedWindowEntry? match));
        Assert.Equal(1, match!.Pid);
    }

    [Fact]
    public void Match_NonPositivePidNeverMatchesThePidTier()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(0, "app.exe", "Doc"));

        // pid 0 must not match through the PID tier; exe+title still does.
        Assert.True(store.TryMatchDiscovered(0, "app.exe", "Doc", out _));
        Assert.False(store.TryMatchDiscovered(0, "missing.exe", "Doc", out _));
    }

    [Fact]
    public void Match_EmptyStore_NeverMatches()
    {
        SessionStore store = NewStore();
        store.Load();

        Assert.False(store.TryMatchDiscovered(123, "app.exe", "Doc", out _));
    }

    [Fact]
    public void Match_MissingExePath_FallsBackToThePidTierOnly()
    {
        SessionStore store = NewStore();
        store.Load();
        store.Add(Entry(5, "app.exe", "Doc"));

        Assert.True(store.TryMatchDiscovered(5, "", "Whatever", out _));
        Assert.False(store.TryMatchDiscovered(6, null, null, out _));
    }
}