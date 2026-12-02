using System.Globalization;
using System.Windows;
using System.Windows.Media;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Views;

/// <summary>
/// 饼图（照 TreeSize 那种：扇形 + 引线 + 名称/大小/百分比标签，顺时针从 12 点开始）。
///
/// <para><b>为什么自绘</b>：WPF 没有内置饼图控件，引第三方图表库只为一张饼图不值当
/// （项目原则是能自己写的轮子就写进自己能维护的地方，见 docs/dev/pitfalls.md「别引第三方库」）。</para>
///
/// <para>数据变化时调 <see cref="SetItems"/>；控件会在 <see cref="OnRender"/> 里重画。
/// 只画前 <see cref="MaxSlices"/> 个扇区，剩下的合并成「其他」——几十个扇区的引线会糊成一团。</para>
/// </summary>
public sealed class PieChartCanvas : FrameworkElement
{
    /// <summary>最多画多少个扇区（含「其他」）。</summary>
    public const int MaxSlices = 10;

    /// <summary>小于这个百分比（0~100）的扇区并入「其他」。</summary>
    public const double MinSlicePercent = 0.8;

    private IReadOnlyList<(string Name, long Size)> _items = Array.Empty<(string, long)>();
    private string _centerTitle = "";
    private string _centerSubtitle = "";
    private string _emptyText = "还没有数据";

    /// <summary>没有数据时中间显示的提示（默认「还没有数据」）。</summary>
    public string EmptyText
    {
        get => _emptyText;
        set
        {
            _emptyText = value ?? "";
            InvalidateVisual();
        }
    }

    /// <summary>配色（深色主题下也够区分；按顺序循环使用）。</summary>
    private static readonly Color[] Palette =
    {
        Color.FromRgb(0x4C, 0x8D, 0xFF), Color.FromRgb(0xFF, 0xC5, 0x6B), Color.FromRgb(0x3F, 0xB9, 0x50),
        Color.FromRgb(0xE5, 0x53, 0x4B), Color.FromRgb(0xA5, 0x7B, 0xFF), Color.FromRgb(0x2E, 0xC4, 0xB6),
        Color.FromRgb(0xF0, 0x86, 0xD0), Color.FromRgb(0x8E, 0xA4, 0xC0), Color.FromRgb(0xE8, 0x8A, 0x3C),
        Color.FromRgb(0x6D, 0xD4, 0x4B),
    };

    /// <summary>「其他」扇区用的固定灰色。</summary>
    private static readonly Color OtherColor = Color.FromRgb(0x5A, 0x64, 0x72);

    /// <summary>设置数据。</summary>
    /// <param name="items">（名称, 字节数）列表，内部会按大小降序重排。</param>
    /// <param name="centerTitle">圆心标题（通常是当前节点名）。</param>
    /// <param name="centerSubtitle">圆心副标题（通常是总大小）。</param>
    public void SetItems(IEnumerable<(string Name, long Size)> items, string centerTitle, string centerSubtitle)
    {
        _items = items.Where(static item => item.Size > 0)
            .OrderByDescending(static item => item.Size)
            .ToList();
        _centerTitle = centerTitle ?? "";
        _centerSubtitle = centerSubtitle ?? "";
        InvalidateVisual();
    }

    /// <summary>清空。</summary>
    public void Clear()
    {
        _items = Array.Empty<(string, long)>();
        _centerTitle = "";
        _centerSubtitle = "";
        InvalidateVisual();
    }

