using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class LauncherIndexTests
{
    private static LauncherCandidate Window(string display, string fuzzy, int baseScore = 0, IntPtr hWnd = default) =>
        new(LauncherItemKind.Window, display, BaseScore: baseScore, HWnd: hWnd, FuzzyText: fuzzy);

    private static LauncherCandidate App(string display) =>
        new(LauncherItemKind.App, display, LaunchPath: display + ".lnk");

    private static LauncherCandidate Command(string id, string display) =>
        new(LauncherItemKind.Command, display, CommandId: id, FuzzyText: display);

    // ==================== ParseQuery ====================

    // Scope arrives as a string: the theory signature must not expose the
    // internal LauncherScope enum (xUnit1000 requires public test classes).
    [Theory]
    [InlineData(null, "All", "")]
    [InlineData("", "All", "")]
    [InlineData("   ", "All", "")]
    [InlineData("plain", "All", "plain")]
    [InlineData("@ win", "Windows", "win")]
    [InlineData("@win", "Windows", "win")]
    [InlineData(":", "Places", "")]
    [InlineData(":work", "Places", "work")]
    [InlineData(">", "Commands", "")]
    [InlineData(">exit", "Commands", "exit")]
    public void ParseQuery_SplitsScopeAndText(string? raw, string expectedScope, string expectedText)
    {
        var (scope, text) = LauncherIndex.ParseQuery(raw);
        Assert.Equal(expectedScope, scope.ToString());
        Assert.Equal(expectedText, text);
    }

    // ==================== ScoreFuzzy ====================

    [Fact]
    public void ScoreFuzzy_RanksPrefixAboveContainsAboveSubsequence()
    {
        Assert.True(LauncherIndex.ScoreFuzzy("Blender", "blend") > LauncherIndex.ScoreFuzzy("My Blender", "blend"));
        Assert.True(LauncherIndex.ScoreFuzzy("My Blender", "blend") > LauncherIndex.ScoreFuzzy("Blender", "blndr"));
    }

    [Fact]
    public void ScoreFuzzy_IsCaseInsensitiveAndHandlesCyrillic()
    {
        Assert.Equal(LauncherIndex.ScoreFuzzy("Blender", "blend"), LauncherIndex.ScoreFuzzy("BLENDER", "bLeNd"));
        Assert.True(LauncherIndex.ScoreFuzzy("Блокнот — notepad", "нот") > 0);
    }

    [Fact]
    public void ScoreFuzzy_RejectsNonMatchingAndEmptyInputs()
    {
        Assert.Equal(0, LauncherIndex.ScoreFuzzy("Blender", "xyz"));
        Assert.Equal(0, LauncherIndex.ScoreFuzzy("", "b"));
        Assert.Equal(0, LauncherIndex.ScoreFuzzy(null, "b"));
        Assert.Equal(0, LauncherIndex.ScoreFuzzy("Blender", ""));
    }

    // ==================== Query: filtering and ranking ====================

    [Fact]
    public void Query_OpenWindowBeatsAppShortcut()
    {
        var candidates = new List<LauncherCandidate>
        {
            App("Blender"),
            Window("Blender 4.2 — blender", "Blender 4.2 blender blender.exe", baseScore: 30, hWnd: new IntPtr(7)),
        };

        var results = LauncherIndex.Query(candidates, "blend");

        Assert.Equal(2, results.Count);
        Assert.Equal(LauncherItemKind.Window, results[0].Kind);
        Assert.Equal(new IntPtr(7), results[0].HWnd);
        Assert.Equal(LauncherItemKind.App, results[1].Kind);
    }

    [Fact]
    public void Query_AtScope_KeepsOnlyWindows()
    {
        var candidates = new List<LauncherCandidate>
        {
            Window("Notepad — notepad", "Notepad notepad notepad.exe"),
            App("Notepad++"),
            Command(LauncherCommands.Refresh, "Refresh Windows"),
        };

        var results = LauncherIndex.Query(candidates, "@not");

        Assert.Single(results);
        Assert.Equal(LauncherItemKind.Window, results[0].Kind);
    }

    [Fact]
    public void Query_PlacesScope_CoversBookmarksSpacesAnchorsGhostsAndScenes()
    {
        var candidates = new List<LauncherCandidate>
        {
            new(LauncherItemKind.Bookmark, "Bookmark 2: work setup", Slot: 2),
            new(LauncherItemKind.Workspace, "Workspace 3", Slot: 3),
            new(LauncherItemKind.Anchor, "Anchor: lab", WorldX: 100, WorldY: 200),
            new(LauncherItemKind.Scene, "Scene: Work", SceneName: "Work"),
            new(LauncherItemKind.SuspendedApp, "Photoshop", Pid: 42),
            App("Paint"),
        };

        var results = LauncherIndex.Query(candidates, ":work");

        Assert.Equal(3, results.Count);
        Assert.All(results, item => Assert.Contains(item.Kind, new[]
        {
            LauncherItemKind.Bookmark, LauncherItemKind.Workspace,
            LauncherItemKind.Anchor, LauncherItemKind.Scene, LauncherItemKind.SuspendedApp,
        }));
        Assert.Contains(results, item => item.Kind == LauncherItemKind.Bookmark && item.Slot == 2);
        Assert.Contains(results, item => item.Kind == LauncherItemKind.Scene && item.SceneName == "Work");
        Assert.DoesNotContain(results, item => item.Kind == LauncherItemKind.App);
    }

    [Fact]
    public void Query_CommandsScope_ExcludesWindowsAndPlaces()
    {
        var candidates = new List<LauncherCandidate>
        {
            Window("Exit dialog — exit.exe", "Exit dialog exit exit.exe"),
            new(LauncherItemKind.Workspace, "Workspace 1", Slot: 1),
            Command(LauncherCommands.Exit, "Exit"),
        };

        var results = LauncherIndex.Query(candidates, ">exi");

        Assert.Equal(LauncherCommands.Exit, results[0].CommandId);
        Assert.DoesNotContain(results, item =>
            item.Kind is LauncherItemKind.Window or LauncherItemKind.Workspace);
    }

    [Fact]
    public void Query_CommandsScope_AppendsRunEntry()
    {
        var candidates = new List<LauncherCandidate>
        {
            Command(LauncherCommands.Refresh, "Refresh Windows"),
        };

        var results = LauncherIndex.Query(candidates, ">notepad");

        var run = Assert.Single(results);
        Assert.Equal("Run: notepad", run.Display);
        Assert.Equal("notepad", run.LaunchPath);
        Assert.Equal(LauncherItemKind.App, run.Kind);
    }

    [Fact]
    public void Query_RunEntryComesAfterMatchingCommands()
    {
        var candidates = new List<LauncherCandidate>
        {
            Command(LauncherCommands.Exit, "Exit"),
            Command(LauncherCommands.ArrangeGrid, "Arrange Grid"),
        };

        var results = LauncherIndex.Query(candidates, ">ex");

        Assert.Equal(2, results.Count);
        Assert.Equal(LauncherCommands.Exit, results[0].CommandId);
        Assert.Equal("Run: ex", results[1].Display);
    }

    [Fact]
    public void Query_EmptyText_PassesEverythingThroughSortedByScore()
    {
        var candidates = new List<LauncherCandidate>
        {
            App("Zed"),
            new(LauncherItemKind.Workspace, "Workspace 1", Slot: 1),
            Command(LauncherCommands.ArrangeGrid, "Arrange Grid"),
        };

        var results = LauncherIndex.Query(candidates, "");

        Assert.Equal(3, results.Count);
        for (int i = 1; i < results.Count; i++)
            Assert.True(results[i - 1].Score >= results[i].Score);
        // Command (bonus 20) outranks workspace (bonus 15) with equal BaseScore.
        Assert.Equal(LauncherItemKind.Command, results[0].Kind);
    }

    // Bug-hunt regression: ranking must stay a stable sort — tied scores keep
    // the input order the docstring promises ("input order preserved").
    [Fact]
    public void Query_TiedScoresPreserveInputOrder()
    {
        var candidates = Enumerable.Range(0, 20)
            .Select(i => App($"App{i:00}"))
            .ToList();

        var results = LauncherIndex.Query(candidates, "");

        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"App{i:00}"),
            results.Select(r => r.Display));
    }

    [Fact]
    public void Query_EmptyText_DoesNotAppendRunEntry()
    {
        var results = LauncherIndex.Query(new List<LauncherCandidate>(), ">");
        Assert.Empty(results);

        results = LauncherIndex.Query(new List<LauncherCandidate> { Command(LauncherCommands.Exit, "Exit") }, "> ");
        Assert.Single(results);
        Assert.Equal(LauncherItemKind.Command, results[0].Kind);
    }

    [Fact]
    public void Query_EmptySources_ReturnEmpty()
    {
        Assert.Empty(LauncherIndex.Query(new List<LauncherCandidate>(), ""));
        Assert.Empty(LauncherIndex.Query(new List<LauncherCandidate>(), "blend"));
        Assert.Empty(LauncherIndex.Query(new List<LauncherCandidate>(), ">"));
    }

    [Fact]
    public void Query_CapsResultsAtMax()
    {
        var candidates = Enumerable.Range(0, LauncherIndex.MaxResults + 10)
            .Select(i => Window($"Window {i}", $"Window {i}"))
            .ToList();

        var results = LauncherIndex.Query(candidates, "window");

        Assert.Equal(LauncherIndex.MaxResults, results.Count);
    }

    [Fact]
    public void Query_ExactDisplayMatchBeatsFuzzyOnlyMatches()
    {
        var candidates = new List<LauncherCandidate>
        {
            App("blend"),
            App("blendery"),
        };

        var results = LauncherIndex.Query(candidates, "blend");

        Assert.Equal("blend", results[0].Display);
    }

    // ==================== StartMenuAppIndex ====================

    [Fact]
    public void BuildItems_StripsExtensionDedupsAndSorts()
    {
        var items = StartMenuAppIndex.BuildItems(new[]
        {
            @"C:\Shortcuts\Photoshop.lnk",
            @"C:\Shortcuts\photoshop.lnk",
            @"C:\Tools\Notepad++.lnk",
            @"C:\Broken\",
            "",
        });

        Assert.Equal(new[] { "Notepad++", "Photoshop" }, items.Select(item => item.Display));
        Assert.All(items, item =>
        {
            Assert.Equal(LauncherItemKind.App, item.Kind);
            Assert.EndsWith(".lnk", item.LaunchPath);
        });
    }
}