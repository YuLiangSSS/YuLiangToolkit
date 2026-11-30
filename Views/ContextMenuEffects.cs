using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.Themes;

namespace YuLiangToolkit.App.Views;

/// <summary>
/// 全局右键菜单外观（v1.50.x）：给所有 <see cref="ContextMenu"/> 统一加「背景模糊」和「滑出展开」效果。
///
/// <para><b>为什么用全局类处理器</b>：工具程序集很多，右键菜单样式也分散在 App.xaml 和各工具自己的
/// XAML 里；不可能要求每个菜单都手动套一个行为。这里在应用启动时注册 <see cref="ContextMenu"/> 的
/// Opened / Closed 类处理器，所有现有和以后新增的菜单自动生效。</para>
///
/// <para><b>模糊怎么实现</b>：WPF 没有「背景模糊」这种原生 property（给 Border 套 BlurEffect 只会把
/// 菜单自己的文字一起糊掉）。菜单打开后，这里先把父窗口当前画面渲染成位图，按菜单在窗口里的位置
/// 裁下它背后的那一块，做真正的高斯模糊，再把「模糊底图 + 半透明材质色」设成菜单 Background。
/// 菜单内容和文字是另外的视觉层，始终清晰。这样液态玻璃 / 毛玻璃 / 亚克力可以各用不同的着色，
/// 而且模糊度（0~60 px）是真实可调的。</para>
///
/// <para><b>与主题的关系</b>：只有半透明界面主题才启用模糊；纯色 / 道系 / 云间天上等不透明主题
/// 会在 <see cref="ContextMenuAppearanceSettings.ResolveBlurStyle"/> 里自动解析成 None，效果不生效。
/// 动画「滑出展开」与主题无关，默认关闭。</para>
/// </summary>
public static class ContextMenuEffects
{
    private static bool _initialized;
    private static ContextMenuBlurStyle _blurStyle = ContextMenuBlurStyle.None;
    private static double _blurRadius = ContextMenuAppearanceSettings.DefaultBlurRadius;
    private static ContextMenuAnimationStyle _animation = ContextMenuAnimationStyle.Default;

    private static readonly ConditionalWeakTable<ContextMenu, MenuState> States = new();

    private sealed class MenuState
    {
        public object? OriginalBackground;
        public bool HasOriginalBackground;
        public bool BlurApplied;
        public bool AnimationApplied;
        public Transform? OriginalRenderTransform;
        public Point OriginalRenderTransformOrigin;
        public ScaleTransform? ScaleTransform;
    }

