using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using YuLiangToolkit.Tools.Games.Game2048.ViewModels;

namespace YuLiangToolkit.Tools.Games.Game2048.Views;

/// <summary>
/// 2048 棋盘的自绘控件：底板、4×4 空格、数字方块、选中描边、合成 / 新块弹入动画。
///
/// <para>棋盘只有 16 格，但每次变化都会整体重绘；用 <see cref="DrawingContext"/> 一次画完，
/// 比 16 个控件叠加动画更简单，也更容易让数字在不同窗口尺寸下保持居中。</para>
///
/// <para>颜色：底板 / 空格 / 描边走主题 token；数字块颜色是 2048 的固定数据色，
/// 深浅主题下都保持可读（2 / 4 用深色字，其余用白字）。</para>
/// </summary>
public sealed class Game2048BoardView : FrameworkElement
{
    /// <summary>渲染快照（变化即重绘）。</summary>
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(Game2048BoardViewState), typeof(Game2048BoardView),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnStateChanged));

    /// <summary>棋盘底板颜色。</summary>
    public static readonly DependencyProperty BoardBrushProperty = RegisterBrush(nameof(BoardBrush));

    /// <summary>空格颜色。</summary>
    public static readonly DependencyProperty EmptyCellBrushProperty = RegisterBrush(nameof(EmptyCellBrush));

    /// <summary>棋盘外框 / 空格描边颜色。</summary>
    public static readonly DependencyProperty BorderBrushProperty = RegisterBrush(nameof(BorderBrush));

    /// <summary>选中 / 悬停强调色。</summary>
    public static readonly DependencyProperty AccentBrushProperty = RegisterBrush(nameof(AccentBrush));

    private static readonly Typeface NumberTypeface = new(
        new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal,
        FontWeights.Bold,
        FontStretches.Normal);

    private readonly DispatcherTimer _pulseTimer;
    private DateTime _pulseStarted;
    private bool _pulsing;
    private int _hoverIndex = -1;

    /// <summary>创建控件。</summary>
    public Game2048BoardView()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        ClipToBounds = true;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;

        _pulseTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        _pulseTimer.Tick += OnPulseTick;
    }

    /// <summary>格子被点击（参数为行优先下标）。</summary>
    public event Action<int>? CellClicked;

    /// <summary>渲染快照。</summary>
    public Game2048BoardViewState? State
    {
        get => (Game2048BoardViewState?)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    /// <summary>棋盘底板。</summary>
    public Brush? BoardBrush
    {
        get => (Brush?)GetValue(BoardBrushProperty);
        set => SetValue(BoardBrushProperty, value);
    }

    /// <summary>空格底色。</summary>
    public Brush? EmptyCellBrush
    {
        get => (Brush?)GetValue(EmptyCellBrushProperty);
        set => SetValue(EmptyCellBrushProperty, value);
    }

    /// <summary>边框 / 空格线。</summary>
    public Brush? BorderBrush
    {
        get => (Brush?)GetValue(BorderBrushProperty);
        set => SetValue(BorderBrushProperty, value);
    }

    /// <summary>强调色。</summary>
    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    /// <summary>按可用空间给一个正方形期望尺寸。</summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        const double fallback = 520;
        var width = double.IsInfinity(availableSize.Width) ? fallback : availableSize.Width;
        var height = double.IsInfinity(availableSize.Height) ? fallback : availableSize.Height;
        var side = Math.Max(1, Math.Min(width, height));
        return new Size(side, side);
    }

    /// <summary>绘制棋盘。</summary>
    protected override void OnRender(DrawingContext dc)
    {
        var board = BoardRect();
        if (board.Width <= 0 || board.Height <= 0) return;

        // 底板（圆角）+ 外框
        dc.DrawRoundedRectangle(BoardBrush, null, board, 16, 16);
        if (BorderBrush is { } border)
        {
            var borderPen = new Pen(border, 1);
            borderPen.Freeze();
            dc.DrawRoundedRectangle(null, borderPen, board, 16, 16);
        }

        var state = State;
        if (state is null) return;

        var cellSize = board.Width / Game2048Engine.Size;
        var gap = Math.Max(3, cellSize * 0.035);
        var radius = Math.Max(6, cellSize * 0.13);
        var progress = PulseProgress();

        for (var index = 0; index < Game2048Engine.CellCount; index++)
        {
            var row = index / Game2048Engine.Size;
            var column = index % Game2048Engine.Size;
            var rect = new Rect(
                board.Left + column * cellSize + gap,
                board.Top + row * cellSize + gap,
                Math.Max(1, cellSize - gap * 2),
                Math.Max(1, cellSize - gap * 2));

            var value = state.CellAt(index);
            if (value == 0)
            {
                DrawEmptyCell(dc, rect, radius, index);
                continue;
            }

            var scale = 1.0;
            if (_pulsing)
            {
                if (state.NewCells.Contains(index))
                {
                    // 新块：从 0.5 弹到 1，做一个 ease-out。
                    var eased = 1 - Math.Pow(1 - progress, 3);
                    scale = 0.5 + 0.5 * eased;
                }
                else if (state.MergedCells.Contains(index))
                {
                    // 合成：1 → 1.12 → 1。
                    scale = 1 + 0.12 * Math.Sin(progress * Math.PI);
                }
            }

            DrawValueCell(dc, rect, radius, value, scale, state.SelectedCells.Contains(index), index == _hoverIndex);
        }
    }

    /// <summary>鼠标点击 → 算格子下标并抛出事件。</summary>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (HitTestCell(e.GetPosition(this)) is { } index)
        {
            CellClicked?.Invoke(index);
            e.Handled = true;
        }
    }

    /// <summary>鼠标移动只用来画悬停描边。</summary>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = HitTestCell(e.GetPosition(this)) ?? -1;
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        InvalidateVisual();
    }

    /// <summary>离开棋盘清掉悬停。</summary>
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverIndex == -1) return;
        _hoverIndex = -1;
        InvalidateVisual();
    }

    private void DrawEmptyCell(DrawingContext dc, Rect rect, double radius, int index)
    {
        if (EmptyCellBrush is { } empty)
        {
            dc.PushOpacity(0.38);
            dc.DrawRoundedRectangle(empty, null, rect, radius, radius);
            dc.Pop();
        }

        if (index == _hoverIndex && AccentBrush is { } accent)
        {
            var pen = new Pen(accent, 1.5) { DashStyle = DashStyles.Dot };
            pen.Freeze();
            dc.DrawRoundedRectangle(null, pen, Inflate(rect, -1), radius, radius);
        }
    }

    private void DrawValueCell(
        DrawingContext dc,
        Rect rect,
        double radius,
        int value,
        double scale,
        bool selected,
        bool hovered)
    {
        var center = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        var scaled = new Rect(
            center.X - rect.Width * scale / 2,
            center.Y - rect.Height * scale / 2,
            rect.Width * scale,
            rect.Height * scale);

        var tileColor = TileColor(value);
        var brush = new SolidColorBrush(tileColor);
        brush.Freeze();

        // 轻微阴影，深色主题下也能看出层次。
        var shadow = new SolidColorBrush(Color.FromArgb(38, 0, 0, 0));
        shadow.Freeze();
        dc.DrawRoundedRectangle(shadow, null, new Rect(scaled.Left + 2, scaled.Top + 3, scaled.Width, scaled.Height), radius, radius);
        dc.DrawRoundedRectangle(brush, null, scaled, radius, radius);

        // 上半部高光。
        var highlight = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255));
        highlight.Freeze();
        dc.DrawRoundedRectangle(highlight, null,
            new Rect(scaled.Left + scaled.Width * 0.08, scaled.Top + scaled.Height * 0.08,
                scaled.Width * 0.84, scaled.Height * 0.38),
            radius * 0.8, radius * 0.8);

        if (selected)
        {
            if (AccentBrush is { } accent)
            {
                var pen = new Pen(accent, Math.Max(3, scaled.Width * 0.055));
                pen.Freeze();
                dc.DrawRoundedRectangle(null, pen, Inflate(scaled, -2), radius, radius);
            }

            var glow = new SolidColorBrush(Color.FromArgb(42, 90, 170, 255));
            glow.Freeze();
            dc.DrawRoundedRectangle(glow, null, scaled, radius, radius);
        }
        else if (hovered && BorderBrush is { } border)
        {
            var pen = new Pen(border, 1.5);
            pen.Freeze();
            dc.DrawRoundedRectangle(null, pen, Inflate(scaled, -1), radius, radius);
        }

        var foreground = value is 2 or 4
            ? new SolidColorBrush(Color.FromRgb(0x3A, 0x2F, 0x27))
            : Brushes.White;
        foreground.Freeze();

        var text = FormatValue(value);
        var fontSize = scaled.Width * (text.Length switch
        {
            <= 2 => 0.38,
            3 => 0.30,
            4 => 0.235,
            5 => 0.19,
            _ => 0.15,
        });
        fontSize = Math.Max(12, fontSize);
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            NumberTypeface,
            fontSize,
            foreground,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(formatted, new Point(
            center.X - formatted.Width / 2,
            center.Y - formatted.Height / 2));
    }

    private void OnPulseTick(object? sender, EventArgs e)
    {
        if ((DateTime.UtcNow - _pulseStarted).TotalMilliseconds >= 210)
        {
            _pulsing = false;
            _pulseTimer.Stop();
        }
        InvalidateVisual();
    }

    private static void OnStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => ((Game2048BoardView)d).BeginPulse();

    private void BeginPulse()
    {
        var state = State;
        if (state is null || (state.MergedCells.Count == 0 && state.NewCells.Count == 0)) return;
        _pulseStarted = DateTime.UtcNow;
        _pulsing = true;
        if (!_pulseTimer.IsEnabled) _pulseTimer.Start();
    }

    private double PulseProgress()
    {
        if (!_pulsing) return 1;
        return Math.Clamp((DateTime.UtcNow - _pulseStarted).TotalMilliseconds / 190.0, 0, 1);
    }

    private Rect BoardRect()
    {
        const double outer = 10;
        var side = Math.Min(ActualWidth, ActualHeight) - outer * 2;
        if (side <= 0) return Rect.Empty;
        return new Rect((ActualWidth - side) / 2, (ActualHeight - side) / 2, side, side);
    }

    private int? HitTestCell(Point point)
    {
        var board = BoardRect();
        if (board.Width <= 0 || !board.Contains(point)) return null;
        var cell = board.Width / Game2048Engine.Size;
        var column = (int)((point.X - board.Left) / cell);
        var row = (int)((point.Y - board.Top) / cell);
        if (row is < 0 or >= Game2048Engine.Size || column is < 0 or >= Game2048Engine.Size) return null;
        return row * Game2048Engine.Size + column;
    }

    private static Rect Inflate(Rect rect, double amount)
    {
        rect.Inflate(amount, amount);
        return rect;
    }

    private static string FormatValue(int value)
        => value >= 100_000 ? (value / 1000d).ToString("0.#k", CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);

    private static Color TileColor(int value) => value switch
    {
        2 => Color.FromRgb(0xEE, 0xE4, 0xDA),
        4 => Color.FromRgb(0xED, 0xE0, 0xC8),
        8 => Color.FromRgb(0xF2, 0xB1, 0x79),
        16 => Color.FromRgb(0xF5, 0x95, 0x63),
        32 => Color.FromRgb(0xF6, 0x7C, 0x5F),
        64 => Color.FromRgb(0xF6, 0x5E, 0x3B),
        128 => Color.FromRgb(0xED, 0xCF, 0x72),
        256 => Color.FromRgb(0xED, 0xCC, 0x61),
        512 => Color.FromRgb(0xED, 0xC8, 0x50),
        1024 => Color.FromRgb(0xED, 0xC5, 0x3F),
        2048 => Color.FromRgb(0xED, 0xC2, 0x2E),
        4096 => Color.FromRgb(0x3C, 0x3A, 0x32),
        8192 => Color.FromRgb(0x2F, 0x2D, 0x28),
        _ => Color.FromRgb(0x1F, 0x1E, 0x1A),
    };

    private static DependencyProperty RegisterBrush(string name)
        => DependencyProperty.Register(name, typeof(Brush), typeof(Game2048BoardView),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
}
