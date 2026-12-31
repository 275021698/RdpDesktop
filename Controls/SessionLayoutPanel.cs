using Avalonia;
using Avalonia.Controls;

namespace RdpDesktop.Controls;

/// <summary>
/// 会话容器布局：
/// 标签模式 = 全部铺满同一区域（配合 IsVisible 只显示当前标签）；
/// 平铺模式 = 按会话数自适应网格（1→1、2~4→2 列、5~9→3 列…）并留间隙。
/// </summary>
public class SessionLayoutPanel : Panel
{
    public static readonly StyledProperty<bool> TiledProperty =
        AvaloniaProperty.Register<SessionLayoutPanel, bool>(nameof(Tiled));

    private const double Gap = 4;

    public bool Tiled
    {
        get => GetValue(TiledProperty);
        set => SetValue(TiledProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            if (child.IsVisible)
                child.Measure(availableSize);
        }

        return availableSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (finalSize.Width <= 0 || finalSize.Height <= 0)
            return finalSize;

        var visible = Children.Where(c => c.IsVisible).ToList();
        if (visible.Count == 0)
            return finalSize;

        if (!Tiled || visible.Count == 1)
        {
            foreach (var child in visible)
                child.Arrange(new Rect(finalSize));
            return finalSize;
        }

        var columns = (int)Math.Ceiling(Math.Sqrt(visible.Count));
        var rows = (int)Math.Ceiling(visible.Count / (double)columns);

        var cellWidth = (finalSize.Width - Gap * (columns + 1)) / columns;
        var cellHeight = (finalSize.Height - Gap * (rows + 1)) / rows;

        for (var i = 0; i < visible.Count; i++)
        {
            var col = i % columns;
            var row = i / columns;
            var rect = new Rect(
                Gap + col * (cellWidth + Gap),
                Gap + row * (cellHeight + Gap),
                cellWidth,
                cellHeight);
            visible[i].Arrange(rect);
        }

        return finalSize;
    }
}
