using System;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public class WindowGestureCoordinatorTests : IDisposable
{
    private const int ThickFrame = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_THICKFRAME;

    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeInputRouter _input = new();
    private readonly TrackedWindowMetadata _metadata = new();
    private readonly WindowRulesStore _rules;
    private readonly WindowManager _wm;
    private readonly WindowGestureCoordinator _coordinator;

    public WindowGestureCoordinatorTests()
    {
        _rules = new WindowRulesStore(Path.GetTempPath());
        _wm = new WindowManager(_canvas, _api, _config, _input,
            clock: null, vds: null, useAsyncProjection: false,
            rules: _rules, metadata: _metadata);
        _coordinator = new WindowGestureCoordinator(_canvas, _wm, _input, _metadata, _rules, _api);
    }

    public void Dispose()
    {
        _coordinator.Dispose();
        _wm.Dispose();
    }

    private IntPtr AddTrackedWindow(int x = 100, int y = 100, int w = 400, int h = 300,
        int style = ThickFrame, uint pid = 1)
    {
        var hWnd = (IntPtr)42;
        _api.AddWindow(hWnd, x, y, w, h, pid, style, manageable: true, title: "Test");
        _api.HitTest = (_, _) => hWnd;
        _wm.RegisterWindow(hWnd);
        return hWnd;
    }

    // ==================== Alt+LMB drag ====================

    [Fact]
    public void AltLeftDrag_MovesWindowAndCanvas()
    {
        IntPtr hWnd = AddTrackedWindow();

        Assert.True(_input.AltLeftDownFilter!(200, 200));
        Assert.True(_wm.SuspendReconcile);

        _input.RaiseWindowGestureMoved(250, 220);
        Assert.Equal(150, _api.Windows[hWnd].X);
        Assert.Equal(120, _api.Windows[hWnd].Y);
        Assert.Equal(400, _api.Windows[hWnd].W); // drag never resizes
        Assert.Equal(300, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureEnded();
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(150, _canvas.Windows[hWnd].X);
        Assert.Equal(120, _canvas.Windows[hWnd].Y);
    }

    [Fact]
    public void AltLeftDrag_RejectsFixedWidget()
    {
        IntPtr hWnd = AddTrackedWindow();
        _metadata.Set(hWnd, WidgetMode.Fixed);

        Assert.False(_input.AltLeftDownFilter!(200, 200));
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(100, _api.Windows[hWnd].X);
    }

    [Fact]
    public void AltLeftDrag_RejectsPinnedWindow()
    {
        IntPtr hWnd = AddTrackedWindow();
        _canvas.SetPinnedToScreen(hWnd, true);

        Assert.False(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_RejectsUntrackedWindow()
    {
        _api.HitTest = (_, _) => (IntPtr)999; // never registered on the canvas
        Assert.False(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_RejectsWhenRuleExplicitlyPassesCombo()
    {
        IntPtr hWnd = AddTrackedWindow();
        _api.Processes[1] = ("photoshop", @"C:\Program Files\Adobe\Photoshop.exe");
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "photoshop", PassMouseCombos = new[] { "alt+left" } }
        });

        Assert.False(_input.AltLeftDownFilter!(200, 200));
        // A rule passing only alt+right must not block the alt+left gesture.
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "photoshop", PassMouseCombos = new[] { "alt+right" } }
        });
        Assert.True(_input.AltLeftDownFilter!(200, 200));
    }

    [Fact]
    public void AltLeftDrag_RejectsWhenRouterDisabled()
    {
        AddTrackedWindow();
        _input.Enabled = false;
        Assert.False(_input.AltLeftDownFilter!(200, 200));
    }

    // ==================== Alt+RMB resize ====================

    [Fact]
    public void AltRightResize_ResizesWindow()
    {
        IntPtr hWnd = AddTrackedWindow();

        // Cursor in the top-left quadrant of (100,100,400,300) -> anchor (500,400).
        Assert.True(_input.AltRightDownFilter!(150, 150));
        Assert.True(_wm.SuspendReconcile);

        _input.RaiseWindowGestureMoved(200, 200);
        Assert.Equal(200, _api.Windows[hWnd].X);
        Assert.Equal(200, _api.Windows[hWnd].Y);
        Assert.Equal(300, _api.Windows[hWnd].W);
        Assert.Equal(200, _api.Windows[hWnd].H);

        _input.RaiseWindowGestureEnded();
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(300, _canvas.Windows[hWnd].W);
    }

    [Fact]
    public void AltRightResize_RejectsNonResizableWindow()
    {
        AddTrackedWindow(style: 0); // no WS_THICKFRAME
        Assert.False(_input.AltRightDownFilter!(150, 150));
    }

    [Fact]
    public void AltRightResize_RejectsWhenRuleExplicitlyPassesCombo()
    {
        IntPtr hWnd = AddTrackedWindow();
        _api.Processes[1] = ("blender", @"C:\blender.exe");
        _rules.SetRules(new[]
        {
            new WindowRule { ProcessName = "blender", PassMouseCombos = new[] { "alt+right" } }
        });

        Assert.False(_input.AltRightDownFilter!(150, 150));
    }

    // ==================== Cancellation ====================

    [Fact]
    public void Esc_CancelsAndRestoresOriginalRect()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);

        _input.RaiseEscPressed();
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(100, _api.Windows[hWnd].X);
        Assert.Equal(100, _api.Windows[hWnd].Y);
        Assert.Equal(100, _canvas.Windows[hWnd].X);
    }

    [Fact]
    public void WindowRemoved_CancelsGesture()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);

        _canvas.RemoveWindow(hWnd); // fires WindowRemoved -> cancel
        Assert.False(_wm.SuspendReconcile);
        Assert.False(_canvas.HasWindow(hWnd));
    }

    [Fact]
    public void FocusLoss_CancelsGesture()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowGestureMoved(250, 220);

        _input.RaiseWindowFocused((IntPtr)777);
        Assert.False(_wm.SuspendReconcile);
        Assert.Equal(100, _api.Windows[hWnd].X);
    }

    [Fact]
    public void FocusOnGestureTarget_DoesNotCancel()
    {
        IntPtr hWnd = AddTrackedWindow();
        Assert.True(_input.AltLeftDownFilter!(200, 200));
        _input.RaiseWindowFocused(hWnd);

        _input.RaiseWindowGestureMoved(250, 220);
        Assert.True(_wm.SuspendReconcile);
        Assert.Equal(150, _api.Windows[hWnd].X);
    }
}