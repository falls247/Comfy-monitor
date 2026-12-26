using System.Drawing;
using ComfyMonitor;

public class MemoTabBarTests
{
    [Fact]
    public void FittingTabsHaveNoArrowsAndCompactAddButton()
    {
        var layout = MemoTabBarLayout.Create(new Size(240, 23), [60, 70], 100);
        Assert.False(layout.Overflow);
        Assert.Equal(0, layout.Left.Width);
        Assert.Equal(0, layout.Right.Width);
        Assert.Equal(new Size(23, 23), layout.Add.Size);
        Assert.Equal(0, layout.Offset);
        Assert.Equal(1, layout.HitTab(new Point(65, 10)));
    }

    [Theory]
    [InlineData(23)]
    [InlineData(46)]
    public void OverflowClampsScrollAndDoesNotHitClippedTabsOrButtons(int height)
    {
        var layout = MemoTabBarLayout.Create(new Size(height * 6, height), [height * 4, height * 4, height * 4], int.MaxValue);
        Assert.True(layout.Overflow);
        Assert.Equal(height, layout.Add.Width);
        Assert.Equal(layout.Widths.Sum() - layout.View.Width, layout.Offset);
        Assert.Equal(-1, layout.HitTab(new Point(layout.Left.Left, height / 2)));
        Assert.Equal(-1, layout.HitTab(new Point(layout.Add.Left, height / 2)));
        Assert.Equal(2, layout.HitTab(new Point(layout.View.Right - 1, height / 2)));
    }
}
