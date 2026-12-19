using System;
using System.Collections.Generic;

namespace CanvasDesktop;

/// <summary>
/// One ordered group of windows sharing a single rect (step 13): the members
/// keep their tab order in <see cref="Members"/>, exactly one member is the
/// <see cref="Active"/> tab, and the geometry of the whole stack is whatever
/// rect the active tab currently occupies — moving or resizing one member
/// moves and resizes all of them. The store holds no geometry itself; the
/// service applies it through the canvas.
/// </summary>
internal sealed class TabStack
{
    public int Id { get; init; }

    /// <summary>Tab order; index 0 is the first tab, not necessarily the active one.</summary>
    public List<IntPtr> Members { get; } = new();

    /// <summary>The visible tab; always one of <see cref="Members"/>.</summary>
    public IntPtr Active { get; set; }
}

/// <summary>
/// Pure in-memory registry of window tab stacks (step 13). Invariants: a
/// window belongs to at most one stack, a stack always has at least two
/// members (it disbands below that), and the active tab is always a member.
/// No persistence — stacks are a live-session structure; the shared rect of
/// the members is what <see cref="WindowManager.SavePositions"/> keeps.
/// </summary>
internal sealed class TabStackStore
{
    private readonly List<TabStack> _stacks = new();
    private int _nextId = 1;

    public IReadOnlyList<TabStack> Stacks => _stacks;

    /// <summary>The stack <paramref name="hWnd"/> belongs to, or null.</summary>
    public TabStack? StackOf(IntPtr hWnd)
    {
        foreach (var stack in _stacks)
            if (stack.Members.Contains(hWnd))
                return stack;
        return null;
    }

    public bool IsStacked(IntPtr hWnd) => StackOf(hWnd) is not null;

    /// <summary>
    /// Creates a stack from <paramref name="hWnds"/> (at least two distinct
    /// non-zero handles). Members already sitting in another stack are pulled
    /// out of it first (which may disband that stack). <paramref name="active"/>
    /// defaults to the first member; a handle outside the set is refused.
    /// </summary>
    public TabStack? Create(IEnumerable<IntPtr> hWnds, IntPtr? active = null)
    {
        var members = new List<IntPtr>();
        foreach (IntPtr hWnd in hWnds)
        {
            if (hWnd == IntPtr.Zero) continue;
            if (members.Contains(hWnd)) continue;
            members.Add(hWnd);
        }
        // Only after the set is valid: detaching first would silently pull a
        // window out of its old stack even when the create is refused.
        if (members.Count < 2) return null;

        foreach (IntPtr hWnd in members)
            DetachQuietly(hWnd);

        IntPtr activeTab = active ?? members[0];
        if (!members.Contains(activeTab)) activeTab = members[0];

        var stack = new TabStack { Id = _nextId++, Active = activeTab };
        stack.Members.AddRange(members);
        _stacks.Add(stack);
        return stack;
    }

    /// <summary>
    /// Adds <paramref name="hWnd"/> to the stack <paramref name="onto"/>
    /// belongs to (the Ctrl-drop-onto-a-stacked-window case). False when
    /// either handle is unknown or both already sit in the same stack.
    /// </summary>
    public bool AddMember(IntPtr hWnd, IntPtr onto)
    {
        if (hWnd == IntPtr.Zero || onto == IntPtr.Zero) return false;
        var stack = StackOf(onto);
        if (stack is null) return false;
        if (stack.Members.Contains(hWnd)) return false;

        DetachQuietly(hWnd);
        stack.Members.Add(hWnd);
        return true;
    }

    /// <summary>
    /// Removes <paramref name="hWnd"/> from its stack. The stack disbands
    /// when fewer than two members remain. Returns true when something was
    /// removed.
    /// </summary>
    public bool RemoveMember(IntPtr hWnd)
    {
        var stack = StackOf(hWnd);
        if (stack is null) return false;

        stack.Members.Remove(hWnd);
        if (stack.Members.Count < 2)
        {
            _stacks.Remove(stack);
            return true;
        }

        // The active tab left: the first remaining member takes over so the
        // invariant "active is a member" holds.
        if (stack.Active == hWnd)
            stack.Active = stack.Members[0];
        return true;
    }

    /// <summary>
    /// Makes <paramref name="hWnd"/> the active tab of its stack without
    /// touching the tab order. False when the handle is not a member.
    /// </summary>
    public bool Activate(IntPtr hWnd)
    {
        var stack = StackOf(hWnd);
        if (stack is null || !stack.Members.Contains(hWnd)) return false;
        stack.Active = hWnd;
        return true;
    }

    /// <summary>
    /// Moves the active tab of the stack containing <paramref name="from"/>
    /// one step in <paramref name="direction"/> (+1/-1, wrapping around the
    /// tab order). False when no stack, fewer than two members, or a bad
    /// direction.
    /// </summary>
    public bool CycleActive(IntPtr from, int direction)
    {
        if (direction != 1 && direction != -1) return false;
        var stack = StackOf(from);
        if (stack is null || stack.Members.Count < 2) return false;

        int index = stack.Members.IndexOf(stack.Active);
        if (index < 0) index = 0;
        stack.Active = stack.Members[(index + direction + stack.Members.Count) % stack.Members.Count];
        return true;
    }

    /// <summary>
    /// Drops members the predicate calls dead and disbands stacks left with
    /// fewer than two. Returns true when any stack changed (the UI refreshes
    /// on true).
    /// </summary>
    public bool PruneDead(Func<IntPtr, bool> alive)
    {
        bool changed = false;
        for (int i = _stacks.Count - 1; i >= 0; i--)
        {
            var stack = _stacks[i];
            int before = stack.Members.Count;
            stack.Members.RemoveAll(hWnd => !alive(hWnd));
            if (stack.Members.Count != before) changed = true;

            if (stack.Members.Count < 2)
            {
                _stacks.RemoveAt(i);
                changed = true;
                continue;
            }
            if (!stack.Members.Contains(stack.Active))
            {
                stack.Active = stack.Members[0];
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>Disbands every stack (flag switched off, shutdown).</summary>
    public void Clear() => _stacks.Clear();

    private void DetachQuietly(IntPtr hWnd)
    {
        var stack = StackOf(hWnd);
        if (stack is not null) RemoveMember(hWnd);
    }

    /// <summary>
    /// The synchronized move/resize operation: every member of the stack ends
    /// up on exactly <paramref name="shared"/> (the rect the stack currently
    /// shows). Dead/untracked handles are skipped by the caller — the helper
    /// is pure geometry bookkeeping only.
    /// </summary>
    public static Dictionary<IntPtr, WorldRect> ApplySharedRect(
        IEnumerable<IntPtr> members, WorldRect shared)
    {
        var result = new Dictionary<IntPtr, WorldRect>();
        foreach (IntPtr hWnd in members)
            result[hWnd] = shared;
        return result;
    }
}