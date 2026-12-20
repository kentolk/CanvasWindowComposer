using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace CanvasDesktop;

/// <summary>
/// Optional infinite-canvas wallpaper (step 8.2): hosts a <see cref="GridRenderer"/>
/// in the shell's WorkerW window, behind the desktop icons. Sends 0x052C to
/// Progman — the classic sibling WorkerW and the Windows 11 24H2+ child
/// WorkerW are handled by the same before/after enumeration diff
/// (<see cref="WallpaperWorkerLocator"/>) — re-parents a borderless form into
/// it, and syncs the canvas camera so the wallpaper pans and zooms with the
/// world. Gated at startup by <see cref="IAppConfig.EnableInfiniteWallpaper"/>;
/// every failure path logs and leaves the desktop exactly as it was.
/// </summary>
internal sealed class DesktopWallpaperHost : IDisposable
{
    private const float StandardDpi = 96f;

    private readonly Canvas _canvas;
    private readonly IAppConfig _config;
    private Form? _window;
    private GridRenderer? _grid;
    private bool _disposed;

    public DesktopWallpaperHost(Canvas canvas, IAppConfig config)
    {
        _canvas = canvas;
        _config = config;
    }

    /// <summary>
    /// Bring the wallpaper up. False (with a log line) when the shell layout
    /// cannot be found or any step fails — the caller just leaves it off.
    /// </summary>
    public bool TryStart()
    {
        try
        {
            HWND progman = PInvoke.FindWindow(WallpaperWorkerLocator.ProgmanClassName, null);
            if (progman == HWND.Null)
            {
                TrayApp.Log("wallpaper: Progman not found — infinite wallpaper disabled.");
                return false;
            }

            List<ShellWindowInfo> before = SnapshotTopLevels();
            PInvoke.SendMessage(progman, WallpaperWorkerLocator.SpawnMessage, 0, 0);
            List<ShellWindowInfo> after = SnapshotTopLevels();

            ShellWindowInfo? target = WallpaperWorkerLocator.Locate(before, after);
            if (target is null)
            {
                TrayApp.Log("wallpaper: no WorkerW window after 0x052C — infinite wallpaper disabled.");
                return false;
            }

            PInvoke.GetWindowRect((HWND)target.Value.HWnd, out RECT bounds);
            int width = bounds.right - bounds.left;
            int height = bounds.bottom - bounds.top;
            if (width <= 0 || height <= 0)
            {
                TrayApp.Log("wallpaper: WorkerW has no usable bounds — infinite wallpaper disabled.");
                return false;
            }

            var form = new WallpaperForm
            {
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.Manual,
                ShowInTaskbar = false,
                BackColor = Color.Black
            };
            _ = form.Handle; // force HWND creation before re-parenting
            HWND host = (HWND)form.Handle;

            PInvoke.SetParent(host, (HWND)target.Value.HWnd);
            // HWND_BOTTOM (1): behind sibling children — on Windows 11 24H2+
            // the desktop icons live in the same WorkerW we just joined.
            PInvoke.SetWindowPos(host, (HWND)(IntPtr)1, 0, 0, width, height,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);

            var grid = new GridRenderer();
            if (!grid.Initialize(form.Handle, width, height))
            {
                grid.Dispose();
                form.Dispose();
                TrayApp.Log("wallpaper: grid renderer init failed — infinite wallpaper disabled.");
                return false;
            }
            using (Graphics g = form.CreateGraphics())
                grid.SetDpiScale(g.DpiX / StandardDpi);

            ApplyMode(grid);

            // Fields assigned BEFORE the fallible Start/Show: an exception in
            // either lands in the catch below, whose Dispose must see them —
            // otherwise the form HWND, the renderer (device + thread + atlas)
            // and the canvas subscription all leak.
            _window = form;
            _grid = grid;
            _canvas.CameraChanged += OnCanvasCameraChanged;
            grid.Start(_canvas.CamX, _canvas.CamY, _canvas.Zoom);
            form.Show();
            return true;
        }
        catch (Exception ex)
        {
            TrayApp.Log($"wallpaper: unexpected failure — {ex.Message}; infinite wallpaper disabled.");
            Dispose();
            return false;
        }
    }

