using CanvasDesktop;
using Windows.Win32.UI.WindowsAndMessaging;

namespace CanvasDesktop.Tests;

public class RawMouseInputTests
{
    [Fact]
    public void HasQueuedRawInput_UsesCurrentQueueStatusWord()
    {
        uint mask = (uint)QUEUE_STATUS_FLAGS.QS_RAWINPUT;

        Assert.False(RawMouseInput.HasQueuedRawInput(0));
        Assert.True(RawMouseInput.HasQueuedRawInput(mask << 16));
        Assert.False(RawMouseInput.HasQueuedRawInput(mask));
    }
}
