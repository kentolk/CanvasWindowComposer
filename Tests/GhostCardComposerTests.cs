using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using CanvasDesktop;
using Xunit;

namespace CanvasDesktop.Tests;

public class GhostCardComposerTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "ghost_card_tests_" + Guid.NewGuid().ToString("N"));
    private readonly GhostCardComposer _composer = new();

    public GhostCardComposerTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string CreatePng(string name, Color fill)
    {
        string path = Path.Combine(_dir, name);
        using (var bmp = new Bitmap(64, 48, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
                g.Clear(fill);
            bmp.Save(path, ImageFormat.Png);
        }
        return path;
    }

    private static SuspendedWindowEntry Entry(int pid, string? snapshot = null, string title = "Test App") =>
        new(pid, @"C:\apps\app.exe", title, new WindowRect(0, 0, 640, 480), snapshot);

    [Fact]
    public void GetOrCompose_WithSnapshot_ProducesFullCardBytes()
    {
        string png = CreatePng("shot.png", Color.Red);
        byte[]? card = _composer.GetOrCompose(42, "Test App", png);

        Assert.NotNull(card);
        Assert.Equal(GhostCardComposer.CardWidth * GhostCardComposer.CardHeight * 4, card!.Length);
    }

    [Fact]
    public void GetOrCompose_SnapshotPixelsLandOnTheCard()
    {
        string red = CreatePng("red.png", Color.Red);
        string blue = CreatePng("blue.png", Color.Blue);

        byte[]? redCard = _composer.GetOrCompose(1, "A", red);
        byte[]? blueCard = _composer.GetOrCompose(2, "A", blue);

        Assert.NotNull(redCard);
        Assert.NotNull(blueCard);
        // The image area differs; the text band is identical.
        Assert.False(System.Linq.Enumerable.SequenceEqual(redCard!, blueCard!));
    }

    [Fact]
    public void GetOrCompose_WithoutSnapshot_ProducesFallbackCard()
    {
        byte[]? card = _composer.GetOrCompose(7, "No Snapshot", null);

        Assert.NotNull(card);
        Assert.Equal(GhostCardComposer.CardWidth * GhostCardComposer.CardHeight * 4, card!.Length);
    }

    [Fact]
    public void GetOrCompose_MissingFile_ProducesFallbackCard()
    {
        byte[]? card = _composer.GetOrCompose(8, "Gone", Path.Combine(_dir, "missing.png"));

        Assert.NotNull(card);
        Assert.Equal(GhostCardComposer.CardWidth * GhostCardComposer.CardHeight * 4, card!.Length);
    }

    [Fact]
    public void GetOrCompose_CorruptFile_ProducesFallbackCardWithoutThrowing()
    {
        string corrupt = Path.Combine(_dir, "corrupt.png");
        File.WriteAllText(corrupt, "this is not a png");

        byte[]? card = _composer.GetOrCompose(9, "Corrupt", corrupt);

        Assert.NotNull(card);
        Assert.Equal(GhostCardComposer.CardWidth * GhostCardComposer.CardHeight * 4, card!.Length);
    }

    [Fact]
    public void GetOrCompose_LongOrEmptyTitle_StillComposes()
    {
        string longTitle = new string('W', 500);

        Assert.NotNull(_composer.GetOrCompose(10, longTitle, null));
        Assert.NotNull(_composer.GetOrCompose(11, "", null));
    }

    [Fact]
    public void GetOrCompose_CachesPerPid_UntilInvalidate()
    {
        string red = CreatePng("cache-red.png", Color.Red);
        string blue = CreatePng("cache-blue.png", Color.Blue);

        byte[]? first = _composer.GetOrCompose(42, "T", red);
        Assert.NotNull(first);

        // Overwrite the file: the cached card must not change.
        File.WriteAllBytes(red, File.ReadAllBytes(blue));
        byte[]? second = _composer.GetOrCompose(42, "T", red);
        Assert.Same(first, second);

        _composer.Invalidate(42);
        byte[]? third = _composer.GetOrCompose(42, "T", red);
        Assert.NotNull(third);
        Assert.NotSame(first, third);
        // Recomposed from the (now blue) file: content changed, cache was real.
        Assert.False(System.Linq.Enumerable.SequenceEqual(first!, third!));
    }

    [Fact]
    public void GetOrCompose_Retain_DropsCardsOfForeignPids()
    {
        string png = CreatePng("retain.png", Color.Green);

        byte[]? kept = _composer.GetOrCompose(1, "A", png);
        byte[]? dropped = _composer.GetOrCompose(2, "B", png);
        Assert.NotNull(kept);
        Assert.NotNull(dropped);

        _composer.Retain(new[] { 1 });

        Assert.Same(kept, _composer.GetOrCompose(1, "A", png));
        Assert.NotSame(dropped, _composer.GetOrCompose(2, "B", png));
    }

    [Fact]
    public void Clear_EmptiesTheCache()
    {
        string png = CreatePng("clear.png", Color.Gray);
        byte[]? first = _composer.GetOrCompose(1, "A", png);
        Assert.NotNull(first);

        _composer.Clear();

        Assert.NotSame(first, _composer.GetOrCompose(1, "A", png));
    }
}