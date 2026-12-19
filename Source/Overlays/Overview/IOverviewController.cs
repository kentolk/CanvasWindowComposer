using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// The slice of <see cref="OverviewManager"/> that the orchestrator drives.
/// Lets tests stand in a fake without spinning up D3D11 + per-monitor forms.
/// </summary>
internal interface IOverviewController
{
    event Action<OverviewMode, OverviewMode>? BeforeModeChanged;
    IReadOnlyList<IntPtr> MonitorHandles { get; }
    OverviewMode CurrentMode { get; }
    void TransitionTo(OverviewMode target, bool syncCameraOnClose = true);
    void CancelInertia();
    void SyncCamera();
    void RecordPanDelta(int dx, int dy);
    void ReleaseInertia();

    /// <summary>
    /// Hold-and-dive (step 15): try to consume an Alt+Q press as the start of
    /// a hold gesture. Returns false when the feature is off and the caller
    /// should run the legacy overview toggle instead; true when the press was
    /// consumed (feature on, or a gesture already in flight).
    /// </summary>
    bool TryBeginHoldAndDive();

    /// <summary>Abandon an in-flight hold-and-dive gesture (Esc / Alt+Tab).</summary>
    void CancelHoldAndDive();

    /// <summary>True while a hold-and-dive gesture owns the activation key.</summary>
    bool IsHoldDiveActive { get; }
}
