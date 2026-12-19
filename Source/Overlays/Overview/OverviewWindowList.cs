using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// Ordered set of canvas windows currently shown in the overview, plus a
/// selection cursor for arrow-key navigation. Topmost window is index 0
/// (matches the order returned by <see cref="IWindowApi.EnumWindows"/>).
///
/// Pure list logic — does not call SetWindowPos or touch DWM. The manager
/// pairs <see cref="MoveToFront"/> with the system z-order + thumbnail rebind.
/// </summary>
internal sealed class OverviewWindowList
{
    // ScreenFixed entries are visible in panning thumbnails but keep their
    // current screen rect instead of following the canvas camera.
    public readonly record struct Entry(IntPtr HWnd, WorldRect World, bool ScreenFixed = false);

    private readonly Canvas _canvas;
    private readonly IWindowApi _win32;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly Func<IntPtr, bool>? _hiddenStackMember;
    private readonly List<Entry> _windows = new();
    private bool _clusterOnly;
    private IntPtr _clusterRootHwnd;

    public IReadOnlyList<Entry> Windows { get { return _windows; } }
    public int Count { get { return _windows.Count; } }
    public int SelectedIndex { get; private set; } = -1;
    public bool IsClusterOnly => _clusterOnly;
    public IntPtr ClusterRootHwnd => _clusterRootHwnd;

    /// <summary>
    /// <paramref name="hiddenStackMember"/> excludes windows another owner
    /// hides from the overview — step 13 passes "inactive tab-stack member",
    /// so only the visible tab of a stack is selectable there.
    /// </summary>
    public OverviewWindowList(Canvas canvas, IWindowApi win32, TrackedWindowMetadata? metadata = null,
        Func<IntPtr, bool>? hiddenStackMember = null)
    {
        _canvas = canvas;
        _win32 = win32;
        _metadata = metadata;
        _hiddenStackMember = hiddenStackMember;
    }

    /// <summary>Rebuild the list from canvas + Z-order. Resets selection.</summary>
    public void Refresh(bool includeScreenFixedWindows = false)
    {
        _windows.Clear();
        SelectedIndex = -1;
        _win32.EnumWindows(hWnd =>
        {
            if (_hiddenStackMember?.Invoke(hWnd) == true)
                return true;
            if (_canvas.Windows.TryGetValue(hWnd, out var world))
            {
                AddCanvasWindow(hWnd, world, includeScreenFixedWindows);
            }
            else if (includeScreenFixedWindows && TryGetUntrackedMaximizedWindow(hWnd, out var fixedWorld))
            {
                _windows.Add(new Entry(hWnd, fixedWorld, ScreenFixed: true));
            }
            return true;
        });
        ApplyClusterFilter();
    }

    private void AddCanvasWindow(IntPtr hWnd, WorldRect world, bool includeScreenFixedWindows)
    {
        if (world.State == WindowState.Minimized)
            return;

        bool screenFixed = world.PinnedToScreen || world.State == WindowState.Maximized;
        if (!screenFixed || includeScreenFixedWindows)
            _windows.Add(new Entry(hWnd, world, screenFixed));
    }

    private bool TryGetUntrackedMaximizedWindow(IntPtr hWnd, out WorldRect world)
    {
        world = default;

        if (!_win32.IsWindowVisible(hWnd))
            return false;
        if (_win32.GetWindowProcessId(hWnd) == (uint)Environment.ProcessId)
            return false;

        int style = _win32.GetWindowStyle(hWnd);
        if ((style & (int)WINDOW_STYLE.WS_MINIMIZE) != 0 ||
            (style & (int)WINDOW_STYLE.WS_MAXIMIZE) == 0)
            return false;

        var (x, y, w, h) = _win32.GetWindowRect(hWnd);
        if (w <= 0 || h <= 0)
            return false;

        world = new WorldRect
        {
            X = x,
            Y = y,
            W = Math.Max(1, w),
            H = Math.Max(1, h),
            State = WindowState.Maximized
        };
        return true;
    }

