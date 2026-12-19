using System;
using System.Collections.Generic;
using Xunit;
using CanvasDesktop;

namespace CanvasDesktop.Tests;

public class AppConfigTests
{
    private static Dictionary<string, string> Parse(params string[] lines)
    {
        return AppConfig.ParseIniLines(lines);
    }

    [Fact]
    public void ParseIniLines_ReadsKeyValuePairs()
    {
        var v = Parse("DisableSearch=true", "DisableAltPan=false");
        Assert.Equal("true", v["DisableSearch"]);
        Assert.Equal("false", v["DisableAltPan"]);
    }

    [Fact]
    public void ParseIniLines_SkipsCommentsBlanksAndSectionHeaders()
    {
        var v = Parse(
            "[CanvasWindowComposer]",
            "",
            "   ",
            "; DisableSearch=true",
            "# DisableAltPan=true",
            "DisableGreedyDraw=true");

        Assert.Single(v);
        Assert.True(v.ContainsKey("DisableGreedyDraw"));
    }

    [Fact]
    public void ParseIniLines_TrimsSurroundingWhitespace()
    {
        var v = Parse("   DisableSearch   =   true   ");
        Assert.Equal("true", v["DisableSearch"]);
    }

    [Fact]
    public void ParseIniLines_KeysAreCaseInsensitive()
    {
        var v = Parse("disablesearch=true");
        Assert.Equal("true", v["DisableSearch"]);
    }

    [Fact]
    public void ParseIniLines_IgnoresMalformedLines()
    {
        var v = Parse("no equals sign here", "=novalue", "Good=1");
        Assert.Single(v);
        Assert.Equal("1", v["Good"]);
    }

    [Fact]
    public void ParseIniLines_LastDuplicateWins()
    {
        var v = Parse("DisableSearch=false", "DisableSearch=true");
        Assert.Equal("true", v["DisableSearch"]);
    }

    [Fact]
    public void ParseIniLines_KeepsValueContainingEquals()
    {
        var v = Parse("Key=a=b");
        Assert.Equal("a=b", v["Key"]);
    }

