using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using YuLiangToolkit.Core.Storage;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Views;

/// <summary>矩形树图里的一块（纯数据）。</summary>
/// <param name="Name">名称。</param>
/// <param name="Size">字节数。</param>
/// <param name="Rect">在控件坐标系里的矩形。</param>
public readonly record struct TreemapTile(string Name, long Size, Rect Rect);

/// <summary>
/// 矩形树图（squarified treemap）：把当前节点下的子项按大小铺满整块画布，面积正比于大小，
/// 比饼图更容易看出「谁最占地方」，点一下还能下钻。
///
/// <para><see cref="ComputeLayout"/> 是纯函数（自检直接断言面积比例 / 不重叠 / 铺满），
/// <see cref="OnRender"/> 只负责画。</para>
/// </summary>
public sealed class TreemapCanvas : FrameworkElement
{
    private IReadOnlyList<(string Name, long Size)> _items = Array.Empty<(string, long)>();
    private IReadOnlyList<TreemapTile> _tiles = Array.Empty<TreemapTile>();
    private int _hoverIndex = -1;
    private string _emptyText = "还没有数据";

    /// <summary>没有数据时中间显示的提示（默认「还没有数据」；空串 = 不画）。</summary>
    public string EmptyText
    {
        get => _emptyText;
        set
        {
            _emptyText = value ?? "";
            InvalidateVisual();
        }
    }

    /// <summary>点击某一块时触发（参数是名称）。</summary>
    public event EventHandler<string>? TileClicked;

    /// <summary>设置数据并重算布局。</summary>
    public void SetItems(IEnumerable<(string Name, long Size)> items)
    {
        _items = items.Where(static item => item.Size > 0).ToList();
        Relayout();
        InvalidateVisual();
    }

    /// <summary>清空。</summary>
    public void Clear()
    {
        _items = Array.Empty<(string, long)>();
        _tiles = Array.Empty<TreemapTile>();
        InvalidateVisual();
    }

    /// <summary>当前布局出来的块（自检 / 命中测试用）。</summary>
    public IReadOnlyList<TreemapTile> Tiles => _tiles;

