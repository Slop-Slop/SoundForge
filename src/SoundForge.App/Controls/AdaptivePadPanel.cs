using System.Windows;
using System.Windows.Controls;

namespace SoundForge.App.Controls;

/// <summary>
/// Responsive grid panel for performance sound pads that adapts column count and pad width
/// cleanly to the available workspace width without hardcoded WrapPanel gaps.
/// </summary>
public sealed class AdaptivePadPanel : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty = DependencyProperty.Register(
        nameof(MinItemWidth), typeof(double), typeof(AdaptivePadPanel),
        new FrameworkPropertyMetadata(212d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxItemWidthProperty = DependencyProperty.Register(
        nameof(MaxItemWidth), typeof(double), typeof(AdaptivePadPanel),
        new FrameworkPropertyMetadata(320d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight), typeof(double), typeof(AdaptivePadPanel),
        new FrameworkPropertyMetadata(154d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(AdaptivePadPanel),
        new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinItemWidth { get => (double)GetValue(MinItemWidthProperty); set => SetValue(MinItemWidthProperty, value); }
    public double MaxItemWidth { get => (double)GetValue(MaxItemWidthProperty); set => SetValue(MaxItemWidthProperty, value); }
    public double ItemHeight { get => (double)GetValue(ItemHeightProperty); set => SetValue(ItemHeightProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    protected override Size MeasureOverride(Size availableSize)
    {
        var count = InternalChildren.Count;
        if (count == 0) return new Size(0, 0);

        var width = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? Math.Max(MinItemWidth, 880d)
            : availableSize.Width;

        var (cols, itemWidth) = ComputeLayout(width);
        var childConstraint = new Size(itemWidth, ItemHeight);
        for (var i = 0; i < count; i++)
        {
            InternalChildren[i].Measure(childConstraint);
        }

        var rows = (int)Math.Ceiling(count / (double)cols);
        var totalHeight = rows * ItemHeight + Math.Max(0, rows - 1) * Spacing;
        return new Size(width, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = InternalChildren.Count;
        if (count == 0) return finalSize;

        var (cols, itemWidth) = ComputeLayout(finalSize.Width);
        for (var i = 0; i < count; i++)
        {
            var col = i % cols;
            var row = i / cols;
            var x = col * (itemWidth + Spacing);
            var y = row * (ItemHeight + Spacing);
            InternalChildren[i].Arrange(new Rect(x, y, itemWidth, ItemHeight));
        }

        return finalSize;
    }

    private (int Columns, double ItemWidth) ComputeLayout(double availableWidth)
    {
        if (availableWidth <= MinItemWidth)
        {
            return (1, Math.Max(140d, availableWidth));
        }

        var cols = Math.Max(1, (int)Math.Floor((availableWidth + Spacing) / (MinItemWidth + Spacing)));
        var rawWidth = (availableWidth - (cols - 1) * Spacing) / cols;
        var itemWidth = Math.Min(MaxItemWidth, rawWidth);
        return (cols, itemWidth);
    }
}
