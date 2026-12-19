using System;
using System.Collections.Generic;
using System.Linq;

namespace CanvasDesktop;

/// <summary>Result categories the unified launcher can surface (step 14).</summary>
internal enum LauncherItemKind
{
    Window,
    SuspendedApp,
    Bookmark,
    Workspace,
    Anchor,
    Scene,
    App,
    Command,
}

/// <summary>
/// One unscored launcher candidate. Sources build these; <see cref="LauncherIndex"/>
/// scores and ranks them. Payload fields stay zero/null for kinds that do not use
/// them (e.g. <see cref="Pid"/> only for <see cref="LauncherItemKind.SuspendedApp"/>).
/// </summary>
internal sealed record LauncherCandidate(
    LauncherItemKind Kind,
    string Display,
    string? Subtitle = null,
    int BaseScore = 0,
    IntPtr HWnd = default,
    int Pid = 0,
    int Slot = 0,
    string? CommandId = null,
    string? LaunchPath = null,
    double WorldX = 0,
    double WorldY = 0,
    string? SceneName = null,
    string? FuzzyText = null);

/// <summary>A candidate plus its final launcher score.</summary>
internal sealed record LauncherItem(LauncherCandidate Candidate, int Score)
{
    public LauncherItemKind Kind => Candidate.Kind;
    public string Display => Candidate.Display;
    public string? Subtitle => Candidate.Subtitle;
    public IntPtr HWnd => Candidate.HWnd;
    public int Pid => Candidate.Pid;
    public int Slot => Candidate.Slot;
    public string? CommandId => Candidate.CommandId;
    public string? LaunchPath => Candidate.LaunchPath;
    public double WorldX => Candidate.WorldX;
    public double WorldY => Candidate.WorldY;
    public string? SceneName => Candidate.SceneName;
}

/// <summary>Query scopes selected by the leading filter character.</summary>
internal enum LauncherScope
{
    All,
    Windows,
    Places,
    Commands,
}

/// <summary>
/// Quick canvas commands the launcher can run. Scene switching (step 14
/// spec, roadmap step 22) is not a command: scenes surface as their own
/// <see cref="LauncherItemKind.Scene"/> candidates carrying the scene name.
/// </summary>
internal static class LauncherCommands
{
    public const string ArrangeGrid = "arrange-grid";
    public const string Refresh = "refresh";
    public const string SuspendFront = "suspend-front";
    public const string ToggleEdgePan = "toggle-edge-pan";
    public const string PortalAdd = "portal-add";
    public const string ToggleEcoQos = "toggle-eco-qos";
    public const string Exit = "exit";

    public static IReadOnlyList<(string Id, string Display)> All { get; } =
        new (string, string)[]
        {
            (ArrangeGrid, "Arrange Grid"),
            (Refresh, "Refresh Windows"),
            (SuspendFront, "Suspend Front Window"),
            (ToggleEdgePan, "Toggle Edge Pan"),
            (PortalAdd, "Add Portal (Window Under Cursor)"),
            (ToggleEcoQos, "Toggle EcoQoS"),
            (Exit, "Exit"),
        };
}

/// <summary>
/// Pure fuzzy filtering and ranking for the unified launcher. No Win32, no UI:
/// sources hand in candidates, this decides scope filtering, scores and order.
/// Windows rank above app shortcuts through the kind bonus plus the source's
/// ScoreMatch-derived BaseScore.
/// </summary>
internal static class LauncherIndex
{
    public const int MaxResults = 50;

    private const int WindowBonus = 40;
    private const int CommandBonus = 20;
    private const int SuspendedBonus = 20;
    private const int PlaceBonus = 15;
    private const int AnchorBonus = 10;

    private const int ExactBonus = 100;
    private const int ContainsScore = 50;
    private const int PrefixScore = 70;
    private const int FuzzyFloor = 10;
    private const int FuzzyCap = 38;
    private const int RunBonus = 5;

    /// <summary>
    /// Splits a raw query into scope + text. '@' limits to windows, ':' to
    /// places (bookmarks, working spaces, anchors, suspended apps), '>' to
    /// commands plus the raw "Run" entry. The prefix must be the first
    /// character; anything else is an All-scope query.
    /// </summary>
    internal static (LauncherScope Scope, string Text) ParseQuery(string? raw)
    {
        string text = (raw ?? string.Empty).Trim();
        if (text.Length == 0) return (LauncherScope.All, string.Empty);

        return text[0] switch
        {
            '@' => (LauncherScope.Windows, text[1..].Trim()),
            ':' => (LauncherScope.Places, text[1..].Trim()),
            '>' => (LauncherScope.Commands, text[1..].Trim()),
            _ => (LauncherScope.All, text),
        };
    }

