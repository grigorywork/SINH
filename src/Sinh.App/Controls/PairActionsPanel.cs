using System.Windows;
using System.Windows.Controls;

namespace Sinh.App;

/// <summary>Keep Remove and More together when four actions no longer fit.</summary>
internal sealed class PairActionsPanel : Panel
{
    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (UIElement item in InternalChildren)
            item.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        return LayoutRows(availableSize.Width, false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        LayoutRows(finalSize.Width, true);
        return finalSize;
    }

    private Size LayoutRows(double width, bool arrange)
    {
        double total = 0, height = 0, pair = 0, widestPair = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var desired = InternalChildren[i].DesiredSize;
            total += desired.Width;
            pair += desired.Width;
            height = Math.Max(height, desired.Height);
            widestPair = Math.Max(widestPair, pair);
            if (i % 2 == 1) pair = 0;
        }
        var columns = total <= width ? 4 : widestPair <= width ? 2 : 1;
        double x = 0, used = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (i % columns == 0) x = 0;
            var item = InternalChildren[i];
            if (arrange) item.Arrange(new Rect(x, i / columns * height, item.DesiredSize.Width, height));
            x += item.DesiredSize.Width;
            used = Math.Max(x, used);
        }
        return new Size(used, ((InternalChildren.Count + columns - 1) / columns) * height);
    }
}