    /// <summary>
    /// dot_grid leaves the renderer's default grid on; tile and shader turn
    /// the grid off and feed the renderer their content. Both degrade to
    /// dot_grid with a log line when the image/shader is missing or broken —
    /// a wallpaper is never worth taking the failure path silently.
    /// </summary>
    private void ApplyMode(GridRenderer grid)
    {
        if (_config.WallpaperMode == "tile")
        {
            string? imagePath = WallpaperPathResolver.Resolve(
                _config.WallpaperImagePath, AppConfig.ConfigDir);
            if (imagePath is null)
            {
                TrayApp.Log($"wallpaper: image '{_config.WallpaperImagePath}' not found — falling back to dot grid.");
            }
            else
            {
                using Bitmap? bmp = LoadBitmap(imagePath);
                if (bmp is null)
                {
                    TrayApp.Log($"wallpaper: could not read '{imagePath}' — falling back to dot grid.");
                }
                else
                {
                    grid.SetWallpaperTile(ToBgra(bmp), bmp.Width, bmp.Height, _config.WallpaperMirrorTile);
                    grid.DrawGrid = false;
                    return;
                }
            }
        }
        else if (_config.WallpaperMode == "shader")
        {
            string? shaderPath = WallpaperPathResolver.Resolve(
                _config.WallpaperShaderPath, AppConfig.ConfigDir);
            if (shaderPath is null)
            {
                TrayApp.Log($"wallpaper: shader file '{_config.WallpaperShaderPath}' not found — falling back to dot grid.");
            }
            else
            {
                byte[]? bytecode = CompilePixelShader(shaderPath);
                if (bytecode is null)
                {
                    TrayApp.Log($"wallpaper: shader '{shaderPath}' failed to compile — falling back to dot grid.");
                }
                else
                {
                    grid.SetWallpaperPixelShader(bytecode);
                    grid.DrawGrid = false;
                    return;
                }
            }
        }

        grid.DrawGrid = true;
    }

    private void OnCanvasCameraChanged()
    {
        _grid?.UpdateCamera(_canvas.CamX, _canvas.CamY, _canvas.Zoom);
    }

    /// <summary>
    /// Top-level window snapshots (handle, class name, parent) for the
    /// before/after WorkerW diff. Same enumeration idiom as the taskbar
    /// discovery in <see cref="OverviewThumbnails"/>.
    /// </summary>
    private static unsafe List<ShellWindowInfo> SnapshotTopLevels()
    {
        var result = new List<ShellWindowInfo>();
        WNDENUMPROC proc = (HWND hWnd, LPARAM _) =>
        {
            Span<char> buf = stackalloc char[64];
            int len;
            fixed (char* p = buf)
            {
                len = PInvoke.GetClassName(hWnd, new PWSTR(p), buf.Length);
            }
            string className = len > 0 ? new string(buf[..len]) : string.Empty;
            result.Add(new ShellWindowInfo((IntPtr)hWnd, className, (IntPtr)PInvoke.GetParent(hWnd)));
            return true;
        };
        PInvoke.EnumWindows(proc, 0);
        GC.KeepAlive(proc);
        return result;
    }

    private static Bitmap? LoadBitmap(string path)
    {
        try { return new Bitmap(path); }
        catch (Exception) { return null; }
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

    /// <summary>
    /// Compile a user HLSL file as the wallpaper pixel shader — entry point
    /// PSMain, ps_5_0, same as the grid shaders. The file may rely on the
    /// grid cbuffer (camera, zoom, screen size) and the structured buffers.
    /// Null on any failure; the caller logs and falls back.
    /// </summary>
    private static byte[]? CompilePixelShader(string path)
    {
        try
        {
            string source = File.ReadAllText(path);
            Vortice.D3DCompiler.Compiler.Compile(source, "PSMain", "", "ps_5_0", out var blob, out var errors);
            try
            {
                if (blob is null)
                {
                    string message = errors is null
                        ? "no compiler diagnostics were returned"
                        : Encoding.UTF8.GetString(errors.AsSpan()).TrimEnd('\0');
                    TrayApp.Log($"wallpaper: shader compile error — {message}");
                    return null;
                }
                return blob.AsSpan().ToArray();
            }
            finally
            {
                blob?.Dispose();
                errors?.Dispose();
            }
        }
        catch (Exception ex)
        {
            TrayApp.Log($"wallpaper: shader read failed — {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Borderless host window that never steals the foreground when shown and
    /// stays out of Alt+Tab (same treatment as the minimap overlay).
    /// </summary>
    private sealed class WallpaperForm : Form
    {
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= (int)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | (int)WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
                return cp;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _canvas.CameraChanged -= OnCanvasCameraChanged;

        if (_grid is not null)
        {
            // A throwing Stop/Dispose must not skip the form close below —
            // otherwise the re-parented HWND outlives the app.
            try { _grid.Stop(); } catch { /* renderer already dying */ }
            try { _grid.Dispose(); } catch { }
            _grid = null;
        }

        if (_window is not null)
        {
            Form window = _window;
            _window = null;
            try
            {
                // Closing destroys the re-parented HWND. WorkerW belongs to
                // the shell and stays: the desktop is exactly as found.
                window.Close();
            }
            catch (Exception) { /* the shell may have torn it down already */ }
        }
    }
}