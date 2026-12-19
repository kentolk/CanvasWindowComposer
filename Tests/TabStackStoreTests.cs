using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public sealed class TabStackStoreTests
{
    private static IntPtr H(int n) => (IntPtr)n;

    private static WorldRect R(double x, double y, double w = 100, double h = 100) =>
        new() { X = x, Y = y, W = w, H = h };

    [Fact]
    public void Create_TwoWindows_StacksWithFirstAsActive()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2) });

        Assert.NotNull(stack);
        Assert.Equal(new IntPtr[] { H(1), H(2) }, stack!.Members);
        Assert.Equal(H(1), stack.Active);
        Assert.Same(stack, store.StackOf(H(2)));
        Assert.True(store.IsStacked(H(1)));
        Assert.False(store.IsStacked(H(3)));
    }

    [Fact]
    public void Create_ExplicitActive_KeepsTheTabOrder()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2), H(3) }, active: H(3));

        Assert.NotNull(stack);
        Assert.Equal(new IntPtr[] { H(1), H(2), H(3) }, stack!.Members);
        Assert.Equal(H(3), stack.Active);
    }

    [Fact]
    public void Create_Refuses_SingleWindow_ZeroAndDuplicateHandles()
    {
        var store = new TabStackStore();
        Assert.Null(store.Create(Array.Empty<IntPtr>()));
        Assert.Null(store.Create(new[] { H(1) }));
        Assert.Null(store.Create(new[] { IntPtr.Zero, H(1) }));
        Assert.Null(store.Create(new[] { H(1), H(1) }));
        Assert.Empty(store.Stacks);
    }

    [Fact]
    public void Create_ActiveOutsideTheSet_FallsBackToTheFirstMember()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2) }, active: H(9));

        Assert.NotNull(stack);
        Assert.Equal(H(1), stack!.Active);
    }

    [Fact]
    public void Create_PullsWindowsOutOfTheirOldStacks()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });
        store.Create(new[] { H(2), H(3) });

        // The old stack fell below two members and disbanded; 2 now sits in
        // exactly one stack.
        Assert.Single(store.Stacks);
        Assert.Same(store.Stacks[0], store.StackOf(H(2)));
        Assert.False(store.IsStacked(H(1)));
        Assert.Equal(new IntPtr[] { H(2), H(3) }, store.Stacks[0].Members);
    }

    [Fact]
    public void AddMember_JoinsTheStackOfTheTarget()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });

        Assert.True(store.AddMember(H(3), H(1)));
        Assert.Equal(new IntPtr[] { H(1), H(2), H(3) }, store.StackOf(H(3))!.Members);
        Assert.Single(store.Stacks);
    }

    [Fact]
    public void AddMember_Refuses_UnstackedTarget_AndDuplicates()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });

        Assert.False(store.AddMember(H(3), H(9)));   // target not stacked
        Assert.False(store.AddMember(H(1), H(2)));   // already a member
        Assert.False(store.AddMember(IntPtr.Zero, H(1)));
        Assert.False(store.AddMember(H(3), IntPtr.Zero));
        Assert.Single(store.Stacks);
        Assert.Equal(2, store.StackOf(H(1))!.Members.Count);
    }

    [Fact]
    public void AddMember_PullsTheWindowOutOfAnotherStack()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });
        store.Create(new[] { H(3), H(4) });

        Assert.True(store.AddMember(H(3), H(1)));

        // Stack {3,4} lost a member and disbanded; 3 joined {1,2}.
        Assert.Single(store.Stacks);
        Assert.True(store.IsStacked(H(2)));
        Assert.Equal(new IntPtr[] { H(1), H(2), H(3) }, store.Stacks[0].Members);
    }

    [Fact]
    public void RemoveMember_ActiveLeaves_TheFirstMemberTakesOver()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2), H(3) }, active: H(1))!;

        Assert.True(store.RemoveMember(H(1)));
        Assert.Equal(H(2), stack.Active);
        Assert.Equal(new IntPtr[] { H(2), H(3) }, stack.Members);
    }

    [Fact]
    public void RemoveMember_DownToOne_DisbandsTheStack()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });

        Assert.True(store.RemoveMember(H(1)));
        Assert.Empty(store.Stacks);
        Assert.False(store.IsStacked(H(2)));
        Assert.False(store.RemoveMember(H(9)));
    }

    [Fact]
    public void CycleActive_WrapsAroundTheTabOrder()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2), H(3) }, active: H(1))!;

        Assert.True(store.CycleActive(stack.Active, 1));
        Assert.Equal(H(2), stack.Active);
        Assert.True(store.CycleActive(stack.Active, 1));
        Assert.Equal(H(3), stack.Active);
        Assert.True(store.CycleActive(stack.Active, 1)); // wrap
        Assert.Equal(H(1), stack.Active);
        Assert.True(store.CycleActive(stack.Active, -1)); // wrap back
        Assert.Equal(H(3), stack.Active);
    }

    [Fact]
    public void CycleActive_Refuses_BadDirectionAndForeignHandles()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2) })!;

        Assert.False(store.CycleActive(stack.Active, 0));
        Assert.False(store.CycleActive(stack.Active, 7));
        Assert.False(store.CycleActive(H(9), 1));
        Assert.Equal(H(1), stack.Active);
    }

    [Fact]
    public void PruneDead_DropsDeadMembers_FixesActiveAndDisbands()
    {
        var store = new TabStackStore();
        var surviving = store.Create(new[] { H(1), H(2), H(3) }, active: H(1))!;
        store.Create(new[] { H(4), H(5) });

        // 1 is dead, 4 and 5 are dead: the first stack survives with a new
        // active tab, the second disbands entirely.
        bool changed = store.PruneDead(hWnd => hWnd != H(1) && (hWnd != H(4) && hWnd != H(5)));
        Assert.True(changed);
        Assert.Single(store.Stacks);
        Assert.Equal(new IntPtr[] { H(2), H(3) }, surviving.Members);
        Assert.Equal(H(2), surviving.Active);
    }

    [Fact]
    public void PruneDead_WithNothingDead_ReturnsFalse()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });
        Assert.False(store.PruneDead(_ => true));
        Assert.Single(store.Stacks);
    }

    [Fact]
    public void Clear_DisbandsEverything()
    {
        var store = new TabStackStore();
        store.Create(new[] { H(1), H(2) });
        store.Clear();
        Assert.Empty(store.Stacks);
        Assert.False(store.IsStacked(H(1)));
    }

    [Fact]
    public void ApplySharedRect_PutsEveryMemberOnOneRect()
    {
        var store = new TabStackStore();
        var stack = store.Create(new[] { H(1), H(2), H(3) })!;
        var shared = R(10, 20, 300, 400);

        var rects = TabStackStore.ApplySharedRect(stack.Members, shared);

        Assert.Equal(3, rects.Count);
        foreach (IntPtr hWnd in stack.Members)
        {
            Assert.Equal(10, rects[hWnd].X);
            Assert.Equal(20, rects[hWnd].Y);
            Assert.Equal(300, rects[hWnd].W);
            Assert.Equal(400, rects[hWnd].H);
        }
    }
}

