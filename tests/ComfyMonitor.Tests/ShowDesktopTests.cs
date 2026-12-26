using ComfyMonitor;

public class ShowDesktopTests
{
    [Fact]
    public void Shortcut_RequiresWinD_AndIgnoresRepeatsAndOtherModifiers()
    {
        var keys = new DesktopShortcutKeys();
        Assert.False(keys.Update(0x44, true, false, false));
        Assert.False(keys.Update(0x44, false, false, false));
        Assert.False(keys.Update(0x44, true, true, true));
        Assert.False(keys.Update(0x44, false, true, false));
        Assert.True(keys.Update(0x44, true, true, false));
        Assert.False(keys.Update(0x44, true, true, false));
        Assert.False(keys.Update(0x44, false, true, false));
        Assert.False(keys.Update(0x41, true, true, false));
        Assert.True(keys.Update(0x44, true, true, false));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void DesktopToggle_RestoresOnlyPreviouslyVisibleWindows(bool overlay, bool memo)
    {
        var state = new DesktopVisibility();
        Assert.Equal((false, false), state.Toggle(overlay, memo));
        Assert.True(state.Suspended);
        Assert.Equal((overlay, memo), state.Toggle(false, false));
        Assert.False(state.Suspended);
    }

    [Fact]
    public void ManualRestore_ClearsPendingAutomaticRestore()
    {
        var state = new DesktopVisibility();
        state.Toggle(true, true);
        Assert.Equal((true, true), state.Restore());
        Assert.False(state.Suspended);
        Assert.Equal((false, false), state.Toggle(true, false));
        Assert.Equal((true, false), state.Toggle(false, false));
    }
}
