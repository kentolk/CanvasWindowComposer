using System;
using System.Collections.Generic;

namespace CanvasDesktop.Tests;

internal sealed class FakeAppConfig : IAppConfig
{
    public bool DisableSearch { get; set; }
    public bool DisableAltPan { get; set; }
    public bool DisableGreedyDraw { get; set; }
    public bool ShowScreenFixedWindowsDuringPan { get; set; } = true;
    public bool DisableMouseCurve { get; set; }
    public bool DisableZoomHotkey { get; set; }
    public int GridColumns { get; set; } = GridArranger.DefaultColumns;
    public bool EnableDragEdgeNavigation { get; set; }
    public bool AutoGridNewWindows { get; set; } = true;
    public bool FollowFocusedWindows { get; set; }
    public bool EnableCursorPan { get; set; }
    public bool EnableFuzzyLauncher { get; set; } = true;
    public bool EnableHoldAndDive { get; set; }
    public bool EnableHoldToPeek { get; set; }
    public int PeekHoldDelayMs { get; set; } = PeekController.DefaultHoldDelayMs;
    public bool EnableEcoQos { get; set; }
    public int EcoQosDelaySec { get; set; } = 15;
    public bool EcoQosLowerPriority { get; set; }
    public string EcoQosExcludeProcesses { get; set; } = "";
    public bool EnableAudioHighlight { get; set; }
    public int AudioPollIntervalMs { get; set; } = 250;
    public double AudioPeakThreshold { get; set; } = 0.02;
    public int MinimapHoldSeconds { get; set; } = 2;
    public int AutoSuspendIdleMinutes { get; set; }
    public bool EnableFocusPulse { get; set; }
    public int FocusPulseDurationMs { get; set; } = 500;
    public double FocusPulseMaxAlpha { get; set; } = 0.25;
    public string FocusPulseColor { get; set; } = "#8AB4F8";
    public bool EnableAntiOverlap { get; set; }
    public int AntiOverlapGapPx { get; set; } = 5;
    public bool EnableTabStacks { get; set; }
    public bool EnableWindowShade { get; set; }
    public int ShadeStripHeightPx { get; set; } = 34;
    public bool EnableIpc { get; set; } = true;
    public string WindowPlacement { get; set; } = "default";
    public bool DisableFitHotkey { get; set; }
    public bool DisableFillFreeSpace { get; set; }
    public bool EnableMruSwitcher { get; set; }
    public string RestoreWindowsMode { get; set; } = "off";
    public bool SuspendOnClose { get; set; }
    public bool EnableInfiniteWallpaper { get; set; }
    public string WallpaperMode { get; set; } = "dot_grid";
    public string WallpaperImagePath { get; set; } = "";
    public bool WallpaperMirrorTile { get; set; }
    public string WallpaperShaderPath { get; set; } = "";
    public double ZoomClickThreshold { get; set; } = 0.5;
    public double UnfocusedOpacity { get; set; } = 1.0;
    public bool FocusFollowsMouse { get; set; }

    private readonly Dictionary<int, (double X, double Y)> _workspaces = new();

    public bool TryGetWorkspacePosition(int slot, out double x, out double y)
    {
        if (_workspaces.TryGetValue(slot, out var pos))
        {
            x = pos.X;
            y = pos.Y;
            return true;
        }
        x = 0;
        y = 0;
        return false;
    }

    public void SetWorkspacePosition(int slot, double x, double y)
    {
        _workspaces[slot] = (x, y);
    }

    public void SetEnableEcoQos(bool value)
    {
        EnableEcoQos = value;
        RaiseChanged();
    }

    public void SetUnfocusedOpacity(double value)
    {
        UnfocusedOpacity = Math.Clamp(value, 0.1, 1.0);
        RaiseChanged();
    }

    public void SetMinimapHoldSeconds(int value)
    {
        MinimapHoldSeconds = Math.Clamp(value, 0, 60);
        RaiseChanged();
    }

    public event Action? Changed;

    /// <summary>Test helper: raise <see cref="Changed"/> after flipping flags.</summary>
    public void RaiseChanged()
    {
        Changed?.Invoke();
    }
}