    /// <summary>
    /// 纯逻辑：把原始数据换算成「要画的扇区」（合并小扇区 + 其他）。
    /// 抽出来是为了自检能直接断言（不建窗口、不渲染）。
    /// </summary>
    public static IReadOnlyList<(string Name, long Size, bool IsOther)> BuildSlices(
        IReadOnlyList<(string Name, long Size)> items, int maxSlices = MaxSlices, double minPercent = MinSlicePercent)
    {
        var total = items.Sum(static item => item.Size);
        if (total <= 0 || items.Count == 0) return Array.Empty<(string, long, bool)>();

        var sorted = items.Where(static item => item.Size > 0)
            .OrderByDescending(static item => item.Size)
            .ToList();

        var keep = new List<(string Name, long Size, bool IsOther)>();
        long otherSize = 0;
        var otherCount = 0;

        // 至少要留一个位置给「其他」：留出来的那个名额由「剩下的」合并
        var slotLimit = Math.Max(1, maxSlices);
        foreach (var item in sorted)
        {
            var percent = item.Size * 100.0 / total;
            if (keep.Count < slotLimit - 1 && percent >= minPercent)
            {
                keep.Add((item.Name, item.Size, false));
            }
            else
            {
                otherSize += item.Size;
                otherCount++;
            }
        }

        // 没有小扇区要合并时（都在阈值以上），最后一个名额给排名最靠后的那个，别凭空造一个「其他」
        if (otherCount == 0)
        {
            while (keep.Count > slotLimit) keep.RemoveAt(keep.Count - 1);
            return keep;
        }

        // 「其他」放在最后：饼图里合并出来的尾巴习惯收在末位，不打乱前面的排序
        if (otherSize > 0) keep.Add(($"其他 {otherCount} 项", otherSize, true));
        return keep;
    }