    /// <summary>
    /// Filters, scores and ranks candidates for the raw query. An empty query
    /// lets everything through unranked (input order preserved, ties by score).
    /// Commands scope always appends a trailing "Run: &lt;text&gt;" entry when
    /// text is present, so a query that matches nothing still launches.
    /// </summary>
    public static List<LauncherItem> Query(IEnumerable<LauncherCandidate> candidates, string? raw)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var (scope, text) = ParseQuery(raw);

        var scored = new List<LauncherItem>();
        foreach (LauncherCandidate candidate in candidates)
        {
            if (!InScope(candidate.Kind, scope)) continue;

            if (text.Length == 0)
            {
                scored.Add(new LauncherItem(candidate, candidate.BaseScore + KindBonus(candidate.Kind)));
                continue;
            }

            string haystack = candidate.FuzzyText ?? candidate.Display;
            int fuzzy = ScoreFuzzy(haystack, text);
            if (fuzzy <= 0) continue;

            int score = fuzzy + candidate.BaseScore + KindBonus(candidate.Kind);
            if (string.Equals(candidate.Display, text, StringComparison.OrdinalIgnoreCase))
                score += ExactBonus;
            scored.Add(new LauncherItem(candidate, score));
        }

        // OrderByDescending is a stable sort: equal scores keep the input
        // order the docstring promises (List.Sort is unstable).
        scored = scored.OrderByDescending(static x => x.Score).ToList();

        var result = scored.Take(MaxResults).ToList();

        if (scope == LauncherScope.Commands && text.Length > 0)
        {
            result.Add(new LauncherItem(new LauncherCandidate(
                LauncherItemKind.App,
                "Run: " + text,
                Subtitle: "raw command or path",
                BaseScore: RunBonus,
                LaunchPath: text), RunBonus));
        }

        return result;
    }

    private static bool InScope(LauncherItemKind kind, LauncherScope scope) => scope switch
    {
        LauncherScope.All => true,
        LauncherScope.Windows => kind == LauncherItemKind.Window,
        LauncherScope.Places => kind is LauncherItemKind.Bookmark
            or LauncherItemKind.Workspace
            or LauncherItemKind.Anchor
            or LauncherItemKind.Scene
            or LauncherItemKind.SuspendedApp,
        LauncherScope.Commands => kind is LauncherItemKind.Command or LauncherItemKind.App,
        _ => false,
    };

    private static int KindBonus(LauncherItemKind kind) => kind switch
    {
        LauncherItemKind.Window => WindowBonus,
        LauncherItemKind.Command => CommandBonus,
        LauncherItemKind.SuspendedApp => SuspendedBonus,
        LauncherItemKind.Bookmark => PlaceBonus,
        LauncherItemKind.Workspace => PlaceBonus,
        LauncherItemKind.Scene => PlaceBonus,
        LauncherItemKind.Anchor => AnchorBonus,
        _ => 0,
    };

    /// <summary>
    /// Case-insensitive relevance of <paramref name="query"/> inside
    /// <paramref name="text"/>: exact display equality is handled by the
    /// caller; here a prefix hit outscores a substring hit, which outscores
    /// an ordered subsequence. Returns 0 when the subsequence does not fit.
    /// </summary>
    internal static int ScoreFuzzy(string? text, string query)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(query)) return 0;

        string t = text.ToLowerInvariant();
        string q = query.ToLowerInvariant();

        int contains = t.IndexOf(q, StringComparison.Ordinal);
        if (contains == 0) return PrefixScore;
        if (contains >= 0) return ContainsScore;

        // Ordered subsequence: score grows with adjacent matched runs so
        // "blndr" inside "Blender" beats "blndr" scattered across words.
        int lastMatched = -1;
        int runs = 0;
        foreach (char c in q)
        {
            int next = t.IndexOf(c, lastMatched + 1);
            if (next < 0) return 0;
            runs = next == lastMatched + 1 ? runs + 1 : 1;
            lastMatched = next;
        }

        return Math.Min(FuzzyCap, FuzzyFloor + 4 * (runs - 1));
    }
}