public sealed class TabStackServiceTests : IDisposable
{
    private readonly Canvas _canvas = new();
    private readonly FakeWindowApi _api = new();
    private readonly FakeInputRouter _input = new();
    private readonly FakeAppConfig _config = new();
    private readonly FakeClock _clock = new();
    private readonly WindowManager _wm;
    private readonly TabStackService _service;
    private readonly List<IntPtr> _activated = new();
    private int _nextHandle = 40;

    public TabStackServiceTests()
    {
        _config.EnableTabStacks = true;
        _wm = new WindowManager(_canvas, _api, _config, _input, _clock, useAsyncProjection: false);
        _service = new TabStackService(_canvas, _wm, _api, _input, _config,
            activate: hWnd => _activated.Add(hWnd));
    }

    public void Dispose()
    {
        _service.Dispose();
        _wm.Dispose();
    }

    private IntPtr AddWindow(int x, int y, int w = 100, int h = 100, string title = "Test")
    {
        IntPtr hWnd = (IntPtr)_nextHandle++;
        _api.AddWindow(hWnd, x, y, w, h, pid: 1, manageable: true, title: title);
        _canvas.SetWindow(hWnd, x, y, w, h);
        return hWnd;
    }

    private IntPtr DropStack() => CreateDrop(100, 100, 300, 300);

