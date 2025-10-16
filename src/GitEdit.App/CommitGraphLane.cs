using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GitEdit.Core;

namespace GitEdit;

public sealed class CommitGraphLane : Control
{
    public static readonly StyledProperty<CommitGraphLayout?> LayoutProperty =
        AvaloniaProperty.Register<CommitGraphLane, CommitGraphLayout?>(nameof(Layout));

    private static readonly IBrush ActiveLaneBrush =
        new SolidColorBrush(Color.Parse("#6B263B"));
    private static readonly IBrush AccentBrush =
        new SolidColorBrush(Color.Parse("#DF4B6D"));
    private static readonly IBrush SurfaceBrush =
        new SolidColorBrush(Color.Parse("#0E0E0E"));
    private static readonly Pen ActiveLanePen = new(ActiveLaneBrush, 1.3);
    private static readonly Pen AccentPen = new(AccentBrush, 1.6);
    private static readonly Pen MergeNodePen = new(AccentBrush, 1.2);

    public CommitGraphLayout? Layout
    {
        get => GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(64, 31);

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Layout is not { } layout)
        {
            return;
        }

        foreach (var column in layout.ActiveColumns)
        {
            var x = ColumnX(column);
            context.DrawLine(ActiveLanePen, new Point(x, 0), new Point(x, 31));
        }

        var nodeX = ColumnX(layout.NodeColumn);
        foreach (var connection in layout.ParentConnections)
        {
            var targetX = ColumnX(connection.ToColumn);
            if (Math.Abs(nodeX - targetX) < 0.1)
            {
                continue;
            }

            context.DrawLine(
                AccentPen,
                new Point(nodeX, 15.5),
                new Point(targetX, 31));
        }

        var nodeCenter = new Point(nodeX, 15.5);
        if (layout.IsMerge)
        {
            context.DrawEllipse(
                SurfaceBrush,
                MergeNodePen,
                nodeCenter,
                4.5,
                4.5);
            context.DrawEllipse(
                AccentBrush,
                null,
                nodeCenter,
                2,
                2);
        }
        else
        {
            context.DrawEllipse(
                AccentBrush,
                null,
                nodeCenter,
                3.5,
                3.5);
        }
    }

    private static double ColumnX(int column) =>
        Math.Min(60, 32 + column * 14);
}
