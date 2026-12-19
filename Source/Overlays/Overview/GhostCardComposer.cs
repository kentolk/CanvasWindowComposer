using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CanvasDesktop;

/// <summary>
/// Composites the ghost-card bitmap for one suspended entry (step 7.3): the
/// cached snapshot PNG stretched into the card, a title band, and the restore
/// hint. Rendered once per pid on the CPU with GDI+, then handed to the grid
/// renderer's atlas as BGRA. A missing or corrupt PNG degrades to a flat
/// fallback card - never an exception, the overview must not die over a
/// thumbnail.
/// </summary>
internal sealed class GhostCardComposer
{
    public const int CardWidth = 512;
    public const int CardHeight = 384;
    public const int CardByteLength = CardWidth * CardHeight * 4;

    private const int BandHeight = 84;
    private const int Padding = 14;
    private const string Hint = "Left-click restore | Right/Middle-click remove";

    private readonly Dictionary<int, byte[]> _cache = new();

    /// <summary>Cached card bytes for <paramref name="pid"/>, composing on first use.</summary>
    public byte[]? GetOrCompose(int pid, string? title, string? snapshotPath)
    {
        if (_cache.TryGetValue(pid, out byte[]? cached))
            return cached;

        byte[]? card = Compose(pid, title, snapshotPath);
        if (card is not null)
            _cache[pid] = card;
        return card;
    }

    /// <summary>Forget one pid's card (its entry was deleted or restored away).</summary>
    public void Invalidate(int pid) => _cache.Remove(pid);

    /// <summary>Drop cached cards for pids that are no longer suspended.</summary>
    public void Retain(IEnumerable<int> pids)
    {
        var keep = new HashSet<int>(pids);
        foreach (int pid in new List<int>(_cache.Keys))
        {
            if (!keep.Contains(pid))
                _cache.Remove(pid);
        }
    }

    public void Clear() => _cache.Clear();

    private static byte[]? Compose(int pid, string? title, string? snapshotPath)
    {
        try
        {
            using var bmp = new Bitmap(CardWidth, CardHeight, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                int imageBottom = CardHeight - BandHeight;

                Bitmap? snap = LoadSnapshot(snapshotPath);
                if (snap is not null)
                {
                    using (snap)
                        g.DrawImage(snap, 0, 0, CardWidth, imageBottom);
                }
                else
                {
                    using var tint = new SolidBrush(Color.FromArgb(38, 42, 50));
                    g.FillRectangle(tint, 0, 0, CardWidth, imageBottom);
                }

                using var band = new SolidBrush(Color.FromArgb(235, 16, 18, 22));
                g.FillRectangle(band, 0, imageBottom, CardWidth, BandHeight);

                using var titleFont = new Font("Segoe UI", 13f, FontStyle.Bold);
                using var hintFont = new Font("Segoe UI", 9.5f);
                using var titleBrush = new SolidBrush(Color.FromArgb(235, 240, 245));
                using var hintBrush = new SolidBrush(Color.FromArgb(150, 160, 170));

                string shown = Truncate(g, title, titleFont, CardWidth - 2 * Padding);
                g.DrawString(shown, titleFont, titleBrush, Padding, imageBottom + 10);
                g.DrawString(Hint, hintFont, hintBrush, Padding, imageBottom + 48);
            }
            return ToBgra(bmp);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Bitmap? LoadSnapshot(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            if (!File.Exists(path)) return null;
            return new Bitmap(path);
        }
        catch (Exception)
        {
            // Corrupt or unsupported image: the flat fallback card stands in.
            return null;
        }
    }

    private static string Truncate(Graphics g, string? text, Font font, int maxWidth)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (g.MeasureString(text, font).Width <= maxWidth) return text;

        string trimmed = text;
        while (trimmed.Length > 1 &&
               g.MeasureString(trimmed + "...", font).Width > maxWidth)
            trimmed = trimmed.Remove(trimmed.Length - 1);
        return trimmed + "...";
    }

    private static byte[] ToBgra(Bitmap bmp)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte[] pixels = new byte[Math.Abs(data.Stride) * data.Height];
            Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            return pixels;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}