    /// <summary>Two windows stacked: dragged at (100,100), onto at (300,300).</summary>
    private IntPtr CreateDrop(int x, int y, int ontoX, int ontoY)
    {
        IntPtr dragged = AddWindow(x, y);
        IntPtr onto = AddWindow(ontoX, ontoY);
        _service.OnStackDropRequested(dragged, onto);
        return dragged;
    }

    [Fact]
    public void FlagOff_NoStackIsCreated()
    {
        _config.EnableTabStacks = false;
        IntPtr dragged = AddWindow(0, 0);
        IntPtr onto = AddWindow(50, 0);

        _service.OnStackDropRequested(dragged, onto);

        Assert.Empty(_service.Store.Stacks);
        Assert.Empty(_activated);
    }

    [Fact]
    public void CtrlDrop_CreatesTheStack_WithTheDraggedWindowActive()
    {
        IntPtr dragged = DropStack();

        var stack = _service.Store.StackOf(dragged);
        Assert.NotNull(stack);
        Assert.Equal(2, stack!.Members.Count);
        Assert.Equal(dragged, stack.Active);
        Assert.Contains(dragged, _activated);
        Assert.Contains(dragged, _api.FrontedWindows);
    }

    [Fact]
    public void CtrlDrop_ParksTheInactiveMemberBehindTheActiveOne()
    {
        IntPtr dragged = DropStack();
        IntPtr onto = (IntPtr)(_nextHandle - 1);

        // The inactive member is parked directly behind the active one.
        Assert.Contains((onto, dragged), _api.ParkedWindows);
    }

    [Fact]
    public void CtrlDropOntoASingleWindowRefuses_NoStack()
    {
        IntPtr dragged = AddWindow(0, 0);
        _service.OnStackDropRequested(dragged, dragged); // same window: no-op

        Assert.Empty(_service.Store.Stacks);
    }

    [Fact]
    public void CtrlDropOntoAStackedWindow_JoinsAndAdoptsItsSharedRect()
    {
        IntPtr a = DropStack();                    // stack {a, b} on a's rect
        IntPtr b = (IntPtr)(_nextHandle - 1);
        _canvas.SetWindow(b, 500, 500, 100, 100);  // the stack's visible tab moves
        IntPtr c = AddWindow(0, 0);

        _service.OnStackDropRequested(c, b);       // Ctrl-drop c onto the stack

        var stack = _service.Store.StackOf(a);
        Assert.NotNull(stack);
        Assert.Equal(3, stack!.Members.Count);
        AssertStackOnRect(a, 500, 500);
        AssertStackOnRect(c, 500, 500);
    }

    private void AssertStackOnRect(IntPtr hWnd, double x, double y)
    {
        var world = _canvas.Windows[hWnd];
        Assert.Equal(x, world.X);
        Assert.Equal(y, world.Y);
        Assert.Equal(100, world.W);
        Assert.Equal(100, world.H);
    }

    [Fact]
    public void OnWindowLanded_MovesTheWholeStackToTheLandedRect()
    {
        IntPtr a = DropStack();
        IntPtr b = (IntPtr)(_nextHandle - 1);
        _canvas.SetWindow(a, 200, 200, 100, 100);

        _service.OnWindowLanded(a);

        Assert.Equal(200, _canvas.Windows[b].X);
        Assert.Equal(200, _canvas.Windows[b].Y);
        // The move reached the real window, not just the canvas.
        Assert.Contains(_api.SetPositionCalls, c => c.hWnd == b && c.x == 200 && c.y == 200);
    }

    [Fact]
    public void OnWindowLanded_ResizesTheWholeStack()
    {
        IntPtr a = DropStack();
        IntPtr b = (IntPtr)(_nextHandle - 1);
        _canvas.SetWindow(a, 100, 100, 640, 480);

        _service.OnWindowLanded(a);

        Assert.Equal(640, _canvas.Windows[b].W);
        Assert.Equal(480, _canvas.Windows[b].H);
    }

