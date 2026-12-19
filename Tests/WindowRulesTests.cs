using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class WindowRulesTests : IDisposable
{
    private readonly List<string> _tempDirs = new();

    public void Dispose()
    {
        foreach (string dir in _tempDirs)
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }

    private string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cwc_rules_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    // ==================== WILDCARD MATCHING ====================

    [Fact]
    public void ProcessName_ExactMatch_IsCaseInsensitive()
    {
        var rule = new WindowRule { ProcessName = "Chrome" };
        Assert.True(WindowRuleMatcher.Matches(rule, "CHROME", null, null));
        Assert.True(WindowRuleMatcher.Matches(rule, "chrome", null, null));
        Assert.False(WindowRuleMatcher.Matches(rule, "firefox", null, null));
    }

    [Fact]
    public void ProcessName_WildcardStar_Matches()
    {
        var rule = new WindowRule { ProcessName = "not*" };
        Assert.True(WindowRuleMatcher.Matches(rule, "notepad", null, null));
        Assert.True(WindowRuleMatcher.Matches(rule, "Notepad++", null, null));
        Assert.False(WindowRuleMatcher.Matches(rule, "chrome", null, null));
    }

    [Fact]
    public void ProcessName_WildcardQuestion_MatchesSingleChar()
    {
        var rule = new WindowRule { ProcessName = "notepa?" };
        Assert.True(WindowRuleMatcher.Matches(rule, "notepad", null, null));
        Assert.False(WindowRuleMatcher.Matches(rule, "notepad2", null, null));
        Assert.False(WindowRuleMatcher.Matches(rule, "notepa", null, null));
    }

    [Fact]
    public void TitlePattern_Wildcard_MatchesAndIsCaseInsensitive()
    {
        var rule = new WindowRule { TitlePattern = "* - VISUAL STUDIO CODE" };
        Assert.True(WindowRuleMatcher.Matches(rule, null, null, "Main.cs - Visual Studio Code"));
        Assert.False(WindowRuleMatcher.Matches(rule, null, null, "Main.cs - Notepad"));
    }

    [Fact]
    public void ExePathContains_IsCaseInsensitiveSubstring()
    {
        var rule = new WindowRule { ExePathContains = @"C:\Program Files\Chrome" };
        Assert.True(WindowRuleMatcher.Matches(rule, null,
            @"c:\program files\chrome\application\chrome.exe", null));
        Assert.False(WindowRuleMatcher.Matches(rule, null, @"D:\tools\firefox.exe", null));
    }

    [Fact]
    public void MatchFields_AreLogicalAnd()
    {
        var rule = new WindowRule { ProcessName = "chrome", TitlePattern = "* - Google Chrome" };
        Assert.True(WindowRuleMatcher.Matches(rule, "chrome", null, "Inbox - Google Chrome"));
        Assert.False(WindowRuleMatcher.Matches(rule, "chrome", null, "Inbox - Notepad"));
        Assert.False(WindowRuleMatcher.Matches(rule, "firefox", null, "Inbox - Google Chrome"));
    }

    [Fact]
    public void Matches_NullMatchFields_MatchesAnything()
    {
        var rule = new WindowRule();
        Assert.True(WindowRuleMatcher.Matches(rule, null, null, null));
        Assert.True(WindowRuleMatcher.Matches(rule, "anything", "path", "title"));
    }

    [Fact]
    public void WildcardMatch_EmptyPattern_MatchesOnlyEmptyInput()
    {
        Assert.True(WindowRuleMatcher.WildcardMatch(string.Empty, string.Empty));
        Assert.False(WindowRuleMatcher.WildcardMatch(string.Empty, "x"));
        Assert.True(WindowRuleMatcher.WildcardMatch("*", string.Empty));
        Assert.False(WindowRuleMatcher.WildcardMatch("a*", "b"));
    }

    // ==================== REGEX TITLE PATTERN ====================

    [Fact]
    public void TitlePattern_RegexPrefix_Matches()
    {
        var rule = new WindowRule { TitlePattern = @"regex:^\d{3} - " };
        Assert.True(WindowRuleMatcher.Matches(rule, null, null, "123 - Some Title"));
        Assert.False(WindowRuleMatcher.Matches(rule, null, null, "abc - Some Title"));
    }

    [Fact]
    public void TitlePattern_RegexPrefix_IsCaseInsensitive()
    {
        var rule = new WindowRule { TitlePattern = "regex:hello" };
        Assert.True(WindowRuleMatcher.Matches(rule, null, null, "HELLO world"));
        Assert.True(WindowRuleMatcher.Matches(rule, null, null, "say hello"));
    }

    [Fact]
    public void TitlePattern_RegexTimeout_ReturnsFalseWithoutHanging()
    {
        var rule = new WindowRule { TitlePattern = "regex:(a+)+$" };
        string catastrophic = new string('a', 100) + "b";
        Assert.False(WindowRuleMatcher.Matches(rule, null, null, catastrophic));
    }

    [Fact]
    public void TitlePattern_InvalidRegex_ReturnsFalse()
    {
        var rule = new WindowRule { TitlePattern = "regex:[" };
        Assert.False(WindowRuleMatcher.Matches(rule, null, null, "anything"));
    }

    // ==================== MERGING ====================

    [Fact]
    public void ResolveEffective_NoMatchingRules_ReturnsNull()
    {
        var rules = new List<WindowRule> { new() { ProcessName = "chrome" } };
        Assert.Null(WindowRuleMatcher.ResolveEffective(rules, "firefox", null, null));
    }

    [Fact]
    public void ResolveEffective_LaterRulesOverrideEarlierNonNullableFields()
    {
        var rules = new List<WindowRule>
        {
            new()
            {
                ProcessName = "*",
                PassMouse = true,
                PassKeys = true,
                Widget = "fixed",
                Opacity = 0.5,
                BorderMode = "minimal",
            },
            new()
            {
                ProcessName = "*",
                PassMouse = false,          // overrides
                Widget = "movable",         // overrides
                // PassKeys / Opacity / BorderMode null -> inherit from earlier rule
            },
        };

        WindowRule? effective = WindowRuleMatcher.ResolveEffective(rules, "chrome", null, null);
        Assert.NotNull(effective);
        Assert.False(effective!.PassMouse!.Value);
        Assert.True(effective.PassKeys!.Value);        // inherited
        Assert.Equal("movable", effective.Widget);
        Assert.Equal(0.5, effective.Opacity!.Value);   // inherited
        Assert.Equal("minimal", effective.BorderMode);  // inherited
    }

    [Fact]
    public void ResolveEffective_CompanionFields_OverrideAndInheritLikeOtherFields()
    {
        var rules = new List<WindowRule>
        {
            new()
            {
                ProcessName = "*",
                CompanionProcess = "refapp",
                CompanionExe = @"C:\tools\ref.exe",
            },
            new()
            {
                ProcessName = "*",
                CompanionProcess = "notes",         // overrides
                // CompanionExe null -> inherit from the earlier rule
            },
        };

        WindowRule? effective = WindowRuleMatcher.ResolveEffective(rules, "chrome", null, null);
        Assert.NotNull(effective);
        Assert.Equal("notes", effective!.CompanionProcess);
        Assert.Equal(@"C:\tools\ref.exe", effective.CompanionExe);
    }

    [Fact]
    public void ResolveEffective_NonMatchingRules_DoNotContribute()
    {
        var rules = new List<WindowRule>
        {
            new() { ProcessName = "chrome", PassMouse = false, Widget = "fixed" },
            new() { ProcessName = "firefox", PassMouse = true, Widget = "movable" },
        };

        WindowRule? effective = WindowRuleMatcher.ResolveEffective(rules, "firefox", null, null);
        Assert.NotNull(effective);
        Assert.True(effective!.PassMouse!.Value);
        Assert.Equal("movable", effective.Widget);
    }

    [Fact]
    public void ResolveEffective_MergesCombosDeduplicated()
    {
        var rules = new List<WindowRule>
        {
            new() { ProcessName = "*", PassKeyCombos = new[] { "ctrl+b", "ctrl+i" } },
            new() { ProcessName = "*", PassKeyCombos = new[] { "CTRL+B", "ctrl+m" } },
            new() { ProcessName = "*", PassMouseCombos = new[] { "middle" } },
            new() { ProcessName = "*", PassMouseCombos = new[] { "MIDDLE", "right" } },
        };

        WindowRule? effective = WindowRuleMatcher.ResolveEffective(rules, "chrome", null, null);
        Assert.NotNull(effective);
        Assert.Equal(new[] { "ctrl+b", "ctrl+i", "ctrl+m" }, effective!.PassKeyCombos);
        Assert.Equal(new[] { "middle", "right" }, effective.PassMouseCombos);
    }

    [Fact]
    public void ResolveEffective_NullCombos_AreSkipped()
    {
        var rules = new List<WindowRule>
        {
            new() { ProcessName = "*", PassKeyCombos = null, PassMouseCombos = null },
        };

        WindowRule? effective = WindowRuleMatcher.ResolveEffective(rules, "chrome", null, null);
        Assert.NotNull(effective);
        Assert.Null(effective!.PassKeyCombos);
        Assert.Null(effective.PassMouseCombos);
    }

    // ==================== OPACITY CLAMPING ====================

    [Fact]
    public void Opacity_ClampsToUnitRange()
    {
        var rule = new WindowRule();
        rule.Opacity = 5.0;
        Assert.Equal(1.0, rule.Opacity!.Value);
        rule.Opacity = -3.0;
        Assert.Equal(0.1, rule.Opacity!.Value);
        rule.Opacity = 0.5;
        Assert.Equal(0.5, rule.Opacity!.Value);
        rule.Opacity = null;
        Assert.Null(rule.Opacity);
    }

    [Fact]
    public void Opacity_ClampsThroughResolveEffective()
    {
        var rules = new List<WindowRule> { new() { ProcessName = "*", Opacity = 99.0 } };
        WindowRule? effective = WindowRuleMatcher.ResolveEffective(rules, "chrome", null, null);
        Assert.Equal(1.0, effective!.Opacity!.Value);
    }

    // ==================== STORE ====================

    [Fact]
    public void Store_MissingFile_LoadsEmptyRules()
    {
        var store = new WindowRulesStore(NewTempDir());
        store.Load();
        Assert.Empty(store.Rules);
    }

    [Fact]
    public void Store_SaveThenLoad_RoundTrips()
    {
        string dir = NewTempDir();
        var store = new WindowRulesStore(dir);
        store.SetRules(new[]
        {
            new WindowRule
            {
                ProcessName = "chrome*",
                TitlePattern = "regex:^\\d",
                PassMouse = false,
                PassKeyCombos = new[] { "ctrl+b" },
                Opacity = 0.8,
                Widget = "movable",
            },
        });
        store.Save();

        var reloaded = new WindowRulesStore(dir);
        reloaded.Load();
        Assert.Single(reloaded.Rules);
        WindowRule rule = reloaded.Rules[0];
        Assert.Equal("chrome*", rule.ProcessName);
        Assert.Equal("regex:^\\d", rule.TitlePattern);
        Assert.False(rule.PassMouse!.Value);
        Assert.Equal(new[] { "ctrl+b" }, rule.PassKeyCombos);
        Assert.Equal(0.8, rule.Opacity!.Value);
        Assert.Equal("movable", rule.Widget);
    }

    [Fact]
    public void Store_MalformedJson_KeepsLastValidRules()
    {
        string dir = NewTempDir();
        string file = Path.Combine(dir, "window_rules.json");

        var store = new WindowRulesStore(dir);
        store.SetRules(new[] { new WindowRule { ProcessName = "chrome" } });
        store.Save();
        store.Load();
        Assert.Single(store.Rules);

        File.WriteAllText(file, "{ this is not json !!!");
        store.Load(); // must not crash, must keep last valid rules
        Assert.Single(store.Rules);
        Assert.Equal("chrome", store.Rules[0].ProcessName);
    }

    [Fact]
    public void Store_MalformedJsonFromStart_LoadsEmptyWithoutCrash()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_rules.json"), "not json at all");

        var store = new WindowRulesStore(dir);
        store.Load();
        Assert.Empty(store.Rules);
    }

    [Fact]
    public void Store_LoadedOpacity_IsClamped()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_rules.json"),
            """[ { "ProcessName": "chrome", "Opacity": 5.0 } ]""");

        var store = new WindowRulesStore(dir);
        store.Load();
        Assert.Single(store.Rules);
        Assert.Equal(1.0, store.Rules[0].Opacity!.Value);
    }

    [Fact]
    public void Store_EmptyArrayFile_LoadsEmptyRules()
    {
        string dir = NewTempDir();
        File.WriteAllText(Path.Combine(dir, "window_rules.json"), "[]");

        var store = new WindowRulesStore(dir);
        store.Load();
        Assert.Empty(store.Rules);
    }
}