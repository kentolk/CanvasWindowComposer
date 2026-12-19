using Xunit;

namespace CanvasDesktop.Tests;

public class BorderModeHelperTests
{
    private const int Caption = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_CAPTION;
    private const int ThickFrame = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_THICKFRAME;
    private const int SysMenu = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_SYSMENU;
    private const int Visible = (int)Windows.Win32.UI.WindowsAndMessaging.WINDOW_STYLE.WS_VISIBLE;

    [Fact]
    public void StripCaption_RemovesCaptionAndKeepsTheRest()
    {
        int style = Caption | ThickFrame | SysMenu | Visible;

        int stripped = BorderModeHelper.StripCaption(style);

        Assert.Equal(ThickFrame | SysMenu | Visible, stripped);
    }

    [Fact]
    public void StripCaption_WithoutThickFrame_SimplyLosesCaption()
    {
        int style = Caption | SysMenu | Visible;

        Assert.Equal(SysMenu | Visible, BorderModeHelper.StripCaption(style));
    }

    [Fact]
    public void StripCaption_WithoutCaption_IsUnchanged()
    {
        int style = ThickFrame | SysMenu | Visible;

        Assert.Equal(style, BorderModeHelper.StripCaption(style));
    }

    [Fact]
    public void StripCaption_IsIdempotent()
    {
        int style = Caption | ThickFrame | Visible;

        int once = BorderModeHelper.StripCaption(style);
        Assert.Equal(once, BorderModeHelper.StripCaption(once));
    }

    [Fact]
    public void HasCaption_DetectsTheBit()
    {
        Assert.True(BorderModeHelper.HasCaption(Caption | Visible));
        Assert.True(BorderModeHelper.HasCaption(Caption | ThickFrame));
        Assert.False(BorderModeHelper.HasCaption(ThickFrame | Visible));
        Assert.False(BorderModeHelper.HasCaption(0));
    }

    [Theory]
    [InlineData("minimal", true)]
    [InlineData("MINIMAL", true)]
    [InlineData("Minimal", true)]
    [InlineData("default", false)]
    [InlineData("garbage", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsMinimalRequest_OnlyExactMinimal(string? borderMode, bool expected)
    {
        Assert.Equal(expected, BorderModeHelper.IsMinimalRequest(borderMode));
    }

    [Fact]
    public void Constants_MirrorWin32()
    {
        // WS_CAPTION = WS_BORDER | WS_DLGFRAME = 0x00C00000; WS_THICKFRAME = 0x00040000.
        Assert.Equal(0x00C00000, BorderModeHelper.WsCaption);
        Assert.Equal(0x00040000, BorderModeHelper.WsThickFrame);
        Assert.Equal((int)Caption, BorderModeHelper.WsCaption);
        Assert.Equal((int)ThickFrame, BorderModeHelper.WsThickFrame);
    }
}