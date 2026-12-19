using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace CanvasDesktop.Tests;

public class ClusterGroupStoreTests : IDisposable
{
    private readonly string _dir;
    private readonly ClusterGroupStore _store;

    public ClusterGroupStoreTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "cwc_clusters_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _store = new ClusterGroupStore(_dir);
    }

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
    }

    private static IntPtr H(int n) => (IntPtr)n;

    // ==================== Creation ====================

    [Fact]
    public void CreateGroup_RequiresTwoDistinctNonZeroHandles()
    {
        Assert.Null(_store.CreateGroup(Array.Empty<IntPtr>()));
        Assert.Null(_store.CreateGroup(new[] { H(1) }));
        Assert.Null(_store.CreateGroup(new[] { H(1), H(1) }));
        Assert.Null(_store.CreateGroup(new[] { IntPtr.Zero, H(1) }));
        Assert.Empty(_store.Groups);
    }

    [Fact]
    public void CreateGroup_AssignsSequentialIds()
    {
        var first = _store.CreateGroup(new[] { H(1), H(2) });
        var second = _store.CreateGroup(new[] { H(3), H(4) });

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(0, first!.Id);
        Assert.Equal(1, second!.Id);
        Assert.Equal(2, _store.Groups.Count);
    }

    [Fact]
    public void CreateGroup_MergesEveryExistingGroupSharingAMember()
    {
        _store.CreateGroup(new[] { H(1), H(2) });
        _store.CreateGroup(new[] { H(3), H(4) });

        // Handles 2 and 4 sit in different groups — the new group must swallow
        // both so no handle ends up in two groups.
        var merged = _store.CreateGroup(new[] { H(2), H(4) });

        Assert.NotNull(merged);
        Assert.Single(_store.Groups);
        Assert.Equal(new[] { H(2), H(4), H(1), H(3) }, merged!.Members);
        Assert.Same(merged, _store.GroupOf(H(1)));
        Assert.Same(merged, _store.GroupOf(H(3)));
    }

    [Fact]
    public void GroupOf_FindsTheOwningGroupOrNull()
    {
        var group = _store.CreateGroup(new[] { H(1), H(2), H(3) });

        Assert.Same(group, _store.GroupOf(H(2)));
        Assert.Null(_store.GroupOf(H(9)));
    }

    // ==================== Removal ====================

    [Fact]
    public void RemoveMember_DisbandsAGroupLeftBelowTwo()
    {
        _store.CreateGroup(new[] { H(1), H(2) });

        Assert.True(_store.RemoveMember(H(1)));
        Assert.Empty(_store.Groups);
        Assert.Null(_store.GroupOf(H(2)));
    }

    [Fact]
    public void RemoveMember_KeepsAGroupOfThreeIntact()
    {
        _store.CreateGroup(new[] { H(1), H(2), H(3) });

        Assert.True(_store.RemoveMember(H(1)));
        Assert.Single(_store.Groups);
        Assert.Equal(new[] { H(2), H(3) }, _store.GroupOf(H(2))!.Members);
    }

    [Fact]
    public void RemoveMember_UngroupedHandleIsANoOp()
    {
        Assert.False(_store.RemoveMember(H(42)));
    }

    [Fact]
    public void DisbandGroupOf_DissolvesTheWholeGroup()
    {
        _store.CreateGroup(new[] { H(1), H(2), H(3) });

        Assert.True(_store.DisbandGroupOf(H(3)));
        Assert.Empty(_store.Groups);
        Assert.False(_store.DisbandGroupOf(H(3)));
    }

    // ==================== Dead handles ====================

    [Fact]
    public void PruneDead_DropsDeadMembersAndDisbandsShortGroups()
    {
        _store.CreateGroup(new[] { H(1), H(2), H(3) });
        _store.CreateGroup(new[] { H(4), H(5) });

        // Windows 1 and 5 died: the first group keeps two members, the second
        // is left with one and must disband.
        Assert.True(_store.PruneDead(h => h != H(1) && h != H(5)));
        Assert.Single(_store.Groups);
        Assert.Equal(new[] { H(2), H(3) }, _store.GroupOf(H(2))!.Members);
    }

    [Fact]
    public void PruneDead_WithoutChangesReportsFalse()
    {
        _store.CreateGroup(new[] { H(1), H(2) });

        Assert.False(_store.PruneDead(_ => true));
        Assert.Single(_store.Groups);
    }

    [Fact]
    public void PruneDead_NullPredicateOnlyDisbandsDegenerateGroups()
    {
        _store.SetGroups(new[]
        {
            new ClusterGroup { Id = 0, Members = { H(1) } },
            new ClusterGroup { Id = 1, Members = { H(2), H(3) } },
        });

        Assert.True(_store.PruneDead(null));
        Assert.Single(_store.Groups);
    }

    // ==================== Transport geometry ====================

    [Fact]
    public void TranslateGroup_ShiftsEveryRectAndKeepsSizes()
    {
        var rects = new Dictionary<IntPtr, WindowRect>
        {
            [H(1)] = new WindowRect(100, 200, 300, 150),
            [H(2)] = new WindowRect(-400, -50, 120, 80),
        };

        var moved = ClusterGroupStore.TranslateGroup(rects, 350, -600);

        Assert.Equal(new WindowRect(450, -400, 300, 150), moved[H(1)]);
        // Negative coordinates are plain arithmetic.
        Assert.Equal(new WindowRect(-50, -650, 120, 80), moved[H(2)]);
        // The source dictionary is untouched.
        Assert.Equal(new WindowRect(100, 200, 300, 150), rects[H(1)]);
    }

    [Fact]
    public void TranslateGroup_PreservesMutualOffsets()
    {
        var rects = new Dictionary<IntPtr, WindowRect>
        {
            [H(1)] = new WindowRect(0, 0, 100, 100),
            [H(2)] = new WindowRect(150, -80, 100, 100),
        };

        var moved = ClusterGroupStore.TranslateGroup(rects, -1234, 567);
        var dxBefore = rects[H(2)].X - rects[H(1)].X;
        var dyBefore = rects[H(2)].Y - rects[H(1)].Y;
        var dxAfter = moved[H(2)].X - moved[H(1)].X;
        var dyAfter = moved[H(2)].Y - moved[H(1)].Y;

        Assert.Equal(dxBefore, dxAfter);
        Assert.Equal(dyBefore, dyAfter);
    }

    // ==================== Persistence ====================

    [Fact]
    public void Load_MissingFile_StartsEmpty()
    {
        _store.Load();
        Assert.Empty(_store.Groups);
    }

    [Fact]
    public void SaveAndLoad_RoundTripsIdsAndMembers()
    {
        _store.CreateGroup(new[] { H(7), H(8), H(9) });
        _store.CreateGroup(new[] { H(42) }); // refused — not saved anywhere
        _store.Save();

        var reloaded = new ClusterGroupStore(_dir);
        reloaded.Load();

        Assert.Single(reloaded.Groups);
        var group = reloaded.Groups[0];
        Assert.Equal(0, group.Id);
        Assert.Equal(new[] { H(7), H(8), H(9) }, group.Members);
    }

    [Fact]
    public void Load_BrokenJson_KeepsTheLastValidGroups()
    {
        _store.CreateGroup(new[] { H(1), H(2) });
        _store.Save();

        File.WriteAllText(_store.FilePath, "{ not json at all");

        _store.Load();
        Assert.Single(_store.Groups);
        Assert.Equal(new[] { H(1), H(2) }, _store.Groups[0].Members);
    }

    // Bug-hunt regression: an explicit "Members": null in the JSON overwrites
    // the array default — Load used to throw an NRE and kill startup.
    [Fact]
    public void Load_ExplicitNullMembers_SkipsTheGroupInsteadOfThrowing()
    {
        File.WriteAllText(_store.FilePath,
            """
            [
              { "Id": 0, "Members": null },
              { "Id": 1, "Members": [4, 5] }
            ]
            """);

        _store.Load();

        Assert.Single(_store.Groups);
        Assert.Equal(new[] { H(4), H(5) }, _store.Groups[0].Members);
    }

    [Fact]
    public void Load_RebuildsTheOneGroupPerHandleInvariantFromFile()
    {
        File.WriteAllText(_store.FilePath,
            """
            [
              { "Id": 3, "Members": [1, 2, 2] },
              { "Id": 3, "Members": [2, 5, 6] },
              { "Id": 7, "Members": [9] }
            ]
            """);

        _store.Load();

        // Duplicate handles inside one group collapse; handle 2 also appears
        // in the second group, so the later entry drops it; the single-member
        // group is degenerate and skipped; the colliding id gets a unique
        // replacement.
        Assert.Equal(2, _store.Groups.Count);
        Assert.Equal(3, _store.Groups[0].Id);
        Assert.Equal(new[] { H(1), H(2) }, _store.Groups[0].Members);
        Assert.Equal(4, _store.Groups[1].Id);
        Assert.Equal(new[] { H(5), H(6) }, _store.Groups[1].Members);
        Assert.Same(_store.Groups[0], _store.GroupOf(H(2)));
    }

    [Fact]
    public void SetGroups_ReplacesTheWholeState()
    {
        _store.CreateGroup(new[] { H(1), H(2) });
        _store.SetGroups(new[]
        {
            new ClusterGroup { Id = 5, Members = { H(3), H(4) } },
        });

        Assert.Single(_store.Groups);
        Assert.Equal(5, _store.Groups[0].Id);
        Assert.Null(_store.GroupOf(H(1)));
        Assert.Same(_store.Groups[0], _store.GroupOf(H(4)));
    }
}