using System.Collections.Generic;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class InputPassPolicyTests
{
    private static List<WindowRule> Rules(params WindowRule[] rules) => new(rules);

    // ==================== NO RULE = PASS (default behaviour unchanged) ====================

    [Fact]
    public void NullEffectiveRule_PassesMouseAndKeys()
    {
        Assert.True(InputPassPolicy.ShouldPassMouse(null, "left"));
        Assert.True(InputPassPolicy.ShouldPassKeys(null, "ctrl+b"));
    }

    [Fact]
    public void EmptyRuleList_Routing_Passes()
    {
        Assert.True(InputPassPolicy.ShouldPassMouse(
            new List<WindowRule>(), "chrome", null, "Inbox", "left"));
        Assert.True(InputPassPolicy.ShouldPassKeys(
            new List<WindowRule>(), "chrome", null, "Inbox", "ctrl+b"));
    }

    [Fact]
    public void NonMatchingRule_Routing_PassesByDefault()
    {
        var rules = Rules(new WindowRule { ProcessName = "photoshop", PassMouse = false, PassKeys = false });
        Assert.True(InputPassPolicy.ShouldPassMouse(rules, "blender", null, null, "left"));
        Assert.True(InputPassPolicy.ShouldPassKeys(rules, "blender", null, null, "ctrl+b"));
    }

    // ==================== MOUSE ====================

    [Fact]
    public void PassMouseTrue_PassesEveryMouseCombo()
    {
        var effective = new WindowRule { PassMouse = true };
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "left"));
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "middle"));
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "alt+right"));
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, null));
    }

    [Fact]
    public void PassMouseFalse_BlocksUnlistedCombos()
    {
        var effective = new WindowRule { PassMouse = false };
        Assert.False(InputPassPolicy.ShouldPassMouse(effective, "left"));
        Assert.False(InputPassPolicy.ShouldPassMouse(effective, "alt+left"));
        Assert.False(InputPassPolicy.ShouldPassMouse(effective, null));
    }

    [Fact]
    public void PassMouseFalse_ListedCombosStillPass_CaseInsensitiveAndTrimmed()
    {
        var effective = new WindowRule
        {
            PassMouse = false,
            PassMouseCombos = new[] { "alt+left", "middle" },
        };
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "ALT+LEFT"));
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "  alt+left  "));
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "MIDDLE"));
        Assert.False(InputPassPolicy.ShouldPassMouse(effective, "left"));
    }

    [Fact]
    public void PassMouseNull_UnlistedCombo_Passes()
    {
        var effective = new WindowRule { PassMouseCombos = new[] { "left" } };
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "left"));
        Assert.True(InputPassPolicy.ShouldPassMouse(effective, "right"));
    }

    // ==================== KEYS ====================

    [Fact]
    public void PassKeysTrue_PassesEveryKeyCombo()
    {
        var effective = new WindowRule { PassKeys = true };
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "ctrl+b"));
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "alt+f4"));
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, null));
    }

    [Fact]
    public void PassKeysFalse_BlocksUnlistedCombos()
    {
        var effective = new WindowRule { PassKeys = false };
        Assert.False(InputPassPolicy.ShouldPassKeys(effective, "ctrl+b"));
        Assert.False(InputPassPolicy.ShouldPassKeys(effective, null));
    }

    [Fact]
    public void PassKeysFalse_ListedCombosStillPass_CaseInsensitive()
    {
        var effective = new WindowRule
        {
            PassKeys = false,
            PassKeyCombos = new[] { "ctrl+b", "alt+left" },
        };
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "CTRL+B"));
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "alt+left"));
        Assert.False(InputPassPolicy.ShouldPassKeys(effective, "ctrl+i"));
    }

    [Fact]
    public void PassKeysNull_UnlistedCombo_Passes()
    {
        var effective = new WindowRule { PassKeyCombos = new[] { "ctrl+b" } };
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "ctrl+b"));
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "ctrl+i"));
    }

    [Fact]
    public void MouseAndKeyPolicies_AreIndependent()
    {
        var effective = new WindowRule { PassMouse = false, PassKeys = true };
        Assert.False(InputPassPolicy.ShouldPassMouse(effective, "left"));
        Assert.True(InputPassPolicy.ShouldPassKeys(effective, "ctrl+b"));
    }

    // ==================== PHOTOSHOP / BLENDER ROUTING ====================

    [Theory]
    [InlineData("alt+left")]
    [InlineData("alt+middle")]
    [InlineData("alt+right")]
    public void Photoshop_AltMouseCombos_PassThrough(string combo)
    {
        var rules = Rules(new WindowRule
        {
            ProcessName = "Photoshop*",
            PassMouse = false,
            PassMouseCombos = new[] { "alt+left", "alt+middle", "alt+right" },
        });

        Assert.True(InputPassPolicy.ShouldPassMouse(
            rules, "photoshop", @"C:\Program Files\Adobe\Adobe Photoshop 2026\Photoshop.exe",
            "Untitled-1 - Photoshop", combo));
    }

    [Theory]
    [InlineData("alt+left")]
    [InlineData("alt+middle")]
    [InlineData("alt+right")]
    public void Blender_AltMouseCombos_PassThrough(string combo)
    {
        var rules = Rules(new WindowRule
        {
            ProcessName = "blender",
            PassMouse = false,
            PassMouseCombos = new[] { "alt+left", "alt+middle", "alt+right" },
        });

        Assert.True(InputPassPolicy.ShouldPassMouse(
            rules, "Blender", @"C:\Program Files\Blender Foundation\Blender\blender.exe",
            "Startup - Blender", combo));
    }

    [Fact]
    public void Photoshop_PlainMouseCombos_AreBlocked()
    {
        var rules = Rules(new WindowRule
        {
            ProcessName = "Photoshop*",
            PassMouse = false,
            PassMouseCombos = new[] { "alt+left", "alt+middle", "alt+right" },
        });

        Assert.False(InputPassPolicy.ShouldPassMouse(rules, "Photoshop", null, null, "left"));
        Assert.False(InputPassPolicy.ShouldPassMouse(rules, "Photoshop", null, null, "middle"));
        Assert.False(InputPassPolicy.ShouldPassMouse(rules, "Photoshop", null, null, "right"));
    }

    [Fact]
    public void Routing_WildcardProcessName_Matches()
    {
        var rules = Rules(new WindowRule { ProcessName = "photoshop*", PassMouse = false });
        Assert.False(InputPassPolicy.ShouldPassMouse(rules, "Photoshop", null, null, "left"));
        Assert.False(InputPassPolicy.ShouldPassMouse(rules, "PhotoshopBeta", null, null, "left"));
        Assert.True(InputPassPolicy.ShouldPassMouse(rules, "chrome", null, null, "left"));
    }

    [Fact]
    public void Routing_TitlePattern_CanTargetWindow()
    {
        var rules = Rules(new WindowRule { TitlePattern = "* - VISUAL STUDIO CODE", PassKeys = false });
        Assert.False(InputPassPolicy.ShouldPassKeys(rules, "code", null, "Program.cs - Visual Studio Code", "ctrl+b"));
        Assert.True(InputPassPolicy.ShouldPassKeys(rules, "code", null, "main.py - Notepad", "ctrl+b"));
    }

    [Fact]
    public void Routing_MultipleMatchingRules_LaterOverrideWins()
    {
        var rules = Rules(
            new WindowRule { ProcessName = "*", PassMouse = false },
            new WindowRule { ProcessName = "blender", PassMouse = true });

        Assert.True(InputPassPolicy.ShouldPassMouse(rules, "blender", null, null, "left"));
        Assert.False(InputPassPolicy.ShouldPassMouse(rules, "chrome", null, null, "left"));
    }

    [Fact]
    public void Routing_KeyCombos_MergeAcrossRules()
    {
        var rules = Rules(
            new WindowRule { ProcessName = "*", PassKeys = false, PassKeyCombos = new[] { "ctrl+b" } },
            new WindowRule { ProcessName = "blender", PassKeyCombos = new[] { "ctrl+x" } });

        Assert.True(InputPassPolicy.ShouldPassKeys(rules, "blender", null, null, "ctrl+b"));
        Assert.True(InputPassPolicy.ShouldPassKeys(rules, "blender", null, null, "ctrl+x"));
        Assert.False(InputPassPolicy.ShouldPassKeys(rules, "blender", null, null, "ctrl+i"));
        Assert.False(InputPassPolicy.ShouldPassKeys(rules, "chrome", null, null, "ctrl+x"));
    }

    [Fact]
    public void Routing_ExePathContains_TargetsRule()
    {
        var rules = Rules(new WindowRule { ExePathContains = @"C:\Program Files\Blender", PassMouse = false });
        Assert.False(InputPassPolicy.ShouldPassMouse(
            rules, "blender", @"c:\program files\blender foundation\blender\blender.exe", null, "left"));
        Assert.True(InputPassPolicy.ShouldPassMouse(
            rules, "blender", @"D:\games\blender\blender.exe", null, "left"));
    }
}