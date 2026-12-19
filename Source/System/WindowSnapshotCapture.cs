using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CanvasDesktop;

/// <summary>
/// Renders a window to PNG bytes for the session snapshot. Abstracted so
/// tests can fake capture without Win32.
/// </summary>
internal interface ISnapshotCapture
{
    /// <summary>PNG bytes of the window's current pixels, or null on failure.</summary>
    byte[]? Capture(IntPtr hWnd);
}

/// <summary>
/// PrintWindow with PW_RENDERFULLCONTENT (2) asks DWM to composite the full
/// window — including DirectX/GL content a plain WM_PRINT would miss.
/// Everything here is best effort: a protected, minimized, cloaked or
/// simply refusing window degrades to null and the caller records the
/// session entry without a snapshot.
/// </summary>
internal sealed class WindowSnapshotCapture : ISnapshotCapture
{
    private const uint PW_RENDERFULLCONTENT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    public byte[]? Capture(IntPtr hWnd)
    {
        try
        {
            if (!GetWindowRect(hWnd, out RECT rect)) return null;
            int w = rect.Right - rect.Left;
            int h = rect.Bottom - rect.Top;
            if (w <= 0 || h <= 0) return null;

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try
                {
                    if (!PrintWindow(hWnd, hdc, PW_RENDERFULLCONTENT)) return null;
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }

            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch (Exception)
        {
            // A snapshot is a nicety — any failure means "no image", never a crash.
            return null;
        }
    }
}