    public void Clear()
    {
        _windows.Clear();
        SelectedIndex = -1;
        _clusterOnly = false;
        _clusterRootHwnd = IntPtr.Zero;
    }

    public void ToggleClusterOnly(IntPtr rootHwnd)
    {
        if (_clusterOnly)
        {
            _clusterOnly = false;
            _clusterRootHwnd = IntPtr.Zero;
        }
        else if (rootHwnd != IntPtr.Zero)
        {
            _clusterOnly = true;
            _clusterRootHwnd = rootHwnd;
        }
    }

    private void ApplyClusterFilter()
    {
        if (!_clusterOnly)
            return;

        var clusterWindows = new List<ClusterWindow>(_windows.Count);
        foreach (var entry in _windows)
        {
            var world = entry.World;
            clusterWindows.Add(new ClusterWindow(
                entry.HWnd,
                new WindowRect(
                    (int)Math.Round(world.X),
                    (int)Math.Round(world.Y),
                    (int)Math.Round(world.W),
                    (int)Math.Round(world.H)),
                world.State,
                world.PinnedToScreen,
                _metadata?.GetWidgetMode(entry.HWnd) ?? WidgetMode.None));
        }

        var cluster = new HashSet<IntPtr>(SnapCluster.FindCluster(clusterWindows, _clusterRootHwnd));
        _windows.RemoveAll(entry => !cluster.Contains(entry.HWnd));
    }

    public void SelectNext()
    {
        if (_windows.Count == 0) return;
        int idx = SelectedIndex;
        for (int i = 0; i < _windows.Count; i++)
        {
            idx = (idx + 1) % _windows.Count;
            if (!IsNavigationExcluded(idx))
            {
                SelectedIndex = idx;
                return;
            }
        }
    }

    public void SelectPrev()
    {
        if (_windows.Count == 0) return;
        // From "no selection", first prev should land on the last entry, not Count-2.
        int idx = SelectedIndex < 0 ? 0 : SelectedIndex;
        for (int i = 0; i < _windows.Count; i++)
        {
            idx = (idx - 1 + _windows.Count) % _windows.Count;
            if (!IsNavigationExcluded(idx))
            {
                SelectedIndex = idx;
                return;
            }
        }
    }

    /// <summary>
    /// Clear the selection. The overview uses this when handing focus back
    /// from the ghost zone: SelectNext/SelectPrev from "no selection" start
    /// at the first/last navigable entry, which is where the cyclic
    /// window+ghost cycle must re-enter the window zone.
    /// </summary>
    public void Deselect() => SelectedIndex = -1;

    /// <summary>
    /// True when the current selection is the last entry forward navigation
    /// can reach, i.e. <see cref="SelectNext"/> would wrap back around. The
    /// overview uses this to hand the selection over to the ghost cards.
    /// </summary>
    public bool IsLastNavigable()
    {
        if (_windows.Count == 0 || SelectedIndex < 0 || SelectedIndex >= _windows.Count)
            return false;
        for (int i = SelectedIndex + 1; i < _windows.Count; i++)
            if (!IsNavigationExcluded(i)) return false;
        return true;
    }

    /// <summary>
    /// True when the current selection is the first entry backward navigation
    /// can reach, i.e. <see cref="SelectPrev"/> would wrap back around.
    /// </summary>
    public bool IsFirstNavigable()
    {
        if (_windows.Count == 0 || SelectedIndex < 0 || SelectedIndex >= _windows.Count)
            return false;
        for (int i = SelectedIndex - 1; i >= 0; i--)
            if (!IsNavigationExcluded(i)) return false;
        return true;
    }