    [Fact]
    public void OnWindowLanded_NonMember_DoesNothing()
    {
        IntPtr lone = AddWindow(50, 50);

        _service.OnWindowLanded(lone);

        Assert.Empty(_api.SetPositionCalls);
        Assert.Empty(_service.Store.Stacks);
    }

    [Fact]
    public void CycleStack_FollowsTheForegroundWindowAndWraps()
    {
        IntPtr a = DropStack();
        IntPtr b = (IntPtr)(_nextHandle - 1);

        _api.ForegroundWindow = a;
        _service.CycleStack(1);
        Assert.Equal(b, _service.Store.StackOf(a)!.Active);

        _api.ForegroundWindow = b;
        _service.CycleStack(1); // wraps back to a
        Assert.Equal(a, _service.Store.StackOf(a)!.Active);
    }

    [Fact]
    public void CycleStack_WithoutAStackedForeground_FallsBackToTheShownStack()
    {
        IntPtr a = DropStack();
        _api.ForegroundWindow = (IntPtr)999; // not stacked

        _service.CycleStack(1);

        Assert.Equal((IntPtr)(_nextHandle - 1), _service.Store.StackOf(a)!.Active);
    }

    [Fact]
    public void CycleStack_FlagOff_DoesNothing()
    {
        IntPtr a = DropStack();
        _config.EnableTabStacks = false;
        _api.ForegroundWindow = a;

        _service.CycleStack(1);

        Assert.Equal(a, _service.Store.StackOf(a)!.Active);
    }

    [Fact]
    public void TabCycleHotkey_CyclesTheStack()
    {
        IntPtr a = DropStack();
        IntPtr b = (IntPtr)(_nextHandle - 1);
        _api.ForegroundWindow = a;

        _input.RaiseTabCycleHotkey();

        Assert.Equal(b, _service.Store.StackOf(a)!.Active);
        Assert.Contains(b, _activated);
    }

    [Fact]
    public void WindowDestroyed_RemovesTheMember_AndDisbandsALastPair()
    {
        IntPtr a = DropStack();
        _input.RaiseWindowDestroyed(a);

        Assert.Empty(_service.Store.Stacks);
    }

    [Fact]
    public void WindowDestroyed_KeepsTheRestOfALargerStack()
    {
        IntPtr a = DropStack();
        IntPtr b = (IntPtr)(_nextHandle - 1);
        IntPtr c = AddWindow(700, 700);
        _service.OnStackDropRequested(c, a);

        _input.RaiseWindowDestroyed(b);

        var stack = _service.Store.StackOf(a);
        Assert.NotNull(stack);
        Assert.Equal(2, stack!.Members.Count);
        Assert.DoesNotContain(b, stack.Members);
    }

    [Fact]
    public void ConfigChanged_Off_TearsEveryStackDown()
    {
        DropStack();
        Assert.Single(_service.Store.Stacks);

        _config.EnableTabStacks = false;
        _config.RaiseChanged();

        Assert.Empty(_service.Store.Stacks);
    }

    [Fact]
    public void IsStackedWindow_OnlyMarksMembers()
    {
        IntPtr a = DropStack();
        IntPtr lone = AddWindow(900, 900);

        Assert.True(_service.IsStackedWindow(a));
        Assert.False(_service.IsStackedWindow(lone));
    }

    [Fact]
    public void Dispose_StopsResponding()
    {
        IntPtr a = DropStack();
        var stack = _service.Store.StackOf(a);
        _service.Dispose();

        // Every route into the service is dead after Dispose: the destroy
        // event no longer reaches it and the public entry points no-op.
        _input.RaiseWindowDestroyed(a);
        _service.OnStackDropRequested((IntPtr)_nextHandle, (IntPtr)(_nextHandle + 1));
        _service.CycleStack(1);

        Assert.NotNull(stack);
        Assert.Equal(2, stack!.Members.Count);
        Assert.Equal(a, stack.Active);
    }
}