    /// <inheritdoc />
    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 4 || height <= 4) return;

        // 背景透明：卡片底色由外层 Border 提供
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        var slices = BuildSlices(_items);
        if (slices.Count == 0)
        {
            DrawPlaceholder(dc, width, height, _emptyText);
            return;
        }

        var total = slices.Sum(static slice => slice.Size);
        if (total <= 0)
        {
            DrawPlaceholder(dc, width, height, _emptyText);
            return;
        }

        // 饼图区域：左右各留一条给引线标签。留窄了名字会被截成「YuLiang…」，
        // 所以按可用宽度给一个下限；但面板被拖得很窄时（用户会这么干），宁可整块不要标签、
        // 把整个宽度还给饼 —— 否则饼缩成小圆点、旁边挂着几条被截断的文字，两边都看不清。
        const double minUsefulRadius = 56;
        var labelWidth = Math.Clamp(width * 0.28, 110, 210);
        var radius = Math.Min((width - labelWidth * 2) / 2, (height - 24) / 2);

        if (radius < minUsefulRadius)
        {
            labelWidth = 0;
            radius = Math.Min(width, height) / 2 - 8;
        }

        if (radius < 12)
        {
            // 实在太小：只画一个圆，别出错
            labelWidth = 0;
            radius = Math.Max(4, Math.Min(width, height) / 2 - 4);
        }

        var center = new Point(width / 2, height / 2);
        var textBrush = ResolveBrush("TextPrimaryBrush", Color.FromRgb(0xE8, 0xEA, 0xF0));
        var secondaryBrush = ResolveBrush("TextSecondaryBrush", Color.FromRgb(0x98, 0xA1, 0xB3));
        var edgePen = new Pen(ResolveBrush("WindowBackgroundBrush", Color.FromRgb(0x16, 0x18, 0x1D)), 1.2);

        var startAngle = -90.0; // 从 12 点开始，顺时针
        var leftLabels = new List<(double Angle, string Text, string Sub, Brush Brush)>();
        var rightLabels = new List<(double Angle, string Text, string Sub, Brush Brush)>();

        for (var i = 0; i < slices.Count; i++)
        {
            var slice = slices[i];
            var sweep = slice.Size * 360.0 / total;
            if (sweep <= 0) continue;

            var brush = new SolidColorBrush(slice.IsOther ? OtherColor : Palette[i % Palette.Length]);
            brush.Freeze();

            var endAngle = startAngle + sweep;
            var geometry = BuildSliceGeometry(center, radius, startAngle, endAngle);
            dc.DrawGeometry(brush, edgePen, geometry);

            // 标签：扇区太小时不画（引线会重叠成一团）
            if (labelWidth > 0 && sweep >= 3.0)
            {
                var mid = (startAngle + sweep / 2) * Math.PI / 180.0;
                var percent = sweep / 360.0 * 100.0;
                var text = slice.Name;
                var sub = $"{FileSizeText(slice.Size)}  {percent:0.0}%";
                var label = (Angle: mid, Text: text, Sub: sub, Brush: (Brush)brush);
                if (Math.Cos(mid) >= 0) rightLabels.Add(label);
                else leftLabels.Add(label);
            }

            startAngle = endAngle;
        }

        // 圆心文字（当前节点 + 总大小）
        DrawCenterText(dc, center, textBrush, secondaryBrush);

        // 引线标签：左右两侧各自按纵向排开，避免重叠
        if (labelWidth > 0)
        {
            DrawSideLabels(dc, center, radius, rightLabels, isRight: true, labelWidth, width, height, textBrush, secondaryBrush);
            DrawSideLabels(dc, center, radius, leftLabels, isRight: false, labelWidth, width, height, textBrush, secondaryBrush);
        }
    }

    private void DrawCenterText(DrawingContext dc, Point center, Brush textBrush, Brush secondaryBrush)
    {
        if (_centerTitle.Length == 0 && _centerSubtitle.Length == 0) return;

        var title = MakeText(_centerTitle, 12.5, textBrush, FontWeights.SemiBold, 160);
        var subtitle = MakeText(_centerSubtitle, 11, secondaryBrush, FontWeights.Normal, 160);

        var totalHeight = title.Height + subtitle.Height + 2;
        var top = center.Y - totalHeight / 2;
        dc.DrawText(title, new Point(center.X - title.Width / 2, top));
        dc.DrawText(subtitle, new Point(center.X - subtitle.Width / 2, top + title.Height + 2));
    }

    private void DrawSideLabels(DrawingContext dc, Point center, double radius,
        List<(double Angle, string Text, string Sub, Brush Brush)> labels, bool isRight,
        double labelWidth, double width, double height, Brush textBrush, Brush secondaryBrush)
    {
        if (labels.Count == 0) return;

        // 按屏幕上的实际纵向位置排序：这样引线不会互相交叉
        labels.Sort(static (a, b) => Math.Sin(a.Angle).CompareTo(Math.Sin(b.Angle)));

        // 行距按可用高度压缩（30 → 最少 19），面板矮的时候标签也别挤成一团
        const double maxRowHeight = 30;
        const double minRowHeight = 19;
        var available = Math.Max(minRowHeight, height - 8);
        var rowHeight = Math.Clamp(available / Math.Max(1, labels.Count), minRowHeight, maxRowHeight);

        var textWidth = labelWidth - 12;
        var anchorX = isRight ? width - 6 : 6;

        // 纵向排开：从期望位置开始逐个「至少比上一个低一行」，再整体夹回可视区
        var positions = new double[labels.Count];
        var last = double.NegativeInfinity;
        for (var i = 0; i < labels.Count; i++)
        {
            var desired = center.Y + Math.Sin(labels[i].Angle) * (radius * 0.9) - rowHeight / 2;
            var y = Math.Max(desired, last + rowHeight);
            positions[i] = y;
            last = y;
        }

        var blockHeight = labels.Count * rowHeight;
        var overflow = positions[^1] + rowHeight - (height - 4);
        if (overflow > 0)
            for (var i = 0; i < positions.Length; i++) positions[i] -= overflow;

        if (positions[0] < 4)
        {
            var lowest = Math.Min(positions[0], (height - 4 - blockHeight));
            var shift = 4 - lowest;
            for (var i = 0; i < positions.Length; i++) positions[i] = Math.Max(4, positions[i] + shift);
        }

        var linePen = new Pen(new SolidColorBrush(Color.FromArgb(0x88, 0x98, 0xA1, 0xB3)), 1);

        for (var i = 0; i < labels.Count; i++)
        {
            var label = labels[i];
            var y = positions[i];

            var edge = new Point(center.X + Math.Cos(label.Angle) * radius, center.Y + Math.Sin(label.Angle) * radius);
            var bend = new Point(center.X + Math.Cos(label.Angle) * (radius + 8),
                center.Y + Math.Sin(label.Angle) * (radius + 8));
            var elbowX = isRight ? anchorX - 10 : anchorX + 10;
            var elbow = new Point(elbowX, y + rowHeight / 2 - 2);

            var figure = new PathFigure { StartPoint = edge, IsClosed = false, IsFilled = false };
            figure.Segments.Add(new LineSegment(bend, true));
            figure.Segments.Add(new LineSegment(elbow, true));
            var geometry = new PathGeometry(new[] { figure });
            dc.DrawGeometry(null, linePen, geometry);

            var name = MakeText(label.Text, 11.5, label.Brush, FontWeights.SemiBold, textWidth);
            var sub = MakeText(label.Sub, 10.5, secondaryBrush, FontWeights.Normal, textWidth);

            // 右侧靠右对齐、左侧靠左对齐（贴着引线末端）
            var nameX = isRight ? anchorX - 10 - name.Width : anchorX + 10;
            var subX = isRight ? anchorX - 10 - sub.Width : anchorX + 10;
            dc.DrawText(name, new Point(nameX, y + 1));
            dc.DrawText(sub, new Point(subX, y + 1 + name.Height));
        }
    }

    private FormattedText MakeText(string text, double size, Brush brush, FontWeight weight, double maxWidth)
    {
        var formatted = new FormattedText(
            text ?? "",
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI, Segoe UI"), FontStyles.Normal, weight,
                FontStretches.Normal),
            size,
            brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Max(40, maxWidth),
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        return formatted;
    }

    private void DrawPlaceholder(DrawingContext dc, double width, double height, string text)
    {
        // 空串 = 不画（外层还有一句提示文字时别叠两层）
        if (text.Length == 0) return;

        var brush = ResolveBrush("FaintTextBrush", Color.FromRgb(0x5A, 0x64, 0x72));
        var formatted = MakeText(text, 12.5, brush, FontWeights.Normal, width - 20);
        dc.DrawText(formatted, new Point((width - formatted.Width) / 2, (height - formatted.Height) / 2));
    }

    /// <summary>扇形几何（含 12 点方向的直角边，避免出现「缺口」）。</summary>
    public static Geometry BuildSliceGeometry(Point center, double radius, double startAngle, double endAngle)
    {
        var start = PointOnCircle(center, radius, startAngle);
        var end = PointOnCircle(center, radius, endAngle);
        var isLargeArc = endAngle - startAngle > 180;

        var figure = new PathFigure { StartPoint = center, IsClosed = true, IsFilled = true };
        figure.Segments.Add(new LineSegment(start, false));
        figure.Segments.Add(new ArcSegment(end, new Size(radius, radius), 0, isLargeArc,
            SweepDirection.Clockwise, false));
        return new PathGeometry(new[] { figure });
    }

    private static Point PointOnCircle(Point center, double radius, double angleDegrees)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + Math.Cos(radians) * radius, center.Y + Math.Sin(radians) * radius);
    }

    private static string FileSizeText(long bytes) => FileSize.Format(bytes);

    /// <summary>从主题取画刷（取不到用兜底色，深色主题下不会变成白底黑字）。</summary>
    private Brush ResolveBrush(string key, Color fallback)
    {
        try
        {
            if (TryFindResource(key) is SolidColorBrush brush) return brush;
            if (Application.Current?.TryFindResource(key) is SolidColorBrush global) return global;
        }
        catch
        {
            // 设计器 / 自检环境没有 Application，走兜底
        }
        var solid = new SolidColorBrush(fallback);
        solid.Freeze();
        return solid;
    }

    private Color Resolve(string key, Color fallback) => ResolveBrush(key, fallback) is SolidColorBrush brush
        ? brush.Color
        : fallback;
}