    /// <summary>
    /// True when the entry at <paramref name="index"/> is a Fixed widget or
    /// carries the ExcludeFromNavigation metadata: skipped by arrow-key
    /// navigation and immune to drag-resize.
    /// </summary>
    private bool IsNavigationExcluded(int index)
    {
        if (_metadata is null) return false;
        if (index < 0 || index >= _windows.Count) return false;
        var hWnd = _windows[index].HWnd;
        return _metadata.GetWidgetMode(hWnd) == WidgetMode.Fixed ||
               _metadata.IsExcludedFromNavigation(hWnd);
    }

    /// <summary>Topmost-first hit test in world space; returns -1 if no window contains the point.</summary>
    public int HitTest(double worldX, double worldY)
    {
        for (int i = 0; i < _windows.Count; i++)
        {
            var w = _windows[i].World;
            if (worldX >= w.X && worldX <= w.X + w.W &&
                worldY >= w.Y && worldY <= w.Y + w.H)
                return i;
        }
        return -1;
    }

    /// <summary>Move the entry at <paramref name="index"/> to the front (index 0).</summary>
    public void MoveToFront(int index)
    {
        if (index <= 0 || index >= _windows.Count) return;
        var entry = _windows[index];
        _windows.RemoveAt(index);
        _windows.Insert(0, entry);
    }

    /// <summary>Translate the world position of the entry at <paramref name="index"/>.</summary>
    public void TranslateAt(int index, double worldDx, double worldDy)
    {
        if (index < 0 || index >= _windows.Count) return;
        var entry = _windows[index];
        var w = entry.World;
        w.X += worldDx;
        w.Y += worldDy;
        _windows[index] = entry with { World = w };
    }

    public void TranslateCluster(IReadOnlyCollection<IntPtr> hWnds, double worldDx, double worldDy)
    {
        foreach (IntPtr hWnd in hWnds)
        {
            int index = IndexOfHwnd(hWnd);
            if (index >= 0)
                TranslateAt(index, worldDx, worldDy);
        }
    }

    public void ApplyClusterRects(IReadOnlyDictionary<IntPtr, WindowRect> rects)
    {
        for (int i = 0; i < _windows.Count; i++)
        {
            var entry = _windows[i];
            if (!rects.TryGetValue(entry.HWnd, out var rect) || entry.ScreenFixed)
                continue;
            var world = entry.World;
            world.X = rect.X;
            world.Y = rect.Y;
            world.W = rect.W;
            world.H = rect.H;
            _windows[i] = entry with { World = world };
        }
    }

    // Resize floor for the overview drag-resize gesture, matched to the canvas
    // projection floor so the preview does not snap wider on release.
    public const double ResizeMinWidth = Canvas.MinWindowWidth;
    public const double ResizeMinHeight = Canvas.MinWindowHeight;

    /// <summary>
    /// Resize the world rect of the entry at <paramref name="index"/>, clamped to
    /// the resize floor. Top-left anchored: only W/H change, never X/Y.
    /// </summary>
    public void ResizeAt(int index, double newW, double newH)
    {
        if (index < 0 || index >= _windows.Count) return;
        if (IsNavigationExcluded(index)) return;
        var entry = _windows[index];
        var w = entry.World;
        w.W = Math.Max(ResizeMinWidth, newW);
        w.H = Math.Max(ResizeMinHeight, newH);
        _windows[index] = entry with { World = w };
    }

    /// <summary>Index of the entry with this HWND, or -1.</summary>
    public int IndexOfHwnd(IntPtr hWnd)
    {
        for (int i = 0; i < _windows.Count; i++)
            if (_windows[i].HWnd == hWnd) return i;
        return -1;
    }

    /// <summary>
    /// Resolve which window F15 should close: the hovered entry wins, else the
    /// selected one. Returns zero when neither resolves to a live entry.
    /// </summary>
    public IntPtr ResolveCloseTargetHwnd(int hoverIndex, int selectedIndex)
    {
        int idx = hoverIndex >= 0 ? hoverIndex : selectedIndex;
        if (idx < 0 || idx >= _windows.Count) return IntPtr.Zero;
        return _windows[idx].HWnd;
    }
}