    /// <summary>应用启动时调用一次；重复调用无害。</summary>
    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;

        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler(OnOpened));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
            new RoutedEventHandler(OnClosed));
    }

    /// <summary>
    /// 更新当前设置（由 MainViewModel 在主题 / 设置变化时调用）。传进来的 style 应该是已经按主题
    /// 解析过的有效材质；None = 不模糊。
    /// </summary>
    public static void Configure(ContextMenuBlurStyle style, double blurRadius, ContextMenuAnimationStyle animation)
    {
        _blurStyle = style;
        _blurRadius = ContextMenuAppearanceSettings.ClampBlurRadius(blurRadius);
        _animation = animation;
    }

    private static void OnOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;

        var state = States.GetOrCreateValue(menu);
        Restore(menu, state);   // 菜单被复用时先清掉上一次的临时背景 / 动画

        if (_blurStyle == ContextMenuBlurStyle.None)
        {
            StartExpandIfNeeded(menu, state);
            return;
        }

        if (menu.ActualWidth >= 2 && menu.ActualHeight >= 2)
        {
            TryApplyBlur(menu, state);
            StartExpandIfNeeded(menu, state);
            return;
        }

        // 个别菜单在 Opened 时还没完成布局：等一次 Loaded 再量尺寸，避免拿到 0×0。
        menu.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!menu.IsOpen) return;
            TryApplyBlur(menu, state);
            StartExpandIfNeeded(menu, state);
        }));
    }

    private static void OnClosed(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu) return;
        Restore(menu, States.GetOrCreateValue(menu));
    }

    private static void TryApplyBlur(ContextMenu menu, MenuState state)
    {
        try
        {
            ApplyBlur(menu, state);
        }
        catch (Exception ex)
        {
            // 某个窗口 / DPI / 远程桌面组合下抓取失败时，宁可不模糊也不能让菜单打不开。
            Debug.WriteLine($"[ContextMenuEffects] 背景模糊失败：{ex.Message}");
        }
    }

    private static void ApplyBlur(ContextMenu menu, MenuState state)
    {
        if (state.BlurApplied) return;

        var brush = CreateBackdropBrush(menu, _blurStyle, _blurRadius);
        if (brush is null) return;

        var local = menu.ReadLocalValue(Control.BackgroundProperty);
        state.OriginalBackground = local;
        state.HasOriginalBackground = local != DependencyProperty.UnsetValue;
        state.BlurApplied = true;
        menu.Background = brush;
    }

    /// <summary>
    /// 把父窗口当前画面裁到菜单背后并高斯模糊，再叠一层对应材质色。
    /// 返回 null = 找不到父窗口 / 尺寸太小（例如托盘菜单），调用方就保留原背景。
    /// </summary>
    private static Brush? CreateBackdropBrush(ContextMenu menu, ContextMenuBlurStyle style, double radius)
    {
        var target = menu.PlacementTarget as DependencyObject;
        var window = target is not null ? Window.GetWindow(target) : null;
        if (window is null)
            window = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        if (window is null || window.ActualWidth < 2 || window.ActualHeight < 2) return null;

        var menuTopLeft = window.PointFromScreen(menu.PointToScreen(new Point(0, 0)));
        var menuWidth = Math.Max(1, menu.ActualWidth);
        var menuHeight = Math.Max(1, menu.ActualHeight);
        var windowWidth = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var windowHeight = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));

        var x = (int)Math.Floor(menuTopLeft.X);
        var y = (int)Math.Floor(menuTopLeft.Y);
        var width = Math.Max(1, (int)Math.Ceiling(menuTopLeft.X + menuWidth) - x);
        var height = Math.Max(1, (int)Math.Ceiling(menuTopLeft.Y + menuHeight) - y);

        // 菜单超出窗口时只裁窗口内的部分，剩下的用边缘像素拉伸；正常弹出都在窗口内。
        var left = Math.Clamp(x, 0, windowWidth - 1);
        var top = Math.Clamp(y, 0, windowHeight - 1);
        var right = Math.Clamp(x + width, left + 1, windowWidth);
        var bottom = Math.Clamp(y + height, top + 1, windowHeight);

        var full = new RenderTargetBitmap(windowWidth, windowHeight, 96, 96, PixelFormats.Pbgra32);
        full.Render(window);

        var crop = new CroppedBitmap(full,
            new Int32Rect(left, top, right - left, bottom - top));
        var croppedWidth = Math.Max(1, right - left);
        var croppedHeight = Math.Max(1, bottom - top);

        // 真正的高斯模糊层。把裁下来的背景画到同尺寸 Image 上，BlurEffect 只作用于这一层。
        var image = new Image
        {
            Source = crop,
            Stretch = Stretch.Fill,
            Width = croppedWidth,
            Height = croppedHeight,
        };
        if (radius > 0.05)
        {
            image.Effect = new BlurEffect
            {
                Radius = radius,
                KernelType = KernelType.Gaussian,
                RenderingBias = RenderingBias.Quality,
            };
        }

        image.Measure(new Size(croppedWidth, croppedHeight));
        image.Arrange(new Rect(0, 0, croppedWidth, croppedHeight));
        image.UpdateLayout();

        var blurred = new RenderTargetBitmap(croppedWidth, croppedHeight, 96, 96, PixelFormats.Pbgra32);
        blurred.Render(image);
        blurred.Freeze();

        // 模糊底图 + 材质色（液态玻璃偏白、毛玻璃奶白、亚克力深紫蓝）。
        var tint = CreateTintBrush(style);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(blurred, new Rect(0, 0, croppedWidth, croppedHeight));
            if (tint is not null)
                dc.DrawRectangle(tint, null, new Rect(0, 0, croppedWidth, croppedHeight));
        }

        var result = new RenderTargetBitmap(croppedWidth, croppedHeight, 96, 96, PixelFormats.Pbgra32);
        result.Render(visual);
        result.Freeze();
        return new ImageBrush(result) { Stretch = Stretch.Fill };
    }

    /// <summary>
    /// 材质色：以当前主题的窗口底色为基底（深色主题深底 / 浅色主题浅底），保持菜单文字对比度；
    /// 再按材质叠一层很淡的色调（液态玻璃偏白、毛玻璃偏冷、亚克力偏紫）。
    /// 透明度留 20% 左右让底下的模糊透出来，但不会像原来的纯透明卡片一样看不清字。
    /// </summary>
    private static Brush? CreateTintBrush(ContextMenuBlurStyle style)
    {
        var light = ThemeManager.CurrentIsLight;
        var baseColor = (Application.Current?.TryFindResource("WindowBackgroundBrush") as SolidColorBrush)?.Color
                        ?? (light ? Color.FromRgb(0xF5, 0xF7, 0xFB) : Color.FromRgb(0x16, 0x18, 0x1D));
        var alpha = (byte)(light ? 0xCC : 0xB8);
        var lowerAlpha = (byte)Math.Max(0, alpha - 8);

        var baseBrush = new LinearGradientBrush(
            Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B),
            Color.FromArgb(lowerAlpha, baseColor.R, baseColor.G, baseColor.B),
            new Point(0, 0), new Point(0, 1));

        var accent = style switch
        {
            ContextMenuBlurStyle.LiquidGlass => new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
            ContextMenuBlurStyle.FrostedGlass => new SolidColorBrush(Color.FromArgb(0x10, 0xF3, 0xF7, 0xFF)),
            ContextMenuBlurStyle.Acrylic => new SolidColorBrush(Color.FromArgb(0x1A, 0x2A, 0x21, 0x40)),
            _ => null,
        };

        if (accent is null) return baseBrush;

        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(baseBrush, null,
            new RectangleGeometry(new Rect(0, 0, 1, 1))));
        group.Children.Add(new GeometryDrawing(accent, null,
            new RectangleGeometry(new Rect(0, 0, 1, 1))));
        return new DrawingBrush(group) { Stretch = Stretch.Fill };
    }

    /// <summary>
    /// 「滑出展开」：不是移动整个菜单加淡入，而是以鼠标在菜单里的纵向位置为原点，
    /// 让菜单的 ScaleY 从 0.02 长到 1 —— 鼠标在上方时从顶部向下展开，在下方时从底部向上展开，
    /// 在中间时向上下两边同时展开；不做淡入，也不改变菜单的最终位置。
    /// </summary>
    private static void BeginExpand(ContextMenu menu, MenuState state)
    {
        if (state.AnimationApplied || menu.ActualWidth < 2 || menu.ActualHeight < 2) return;
        state.AnimationApplied = true;

        var height = Math.Max(1, menu.ActualHeight);

        // 鼠标在菜单里的纵向位置就是展开点：菜单在鼠标下面 → 从顶部展开；
        // 菜单被翻到鼠标上面 → 从底部展开；菜单被夹在中间 → 从鼠标位置向上下两边展开。
        // 菜单高到接近整个屏幕时，按用户要求固定从上往下。
        var mouseY = 0.0;
        try { mouseY = Mouse.GetPosition(menu).Y; }
        catch { /* 没有鼠标位置时按顶部展开 */ }
        var anchorRatio = ContextMenuAppearanceSettings.ResolveExpandOrigin(
            height, SystemParameters.PrimaryScreenHeight, mouseY);

        state.OriginalRenderTransform = menu.RenderTransform;
        state.OriginalRenderTransformOrigin = menu.RenderTransformOrigin;
        var scale = new ScaleTransform(1, 0.02);
        state.ScaleTransform = scale;
        menu.RenderTransform = scale;
        menu.RenderTransformOrigin = new Point(0.5, anchorRatio);

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.02, 1.0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease },
            HandoffBehavior.SnapshotAndReplace);
    }

    private static void StartExpandIfNeeded(ContextMenu menu, MenuState state)
    {
        if (_animation != ContextMenuAnimationStyle.Slide || state.AnimationApplied) return;
        try
        {
            BeginExpand(menu, state);
        }
        catch (Exception ex)
        {
            // 动画失败不影响菜单本身：保留原生显示。
            Debug.WriteLine($"[ContextMenuEffects] 展开动画失败：{ex.Message}");
        }
    }

    private static void Restore(ContextMenu menu, MenuState state)
    {
        if (state.BlurApplied)
        {
            if (state.HasOriginalBackground)
                menu.SetValue(Control.BackgroundProperty, state.OriginalBackground);
            else
                menu.ClearValue(Control.BackgroundProperty);
            state.BlurApplied = false;
            state.OriginalBackground = null;
            state.HasOriginalBackground = false;
        }

        if (state.AnimationApplied)
        {
            state.ScaleTransform?.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            state.ScaleTransform = null;
            menu.RenderTransform = state.OriginalRenderTransform;
            menu.RenderTransformOrigin = state.OriginalRenderTransformOrigin;
            state.OriginalRenderTransform = null;
            state.AnimationApplied = false;
        }
    }
}
