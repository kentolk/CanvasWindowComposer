using System;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure store tests for <see cref="SceneStore"/> (step 22): round-trip,
/// broken JSON, atomic write, scene overwrite and nonexistent names — the
/// same guarantee set SessionStore and WindowPositionStore carry.
/// </summary>
public sealed class SceneStoreTests : IDisposable
{
    private readonly string _tempDir =
        Path.Combine(Path.GetTempPath(), "scene_store_tests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best effort */ }
    }

    private SceneStore NewStore() => new(_tempDir);

    private static WorkspaceScene Sample(string name = "Work") =>
        new(name, 10, 20, 0.8,
            new[] { new SceneWindow("app.exe", "Main", new WindowRect(1, 2, 300, 200), 1) },
            new[] { @"C:\tools\notepad.exe" },
            new[] { "chrome" });

    // ==================== round-trip ====================

    [Fact]
    public void SaveScene_Then_Load_RoundTripsEverything()
    {
        SceneStore store = NewStore();
        store.SaveScene(Sample());

        SceneStore reloaded = NewStore();
        reloaded.Load();

        WorkspaceScene scene = Assert.Single(reloaded.Scenes);
        Assert.Equal("Work", scene.Name);
        Assert.Equal(10, scene.CameraX);
        Assert.Equal(20, scene.CameraY);
        Assert.Equal(0.8, scene.Zoom);

        SceneWindow window = Assert.Single(scene.Windows!);
        Assert.Equal("app.exe", window.Process);
        Assert.Equal("Main", window.Title);
        Assert.Equal(new WindowRect(1, 2, 300, 200), window.Rect);
        Assert.Equal(1, window.Workspace);

        Assert.Equal(new[] { @"C:\tools\notepad.exe" }, scene.LaunchExes);
        Assert.Equal(new[] { "chrome" }, scene.SuspendProcesses);
    }

    [Fact]
    public void Load_MissingFile_StartsEmpty()
    {
        SceneStore store = NewStore();
        store.Load();
        Assert.Empty(store.Scenes);
    }

    // ==================== resilience ====================

    [Fact]
    public void Load_BrokenJson_KeepsTheLastValidScenes()
    {
        SceneStore store = NewStore();
        store.SaveScene(Sample());
        File.WriteAllText(store.FilePath, "{ not json at all");

        store.Load();   // must not throw
        Assert.Single(store.Scenes);
    }

    [Fact]
    public void Load_FreshStoreWithBrokenFile_StartsEmptyWithoutThrowing()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "scenes.json"), "]]]not json[[[");

        SceneStore store = NewStore();
        store.Load();
        Assert.Empty(store.Scenes);
    }

    [Fact]
    public void Load_SkipsScenesWithoutAName()
    {
        Directory.CreateDirectory(_tempDir);
        File.WriteAllText(Path.Combine(_tempDir, "scenes.json"),
            """[{"Name":"   "},{"Name":"Ok","CameraX":1,"CameraY":2,"Zoom":1}]""");

        SceneStore store = NewStore();
        store.Load();

        WorkspaceScene scene = Assert.Single(store.Scenes);
        Assert.Equal("Ok", scene.Name);
    }

    // ==================== atomic write ====================

    [Fact]
    public void Save_WritesAtomically_LeavingNoTempFile()
    {
        SceneStore store = NewStore();
        store.SaveScene(Sample());

        Assert.True(File.Exists(store.FilePath));
        Assert.False(File.Exists(store.FilePath + ".tmp"));
    }

    [Fact]
    public void Save_CreatesTheDirectoryWhenMissing()
    {
        string nested = Path.Combine(_tempDir, "a", "b");
        var store = new SceneStore(nested);
        store.SaveScene(Sample());

        Assert.True(File.Exists(Path.Combine(nested, "scenes.json")));
    }

    // ==================== overwrite / lookup ====================

    [Fact]
    public void SaveScene_SameName_OverwritesTheOldEntry()
    {
        SceneStore store = NewStore();
        store.SaveScene(Sample("Work"));
        store.SaveScene(Sample("work") with { CameraX = 99 });

        WorkspaceScene scene = Assert.Single(store.Scenes);
        Assert.Equal("work", scene.Name);
        Assert.Equal(99, scene.CameraX);
    }

    [Fact]
    public void TryGet_Remove_NonexistentName_ReturnsFalse()
    {
        SceneStore store = NewStore();
        store.SaveScene(Sample());

        Assert.False(store.TryGet("Nope", out WorkspaceScene? missing));
        Assert.Null(missing);
        Assert.False(store.Remove("Nope"));
        Assert.Single(store.Scenes);

        // Lookup is trimmed and case-folded: " WORK " finds "Work".
        Assert.True(store.TryGet(" WORK ", out WorkspaceScene? found));
        Assert.NotNull(found);
        Assert.True(store.Remove("work"));
        Assert.Empty(store.Scenes);
    }

    [Fact]
    public void SaveScene_RejectsBlankNameAndNonFiniteCamera()
    {
        SceneStore store = NewStore();

        Assert.Throws<ArgumentException>(() => store.SaveScene(Sample("   ")));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => store.SaveScene(Sample("Work") with { Zoom = double.NaN }));
        Assert.Empty(store.Scenes);
    }

    [Fact]
    public void SaveScene_NormalizesLists_DroppingBlankEntries()
    {
        SceneStore store = NewStore();
        store.SaveScene(new WorkspaceScene("Work", 0, 0, 1,
            new[] { new SceneWindow("   ", "t", default), new SceneWindow("app", "t", default) },
            new[] { "  ", @"C:\a.exe" },
            new[] { "" }));

        WorkspaceScene scene = Assert.Single(store.Scenes);
        SceneWindow window = Assert.Single(scene.Windows!);
        Assert.Equal("app", window.Process);
        Assert.Equal(new[] { @"C:\a.exe" }, scene.LaunchExes);
        Assert.Empty(scene.SuspendProcesses!);
    }

    [Fact]
    public void NormalizeProcessName_StripsTheExeSuffixAndTrims()
    {
        // Case is preserved — comparisons are case-insensitive at the call
        // sites, the same split EcoQosPolicy.Normalize uses.
        Assert.Equal("APP", SceneStore.NormalizeProcessName("APP.EXE"));
        Assert.Equal("app", SceneStore.NormalizeProcessName("  app.exe "));
        Assert.Equal("app", SceneStore.NormalizeProcessName("app"));
        Assert.Equal("", SceneStore.NormalizeProcessName(null));
    }
}