    [Fact]
    public void GetBool_MissingKey_ReturnsDefault()
    {
        var v = Parse("Other=true");
        Assert.True(AppConfig.GetBool(v, "Missing", defaultValue: true));
        Assert.False(AppConfig.GetBool(v, "Missing", defaultValue: false));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    [InlineData("yes", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    public void GetBool_OnlyLiteralTrueIsTrue(string raw, bool expected)
    {
        var v = Parse($"Flag={raw}");
        // A commented-out or absent flag falls back to the default; a present
        // one is true only when it literally says "true". Anything else being
        // treated as false is the documented behaviour, not an accident.
        Assert.Equal(expected, AppConfig.GetBool(v, "Flag", defaultValue: false));
    }

    [Fact]
    public void ApplyValues_UsesDocumentedDefaultsForAbsentKeys()
    {
        var config = new AppConfig();
        config.ApplyValues(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

        Assert.False(config.DisableSearch);
        Assert.False(config.DisableAltPan);
        Assert.True(config.DisableGreedyDraw);
        Assert.True(config.ShowScreenFixedWindowsDuringPan);
        Assert.False(config.DisableMouseCurve);
        Assert.False(config.DisableZoomHotkey);
        Assert.False(config.DisableFitHotkey);
        Assert.False(config.DisableFillFreeSpace);
        Assert.False(config.EnableMruSwitcher);
        Assert.False(config.FollowFocusedWindows);
        Assert.False(config.EnableCursorPan);
        Assert.True(config.EnableFuzzyLauncher);
        Assert.False(config.EnableHoldAndDive);
        // On by default since the step-16 rework (peek rides the space-move
        // binding and needs no saved bookmark).
        Assert.True(config.EnableHoldToPeek);
        Assert.Equal(PeekController.DefaultHoldDelayMs, config.PeekHoldDelayMs);
        Assert.True(config.EnableIpc);
        Assert.Equal("off", config.RestoreWindowsMode);
        Assert.False(config.SuspendOnClose);
        Assert.False(config.EnableInfiniteWallpaper);
        Assert.Equal("dot_grid", config.WallpaperMode);
        Assert.Equal("", config.WallpaperImagePath);
        Assert.False(config.WallpaperMirrorTile);
        Assert.Equal("", config.WallpaperShaderPath);
        Assert.Equal(0.5, config.ZoomClickThreshold);
        Assert.Equal(1.0, config.UnfocusedOpacity);
        Assert.False(config.FocusFollowsMouse);
        Assert.False(config.EnableEcoQos);
        Assert.Equal(15, config.EcoQosDelaySec);
        Assert.False(config.EcoQosLowerPriority);
        Assert.Equal("", config.EcoQosExcludeProcesses);
        Assert.True(config.EnableAudioHighlight);
        Assert.Equal(250, config.AudioPollIntervalMs);
        Assert.Equal(0.02, config.AudioPeakThreshold);
        Assert.Equal(2, config.MinimapHoldSeconds);
        Assert.Equal(0, config.AutoSuspendIdleMinutes);
        Assert.False(config.EnableFocusPulse);
        Assert.Equal(500, config.FocusPulseDurationMs);
        Assert.Equal(0.25, config.FocusPulseMaxAlpha);
        Assert.Equal("#8AB4F8", config.FocusPulseColor);
        Assert.False(config.EnableAntiOverlap);
        Assert.Equal(5, config.AntiOverlapGapPx);
        Assert.False(config.EnableTabStacks);
        Assert.True(config.EnableWindowShade);
        Assert.Equal(34, config.ShadeStripHeightPx);
    }

    [Fact]
    public void ApplyValues_OverridesEveryFlag()
    {
        var config = new AppConfig();
        config.ApplyValues(Parse(
            "DisableSearch=true",
            "DisableAltPan=true",
            "DisableGreedyDraw=false",
            "ShowScreenFixedWindowsDuringPan=false",
            "DisableMouseCurve=true",
            "DisableZoomHotkey=true",
            "DisableFitHotkey=true",
            "DisableFillFreeSpace=true",
            "FollowFocusedWindows=true",
            "EnableMruSwitcher=true",
            "EnableCursorPan=true",
            "EnableFuzzyLauncher=false",
            "EnableHoldAndDive=true",
            "EnableHoldToPeek=true",
            "PeekHoldDelayMs=400",
            "EnableIpc=false",
            "RestoreWindowsMode=relaunch",
            "SuspendOnClose=true",
            "EnableInfiniteWallpaper=true",
            "WallpaperMode=tile",
            "WallpaperImagePath=wallpapers\\bg.png",
            "WallpaperMirrorTile=true",
            "WallpaperShaderPath=shaders\\custom.hlsl",
            "ZoomClickThreshold=0.25",
            "UnfocusedOpacity=0.85",
            "FocusFollowsMouse=true",
            "EnableEcoQos=true",
            "EcoQosDelaySec=45",
            "EcoQosLowerPriority=true",
            "EcoQosExcludeProcesses=spotify, chrome",
            "EnableAudioHighlight=true",
            "AudioPollIntervalMs=500",
            "AudioPeakThreshold=0.1",
            "AutoSuspendIdleMinutes=20",
            "EnableFocusPulse=true",
            "FocusPulseDurationMs=800",
            "FocusPulseMaxAlpha=0.4",
            "FocusPulseColor=#FF0000",
            "EnableAntiOverlap=true",
            "AntiOverlapGapPx=12",
            "EnableTabStacks=true",
            "EnableWindowShade=true",
            "ShadeStripHeightPx=48"));

        Assert.True(config.DisableSearch);
        Assert.True(config.DisableAltPan);
        Assert.False(config.DisableGreedyDraw);
        Assert.False(config.ShowScreenFixedWindowsDuringPan);
        Assert.True(config.DisableMouseCurve);
        Assert.True(config.DisableZoomHotkey);
        Assert.True(config.DisableFitHotkey);
        Assert.True(config.DisableFillFreeSpace);
        Assert.True(config.FollowFocusedWindows);
        Assert.True(config.EnableMruSwitcher);
        Assert.True(config.EnableCursorPan);
        Assert.False(config.EnableFuzzyLauncher);
        Assert.True(config.EnableHoldAndDive);
        Assert.True(config.EnableHoldToPeek);
        Assert.Equal(400, config.PeekHoldDelayMs);
        Assert.False(config.EnableIpc);
        Assert.Equal("relaunch", config.RestoreWindowsMode);
        Assert.True(config.SuspendOnClose);
        Assert.True(config.EnableInfiniteWallpaper);
        Assert.Equal("tile", config.WallpaperMode);
        Assert.Equal(@"wallpapers\bg.png", config.WallpaperImagePath);
        Assert.True(config.WallpaperMirrorTile);
        Assert.Equal(@"shaders\custom.hlsl", config.WallpaperShaderPath);
        Assert.Equal(0.25, config.ZoomClickThreshold);
        Assert.Equal(0.85, config.UnfocusedOpacity);
        Assert.True(config.FocusFollowsMouse);
        Assert.True(config.EnableEcoQos);
        Assert.Equal(45, config.EcoQosDelaySec);
        Assert.True(config.EcoQosLowerPriority);
        Assert.Equal("spotify, chrome", config.EcoQosExcludeProcesses);
        Assert.True(config.EnableAudioHighlight);
        Assert.Equal(500, config.AudioPollIntervalMs);
        Assert.Equal(0.1, config.AudioPeakThreshold);
        Assert.Equal(20, config.AutoSuspendIdleMinutes);
        Assert.True(config.EnableFocusPulse);
        Assert.Equal(800, config.FocusPulseDurationMs);
        Assert.Equal(0.4, config.FocusPulseMaxAlpha);
        Assert.Equal("#FF0000", config.FocusPulseColor);
        Assert.True(config.EnableAntiOverlap);
        Assert.Equal(12, config.AntiOverlapGapPx);
        Assert.True(config.EnableTabStacks);
        Assert.True(config.EnableWindowShade);
        Assert.Equal(48, config.ShadeStripHeightPx);
    }

    [Fact]
    public void ApplyValues_ShadeStripHeightPx_ClampsToDocumentedRange()
    {
        var high = new AppConfig();
        high.ApplyValues(Parse("ShadeStripHeightPx=99999"));
        Assert.Equal(200, high.ShadeStripHeightPx);

        var negative = new AppConfig();
        negative.ApplyValues(Parse("ShadeStripHeightPx=-5"));
        Assert.Equal(0, negative.ShadeStripHeightPx);
    }

    [Fact]
    public void ApplyValues_AntiOverlapGapPx_ClampsToDocumentedRange()
    {
        var high = new AppConfig();
        high.ApplyValues(Parse("AntiOverlapGapPx=99999"));
        Assert.Equal(50, high.AntiOverlapGapPx);

        var negative = new AppConfig();
        negative.ApplyValues(Parse("AntiOverlapGapPx=-5"));
        Assert.Equal(0, negative.AntiOverlapGapPx);
    }

    [Fact]
    public void ApplyValues_FocusPulse_ClampsToDocumentedRanges()
    {
        var low = new AppConfig();
        low.ApplyValues(Parse("FocusPulseDurationMs=10", "FocusPulseMaxAlpha=0.001"));
        Assert.Equal(200, low.FocusPulseDurationMs);
        Assert.Equal(0.05, low.FocusPulseMaxAlpha);

        var high = new AppConfig();
        high.ApplyValues(Parse("FocusPulseDurationMs=99999", "FocusPulseMaxAlpha=4"));
        Assert.Equal(5000, high.FocusPulseDurationMs);
        Assert.Equal(1.0, high.FocusPulseMaxAlpha);
    }

    [Fact]
    public void ApplyValues_AutoSuspendIdleMinutes_ClampsToDocumentedRange()
    {
        var high = new AppConfig();
        high.ApplyValues(Parse("AutoSuspendIdleMinutes=99999"));
        Assert.Equal(10080, high.AutoSuspendIdleMinutes);

        var negative = new AppConfig();
        negative.ApplyValues(Parse("AutoSuspendIdleMinutes=-5"));
        Assert.Equal(0, negative.AutoSuspendIdleMinutes);
    }

    [Fact]
    public void ApplyValues_AudioPollIntervalMs_ClampsToDocumentedRange()
    {
        var low = new AppConfig();
        low.ApplyValues(Parse("AudioPollIntervalMs=1"));
        Assert.Equal(50, low.AudioPollIntervalMs);

        var high = new AppConfig();
        high.ApplyValues(Parse("AudioPollIntervalMs=99999"));
        Assert.Equal(2000, high.AudioPollIntervalMs);
    }

    [Fact]
    public void ApplyValues_AudioPeakThreshold_ClampsToUnitRange()
    {
        var low = new AppConfig();
        low.ApplyValues(Parse("AudioPeakThreshold=-1"));
        Assert.Equal(0.0, low.AudioPeakThreshold);

        var high = new AppConfig();
        high.ApplyValues(Parse("AudioPeakThreshold=2"));
        Assert.Equal(1.0, high.AudioPeakThreshold);
    }

    [Fact]
    public void ApplyValues_EcoQosDelaySec_ClampsToDocumentedRange()
    {
        var low = new AppConfig();
        low.ApplyValues(Parse("EcoQosDelaySec=0"));
        Assert.Equal(1, low.EcoQosDelaySec);

        var high = new AppConfig();
        high.ApplyValues(Parse("EcoQosDelaySec=99999"));
        Assert.Equal(3600, high.EcoQosDelaySec);
    }

    [Fact]
    public void ApplyValues_MinimapHoldSeconds_ClampsToDocumentedRange()
    {
        var low = new AppConfig();
        low.ApplyValues(Parse("MinimapHoldSeconds=-5"));
        Assert.Equal(0, low.MinimapHoldSeconds);

        var high = new AppConfig();
        high.ApplyValues(Parse("MinimapHoldSeconds=999"));
        Assert.Equal(60, high.MinimapHoldSeconds);
    }

    // ==================== GRID COLUMNS (non-boolean setting) ====================

    [Fact]
    public void GetInt_ReadsAValue()
    {
        Assert.Equal(5, AppConfig.GetInt(Parse("GridColumns=5"), "GridColumns", 3, 1, 32));
    }

    [Fact]
    public void GetInt_MissingKey_ReturnsDefault()
    {
        Assert.Equal(3, AppConfig.GetInt(Parse("Other=9"), "GridColumns", 3, 1, 32));
    }

    [Theory]
    [InlineData("three")]
    [InlineData("")]
    [InlineData("3.5")]
    [InlineData("0x10")]
    [InlineData("999999999999999999999")]
    public void GetInt_Unparseable_FallsBackToDefaultRatherThanThrowing(string raw)
    {
        // A typo in config.ini must not take the app down on a live reload.
        Assert.Equal(3, AppConfig.GetInt(Parse($"GridColumns={raw}"), "GridColumns", 3, 1, 32));
    }

    [Fact]
    public void GetInt_ClampsOutOfRangeValues()
    {
        Assert.Equal(1, AppConfig.GetInt(Parse("GridColumns=0"), "GridColumns", 3, 1, 32));
        Assert.Equal(1, AppConfig.GetInt(Parse("GridColumns=-7"), "GridColumns", 3, 1, 32));
        Assert.Equal(32, AppConfig.GetInt(Parse("GridColumns=3000"), "GridColumns", 3, 1, 32));
    }

    [Fact]
    public void GetInt_ToleratesSurroundingWhitespace()
    {
        Assert.Equal(4, AppConfig.GetInt(Parse("GridColumns =  4  "), "GridColumns", 3, 1, 32));
    }

    [Fact]
    public void ApplyValues_GridColumnsDefaultsToThree()
    {
        var config = new AppConfig();
        config.ApplyValues(Parse("DisableSearch=true"));
        Assert.Equal(3, config.GridColumns);
    }

    [Fact]
    public void ApplyValues_GridColumnsIsClampedToTheArrangerBounds()
    {
        var config = new AppConfig();

        config.ApplyValues(Parse("GridColumns=6"));
        Assert.Equal(6, config.GridColumns);

        config.ApplyValues(Parse("GridColumns=99999"));
        Assert.Equal(GridArranger.MaxColumns, config.GridColumns);

        config.ApplyValues(Parse("GridColumns=0"));
        Assert.Equal(GridArranger.MinColumns, config.GridColumns);
    }

    // ==================== WINDOW PLACEMENT (string setting) ====================

    [Fact]
    public void ApplyValues_WindowPlacementDefaultsToDefault()
    {
        var config = new AppConfig();
        config.ApplyValues(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("default", config.WindowPlacement);
    }

    [Theory]
    [InlineData("auto", "auto")]
    [InlineData("AUTO", "auto")]
    [InlineData("Auto", "auto")]
    [InlineData("default", "default")]
    [InlineData("garbage", "default")]
    [InlineData("", "default")]
    public void ApplyValues_WindowPlacement_OnlyAutoIsAuto(string raw, string expected)
    {
        var config = new AppConfig();
        config.ApplyValues(Parse($"WindowPlacement={raw}"));
        Assert.Equal(expected, config.WindowPlacement);
    }

    // ==================== RESTORE WINDOWS MODE (string setting) ====================

    [Theory]
    [InlineData("placeholders", "placeholders")]
    [InlineData("PLACEHOLDERS", "placeholders")]
    [InlineData("relaunch", "relaunch")]
    [InlineData("Relaunch", "relaunch")]
    [InlineData("off", "off")]
    [InlineData("garbage", "off")]
    [InlineData("", "off")]
    public void ApplyValues_RestoreWindowsMode_OnlyRecognizedValuesApply(string raw, string expected)
    {
        var config = new AppConfig();
        config.ApplyValues(Parse($"RestoreWindowsMode={raw}"));
        Assert.Equal(expected, config.RestoreWindowsMode);
    }

    [Theory]
    [InlineData("tile", "tile")]
    [InlineData("TILE", "tile")]
    [InlineData("Shader", "shader")]
    [InlineData("SHADER", "shader")]
    [InlineData("dot_grid", "dot_grid")]
    [InlineData("Dot_Grid", "dot_grid")]
    [InlineData("garbage", "dot_grid")]
    [InlineData("", "dot_grid")]
    public void ApplyValues_WallpaperMode_OnlyRecognizedValuesApply(string raw, string expected)
    {
        var config = new AppConfig();
        config.ApplyValues(Parse($"WallpaperMode={raw}"));
        Assert.Equal(expected, config.WallpaperMode);
    }

    [Fact]
    public void ApplyValues_WallpaperPaths_AreTrimmedAndDefaultToEmpty()
    {
        var config = new AppConfig();
        config.ApplyValues(Parse("WallpaperImagePath=  C:\\bg.png  ", "WallpaperShaderPath=  "));

        Assert.Equal(@"C:\bg.png", config.WallpaperImagePath);
        Assert.Equal("", config.WallpaperShaderPath);
    }

    [Theory]
    [InlineData("0.25", 0.25)]
    [InlineData("  0.75  ", 0.75)]
    [InlineData("garbage", 0.5)]
    [InlineData("", 0.5)]
    public void ApplyValues_ZoomClickThreshold_ParsesOrFallsBack(string raw, double expected)
    {
        var config = new AppConfig();
        config.ApplyValues(Parse($"ZoomClickThreshold={raw}"));
        Assert.Equal(expected, config.ZoomClickThreshold);
    }

    [Theory]
    [InlineData("0.85", 0.85)]
    [InlineData("0.05", 0.1)]   // below the rule range floor
    [InlineData("1.5", 1.0)]    // above 1.0 = off
    [InlineData("0", 0.1)]
    [InlineData("garbage", 1.0)]
    [InlineData("", 1.0)]
    public void ApplyValues_UnfocusedOpacity_ClampsToRuleRange(string raw, double expected)
    {
        var config = new AppConfig();
        config.ApplyValues(Parse($"UnfocusedOpacity={raw}"));
        Assert.Equal(expected, config.UnfocusedOpacity);
    }

    [Fact]
    public void GetDouble_ReadsAValueAndFallsBackOnGarbage()
    {
        Assert.Equal(0.2, AppConfig.GetDouble(Parse("k=0.2"), "k", 0.5));
        Assert.Equal(0.5, AppConfig.GetDouble(Parse("k=oops"), "k", 0.5));
        Assert.Equal(0.5, AppConfig.GetDouble(Parse("other=1"), "k", 0.5));
    }
}
