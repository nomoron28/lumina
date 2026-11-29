using System.Windows.Controls;

namespace Lumina.Tests;

public class WheelRowTests
{
    // issue #42: the page's wheel handler has to leave a sideways row alone, or the row never scrolls while the page can
    [Fact]
    public void ARowThatOwnsTheWheelIsLeftAloneByThePageAboveIt()
    {
        Exception? failure = null;
        var t = new Thread(() => { try { Check(); } catch (Exception e) { failure = e; } });   // WPF controls need an STA thread
        t.SetApartmentState(ApartmentState.STA);
        t.Start(); t.Join();
        if (failure != null) throw new Exception("wheel row check failed", failure);
    }

    static void Check()
    {
        var row = new Border { Child = new Border() };
        SmoothScroll.SetOwnsWheel(row, true);
        var plain = new Border { Child = new Border() };
        var page = new ScrollViewer { Content = new StackPanel { Children = { row, plain } } };
        page.ApplyTemplate();

        Assert.True(SmoothScroll.InOwnRow(page, row.Child));
        Assert.False(SmoothScroll.InOwnRow(page, plain.Child));
    }
}