    private void Relayout()
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 4 || height <= 4 || _items.Count == 0)
        {
            _tiles = Array.Empty<TreemapTile>();
            return;
        }

        var area = new Rect(0, 0, width, height);
        var layout = ComputeLayout(_items, area);
        _tiles = layout;
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 4 || height <= 4) return;

        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        if (_items.Count == 0)
        {
            if (_emptyText.Length == 0) return;
            var placeholder = new FormattedText(_emptyText,
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, FontWeights.Normal,
                    FontStretches.Normal),
                12.5, ResolveBrush("FaintTextBrush", Color.FromRgb(0x5A, 0x64, 0x72)),
                VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(placeholder, new Point((width - placeholder.Width) / 2, (height - placeholder.Height) / 2));
            return;
        }

        var borderPen = new Pen(ResolveBrush("WindowBackgroundBrush", Color.FromRgb(0x16, 0x18, 0x1D)), 1.4);
        var textBrush = ResolveBrush("TextPrimaryBrush", Color.FromRgb(0xE8, 0xEA, 0xF0));

        for (var i = 0; i < _tiles.Count; i++)
        {
            var tile = _tiles[i];
            if (tile.Rect.Width < 1 || tile.Rect.Height < 1) continue;

            var color = ColorAt(i);
            if (i == _hoverIndex)
            {
                color = Color.FromRgb(
                    (byte)Math.Min(255, color.R + 40),
                    (byte)Math.Min(255, color.G + 40),
                    (byte)Math.Min(255, color.B + 40));
            }

            var brush = new SolidColorBrush(color);
            brush.Freeze();
            dc.DrawRectangle(brush, borderPen, Deflate(tile.Rect));

            // 够大的块才写字（太小的字只会糊成一片）
            if (tile.Rect.Width < 58 || tile.Rect.Height < 30) continue;

            var maxWidth = Math.Max(20, tile.Rect.Width - 10);
            var name = MakeText(tile.Name, 11.5, textBrush, FontWeights.SemiBold, maxWidth);
            var size = MakeText(FileSize.Format(tile.Size), 10.5,
                ResolveBrush("TextSecondaryBrush", Color.FromRgb(0x98, 0xA1, 0xB3)), FontWeights.Normal, maxWidth);

            var textTop = tile.Rect.Y + 5;
            dc.DrawText(name, new Point(tile.Rect.X + 5, textTop));
            if (tile.Rect.Height >= 44) dc.DrawText(size, new Point(tile.Rect.X + 5, textTop + name.Height));
        }
    }

    /// <inheritdoc />
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Relayout();
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = HitTest(e.GetPosition(this));
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        Cursor = index >= 0 ? Cursors.Hand : Cursors.Arrow;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex < 0) return;
        _hoverIndex = -1;
        Cursor = Cursors.Arrow;
        InvalidateVisual();
    }

    /// <inheritdoc />
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var index = HitTest(e.GetPosition(this));
        if (index < 0 || index >= _tiles.Count) return;
        TileClicked?.Invoke(this, _tiles[index].Name);
    }

    private int HitTest(Point point)
    {
        for (var i = 0; i < _tiles.Count; i++)
        {
            if (_tiles[i].Rect.Contains(point)) return i;
        }
        return -1;
    }

    private static Rect Deflate(Rect rect)
        => new(rect.X + 1, rect.Y + 1, Math.Max(0, rect.Width - 2), Math.Max(0, rect.Height - 2));

    private static Color ColorAt(int index) => (index % Palette.Length) switch
    {
        0 => Palette[0], 1 => Palette[1], 2 => Palette[2], 3 => Palette[3], 4 => Palette[4],
        5 => Palette[5], 6 => Palette[6], 7 => Palette[7], 8 => Palette[8], _ => Palette[9],
    };

    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x2F, 0x5C, 0xA8), Color.FromRgb(0x9C, 0x74, 0x33), Color.FromRgb(0x2C, 0x7A, 0x3C),
        Color.FromRgb(0x9C, 0x39, 0x35), Color.FromRgb(0x6B, 0x51, 0xA8), Color.FromRgb(0x1E, 0x7F, 0x76),
        Color.FromRgb(0x9C, 0x57, 0x86), Color.FromRgb(0x53, 0x63, 0x78), Color.FromRgb(0x99, 0x5B, 0x27),
        Color.FromRgb(0x47, 0x8A, 0x31),
    };

    private FormattedText MakeText(string text, double size, Brush brush, FontWeight weight, double maxWidth)
        => new(text ?? "",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, weight,
                FontStretches.Normal),
            size,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(20, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    private Brush ResolveBrush(string key, Color fallback)
    {
        try
        {
            if (TryFindResource(key) is SolidColorBrush brush) return brush;
            if (Application.Current?.TryFindResource(key) is SolidColorBrush global) return global;
        }
        catch
        {
            // 设计器 / 自检环境
        }
        var solid = new SolidColorBrush(fallback);
        solid.Freeze();
        return solid;
    }

    // ==================== 纯函数：squarified 布局 ====================

    /// <summary>
    /// 把一组（名称, 大小）铺进 <paramref name="area"/>：面积正比于大小，块尽量接近正方形。
    /// 纯函数（不碰控件状态），自检直接断言「面积比例 / 不重叠 / 落在区域内」。
    /// </summary>
    public static IReadOnlyList<TreemapTile> ComputeLayout(IReadOnlyList<(string Name, long Size)> items, Rect area)
    {
        var result = new List<TreemapTile>();
        var positive = items.Where(static item => item.Size > 0)
            .OrderByDescending(static item => item.Size)
            .ToList();
        if (positive.Count == 0 || area.Width <= 0 || area.Height <= 0) return result;

        var total = positive.Sum(static item => item.Size);
        if (total <= 0) return result;

        // 归一化成「面积」（按总像素面积分配）
        var totalArea = area.Width * area.Height;
        var scaled = positive
            .Select(item => (item.Name, item.Size, Area: totalArea * item.Size / total))
            .ToList();

        var remaining = area;
        var index = 0;

        while (index < scaled.Count)
        {
            var isHorizontal = remaining.Width >= remaining.Height; // 沿短边铺
            var shortSide = isHorizontal ? remaining.Height : remaining.Width;
            if (shortSide <= 0.5) break;

            // 贪心：一直往这一行 / 列里加，直到最差长宽比变差
            var rowItems = new List<(string Name, long Size, double Area)>();
            var rowSum = 0.0;
            var bestRatio = double.MaxValue;

            while (index < scaled.Count)
            {
                var candidate = scaled[index];
                var candidateSum = rowSum + candidate.Area;
                var ratio = WorstAspectRatio(rowItems.Append(candidate).ToList(), candidateSum, shortSide);
                if (rowItems.Count > 0 && ratio > bestRatio) break;

                rowItems.Add(candidate);
                rowSum = candidateSum;
                bestRatio = ratio;
                index++;
            }

            if (rowItems.Count == 0)
            {
                // 面积太小，铺不下：后面的一起塞进剩余区域，避免死循环
                break;
            }

            // 这一行 / 列的厚度 t：条带铺满短边，厚度沿长边方向延伸
            var thickness = shortSide <= 0 ? 0 : rowSum / shortSide;
            var longLimit = isHorizontal ? remaining.Width : remaining.Height;
            thickness = Math.Min(thickness, longLimit);
            if (thickness <= 0) break;

            var offset = 0.0;
            foreach (var item in rowItems)
            {
                var length = item.Area / thickness;

                // isHorizontal（宽 ≥ 高）：短边是高度 → 条带铺满整列高度，
                // 每个块的宽 = 厚度 t、高 = 面积 / t，块沿纵向依次排开。
                // 反之（高 > 宽）则铺满整行宽度，块沿横向排开。
                var rect = isHorizontal
                    ? new Rect(remaining.X, remaining.Y + offset, thickness, length)
                    : new Rect(remaining.X + offset, remaining.Y, length, thickness);

                result.Add(new TreemapTile(item.Name, item.Size, Clamp(rect, area)));
                offset += length;
            }

            if (isHorizontal)
                remaining = new Rect(remaining.X + thickness, remaining.Y,
                    Math.Max(0, remaining.Width - thickness), remaining.Height);
            else
                remaining = new Rect(remaining.X, remaining.Y + thickness,
                    remaining.Width, Math.Max(0, remaining.Height - thickness));
        }

        return result;
    }

    /// <summary>一行里的最差长宽比（squarified 的评价函数）。</summary>
    private static double WorstAspectRatio(IReadOnlyList<(string Name, long Size, double Area)> row, double rowSum,
        double shortSide)
    {
        if (row.Count == 0 || shortSide <= 0 || rowSum <= 0) return double.MaxValue;

        var thickness = rowSum / shortSide; // 这一行的厚度
        if (thickness <= 0) return double.MaxValue;

        var worst = 1.0;
        foreach (var item in row)
        {
            var length = item.Area / thickness;
            if (length <= 0) return double.MaxValue;
            var ratio = Math.Max(thickness / length, length / thickness);
            if (ratio > worst) worst = ratio;
        }
        return worst;
    }

    private static Rect Clamp(Rect rect, Rect bounds)
    {
        var x = Math.Max(bounds.X, rect.X);
        var y = Math.Max(bounds.Y, rect.Y);
        var right = Math.Min(bounds.Right, rect.Right);
        var bottom = Math.Min(bounds.Bottom, rect.Bottom);
        return new Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }
}
