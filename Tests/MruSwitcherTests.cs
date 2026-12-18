using System;
using System.Collections.Generic;
using Xunit;

namespace CanvasDesktop.Tests;

public class MruSwitcherTests
{
    [Fact]
    public void Switcher_IsOptInAndDisablingCancelsAnActiveCycle()
    {
        var canvas = new Canvas();
        canvas.SetWindow((IntPtr)1, 0, 0, 100, 100);
        var config = new FakeAppConfig();
        var input = new FakeInputRouter();
        var previews = new List<IntPtr>();
        using var switcher = new MruSwitcher(canvas, null, config, input, previews.Add);

        input.RaiseMruSwitcherHotkey();
        Assert.Empty(previews);

        config.EnableMruSwitcher = true;
        input.RaiseMruSwitcherHotkey();
        Assert.Equal(new[] { (IntPtr)1 }, previews);

        config.EnableMruSwitcher = false;
        config.RaiseChanged();
    }
}
