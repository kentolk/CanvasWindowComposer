using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>Tracks eligible canvas windows from most recently to least recently fronted.</summary>
internal sealed class MruTracker : IDisposable
{
    private readonly Canvas _canvas;
    private readonly TrackedWindowMetadata? _metadata;
    private readonly bool _includeMinimized;
    private readonly List<IntPtr> _recent = new();
    private List<IntPtr> _cycle = new();
    private int _cycleIndex;
    private bool _cycling;

    public IntPtr? CurrentSelection =>
        _cycling && _cycle.Count != 0 ? _cycle[_cycleIndex] : null;

    public IReadOnlyList<IntPtr> RecentWindows => _recent;

    public MruTracker(Canvas canvas, TrackedWindowMetadata? metadata = null, bool includeMinimized = false)
    {
        _canvas = canvas;
        _metadata = metadata;
        _includeMinimized = includeMinimized;

        foreach (var (hWnd, world) in canvas.Windows.OrderByDescending(pair => pair.Value.ZOrder))
        {
            if (IsEligible(hWnd, world))
                _recent.Add(hWnd);
        }

        canvas.FrontChanged += OnFrontChanged;
        canvas.WindowRemoved += OnWindowRemoved;
        canvas.PinnedChanged += OnPinnedChanged;
        canvas.CollapseChanged += OnCollapseChanged;
    }

    public void BeginCycle()
    {
        _cycle = _recent.Where(IsEligible).ToList();
        _cycleIndex = 0;
        _cycling = true;
    }

    public IntPtr? Step(bool forward)
    {
        if (!_cycling)
            BeginCycle();

        _cycle.RemoveAll(hWnd => !_canvas.Windows.TryGetValue(hWnd, out var world) || !IsEligible(hWnd, world));
        if (_cycle.Count == 0)
        {
            _cycleIndex = 0;
            return null;
        }

        _cycleIndex = ((_cycleIndex + (forward ? 1 : -1)) % _cycle.Count + _cycle.Count) % _cycle.Count;
        return CurrentSelection;
    }

    public IntPtr? Commit()
    {
        IntPtr? selected = CurrentSelection;
        EndCycle();
        return selected;
    }

    public void Cancel() => EndCycle();

    private bool IsEligible(IntPtr hWnd, WorldRect world) =>
        !world.PinnedToScreen &&
        (_includeMinimized || world.State != WindowState.Minimized) &&
        (_metadata?.GetWidgetMode(hWnd) ?? WidgetMode.None) == WidgetMode.None &&
        !(_metadata?.IsExcludedFromNavigation(hWnd) ?? false);

    private bool IsEligible(IntPtr hWnd) =>
        _canvas.Windows.TryGetValue(hWnd, out var world) && IsEligible(hWnd, world);

    private void OnFrontChanged(IntPtr hWnd)
    {
        if (!IsEligible(hWnd)) return;
        _recent.Remove(hWnd);
        _recent.Insert(0, hWnd);
    }

    private void OnWindowRemoved(IntPtr hWnd)
    {
        _recent.Remove(hWnd);
        int removedBeforeSelection = _cycleIndex >= 0
            ? _cycle.Take(_cycleIndex).Count(candidate => candidate == hWnd)
            : 0;
        _cycle.Remove(hWnd);
        if (removedBeforeSelection != 0)
            _cycleIndex -= removedBeforeSelection;
        if (_cycle.Count == 0)
            _cycleIndex = 0;
        else
            _cycleIndex = Math.Clamp(_cycleIndex, 0, _cycle.Count - 1);
    }

    private void OnPinnedChanged(IntPtr hWnd)
    {
        if (!_canvas.Windows.TryGetValue(hWnd, out var world) || world.PinnedToScreen)
            OnWindowRemoved(hWnd);
    }

    private void OnCollapseChanged(IntPtr hWnd)
    {
        if (!_includeMinimized && _canvas.IsCollapsed(hWnd))
            OnWindowRemoved(hWnd);
    }

    private void EndCycle()
    {
        _cycle.Clear();
        _cycleIndex = 0;
        _cycling = false;
    }

    public void Dispose()
    {
        _canvas.FrontChanged -= OnFrontChanged;
        _canvas.WindowRemoved -= OnWindowRemoved;
        _canvas.PinnedChanged -= OnPinnedChanged;
        _canvas.CollapseChanged -= OnCollapseChanged;
        EndCycle();
    }
}
