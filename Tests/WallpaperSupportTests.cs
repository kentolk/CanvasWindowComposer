using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

/// <summary>
/// Pure wallpaper support (step 8.2): WorkerW discovery from before/after
/// shell enumerations (classic sibling and Win11 24H2+ child layouts alike),
/// and config-directory-relative wallpaper path resolution.
/// </summary>
public class WallpaperSupportTests
{
    private static readonly IntPtr Progman = new(100);
    private static readonly IntPtr WorkerWOld = new(200);
    private static readonly IntPtr WorkerWNew = new(300);
    private static readonly IntPtr WorkerWSecond = new(400);

    private static ShellWindowInfo Win(IntPtr hWnd, string className) =>
        new(hWnd, className, Progman);

    // ==================== WorkerW locator ====================

    [Fact]
    public void Locate_PrefersTheWorkerWThatAppearedAfterSpawn()
    {
        var before = new List<ShellWindowInfo> { Win(Progman, "Progman"), Win(WorkerWOld, "WorkerW") };
        var after = new List<ShellWindowInfo>
        {
            Win(Progman, "Progman"), Win(WorkerWOld, "WorkerW"), Win(WorkerWNew, "WorkerW")
        };

        ShellWindowInfo? located = WallpaperWorkerLocator.Locate(before, after);

        Assert.NotNull(located);
        Assert.Equal(WorkerWNew, located!.Value.HWnd);
    }

    [Fact]
    public void Locate_FallsBackToAnExistingWorkerWWhenNoneAppeared()
    {
        var before = new List<ShellWindowInfo> { Win(Progman, "Progman"), Win(WorkerWOld, "WorkerW") };
        var after = new List<ShellWindowInfo> { Win(Progman, "Progman"), Win(WorkerWOld, "WorkerW") };

        ShellWindowInfo? located = WallpaperWorkerLocator.Locate(before, after);

        Assert.NotNull(located);
        Assert.Equal(WorkerWOld, located!.Value.HWnd);
    }

    [Fact]
    public void Locate_ReturnsNullWhenNoWorkerWExists()
    {
        var windows = new List<ShellWindowInfo> { Win(Progman, "Progman") };

        Assert.Null(WallpaperWorkerLocator.Locate(windows, windows));
    }

    [Fact]
    public void Locate_IgnoresNonWorkerWClasses()
    {
        var before = new List<ShellWindowInfo>();
        var after = new List<ShellWindowInfo>
        {
            Win(Progman, "Progman"),
            Win(new IntPtr(500), "workerw"),  // case must not match
            Win(new IntPtr(600), "Shell_Secondary")
        };

        Assert.Null(WallpaperWorkerLocator.Locate(before, after));
    }

    [Fact]
    public void Locate_FirstAppearedWorkerWWinsWhenSeveralSpawned()
    {
        var before = new List<ShellWindowInfo>();
        var after = new List<ShellWindowInfo>
        {
            Win(WorkerWSecond, "WorkerW"),
            Win(WorkerWNew, "WorkerW")
        };

        ShellWindowInfo? located = WallpaperWorkerLocator.Locate(before, after);

        Assert.NotNull(located);
        Assert.Equal(WorkerWSecond, located!.Value.HWnd);
    }

    [Fact]
    public void Locate_AppearedWorkerWWinsEvenWhenAnOlderOneComesFirst()
    {
        var before = new List<ShellWindowInfo> { Win(WorkerWOld, "WorkerW") };
        var after = new List<ShellWindowInfo>
        {
            Win(WorkerWOld, "WorkerW"),
            Win(WorkerWNew, "WorkerW")
        };

        ShellWindowInfo? located = WallpaperWorkerLocator.Locate(before, after);

        Assert.NotNull(located);
        Assert.Equal(WorkerWNew, located!.Value.HWnd);
    }

    // ==================== path resolver ====================

    [Fact]
    public void Resolve_AbsolutePathIsUsedAsIs()
    {
        string dir = TempDir();
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "bg.png");
            File.WriteAllBytes(file, new byte[] { 1 });

            Assert.Equal(file, WallpaperPathResolver.Resolve(file, @"C:\elsewhere"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Resolve_RelativePathCombinesWithBaseDir()
    {
        string dir = TempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "wallpapers"));
            string file = Path.Combine(dir, "wallpapers", "bg.png");
            File.WriteAllBytes(file, new byte[] { 1 });

            string? resolved = WallpaperPathResolver.Resolve(
                Path.Combine("wallpapers", "bg.png"), dir);

            Assert.Equal(file, resolved);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Resolve_MissingFileReturnsNull()
    {
        string dir = TempDir();
        // Nothing is created: both probes point at files that do not exist.
        Assert.Null(WallpaperPathResolver.Resolve("nope.png", dir));
        Assert.Null(WallpaperPathResolver.Resolve(Path.Combine(dir, "nope.png"), dir));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_EmptyOrNullReturnsNull(string? configured)
    {
        Assert.Null(WallpaperPathResolver.Resolve(configured, TempDir()));
    }

    [Fact]
    public void Resolve_TrimsSurroundingWhitespace()
    {
        string dir = TempDir();
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "bg.png");
            File.WriteAllBytes(file, new byte[] { 1 });

            Assert.Equal(file, WallpaperPathResolver.Resolve($"  {file}  ", dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "wallpaper_support_tests_" + Guid.NewGuid().ToString("N"));
}