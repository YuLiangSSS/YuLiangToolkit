using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using YuLiangToolkit.Core.Tools;
using YuLiangToolkit.Tools.PdfReader.Rendering;
using YuLiangToolkit.Tools.PdfReader.Text;
using YuLiangToolkit.Tools.PdfReader.ViewModels;

namespace YuLiangToolkit.Tools.PdfReader.Views;

public partial class PdfReaderView
{
    // ---------------------------------------------------------------- 界面 chrome（提示 / 页码 / 进度）

    private void UpdateModeChrome()
    {
        var vm = Vm;
        var hasDocument = vm?.HasDocument == true;

        UpdatePageIndicatorVisibility();
        if (!hasDocument) ToolbarPageText.Text = "";
        // 全屏沉浸阅读时底部提示条也藏起来（页码保留，底部进度条保留）
        HintPanel.Visibility = hasDocument && vm?.IsFullscreen != true
            ? Visibility.Visible
            : Visibility.Collapsed;
        InertiaCheckBox.IsEnabled = hasDocument;
        UpdatePageJumpChrome();

        UpdateHint();
    }

    private void UpdateHint()
    {
        HintText.Text = Mode switch
        {
            PdfReadMode.Horizontal => "滚轮左右滚 · 左键拖动带惯性 · Ctrl+滚轮缩放 · 目录 / 搜索点顶部",
            PdfReadMode.Spread => "滚轮 / ← → / PageUp PageDown / 空格 翻页 · 放大后左键拖动平移 · Ctrl+滚轮缩放",
            _ => "滚轮上下滚 · 左键拖动带惯性 · Ctrl+滚轮缩放 · 目录 / 搜索点顶部",
        };
    }

    private void UpdateEmptyStatus()
    {
        var vm = Vm;
        if (vm is null) return;

        var show = !vm.HasDocument
                   && !string.IsNullOrWhiteSpace(vm.StatusText)
                   && vm.StatusText != "就绪";

        EmptyStatusText.Text = show ? vm.StatusText : "";
        EmptyStatusText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// 状态栏变成错误文案时，在阅读区底部弹一条提示（几秒后自动消失）。
    /// 打开 PDF 失败 / 某页渲染失败都走这里 —— 用户不用去别处找原因。
    /// </summary>
    private void MaybeShowStatusError()
    {
        var vm = Vm;
        if (vm is null) return;

        var status = vm.StatusText ?? "";
        if (status == _lastStatusText) return;
        _lastStatusText = status;

        if (IsErrorStatus(status)) ShowErrorToast(status);
    }

    private static bool IsErrorStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status) || status == "就绪") return false;
        // 成功文案都以「已打开」开头；其余带这些关键词的都当错误提示
        if (status.StartsWith("已打开", StringComparison.Ordinal)) return false;
        return status.StartsWith("PDF 打不开", StringComparison.Ordinal)
               || status.StartsWith("文件不存在", StringComparison.Ordinal)
               || status.StartsWith("没有权限", StringComparison.Ordinal)
               || status.StartsWith("这个 PDF", StringComparison.Ordinal)
               || status.StartsWith("文件路径", StringComparison.Ordinal)
               || status.StartsWith("演示 PDF", StringComparison.Ordinal)
               || status.Contains("失败", StringComparison.Ordinal);
    }

    private void ShowErrorToast(string text)
    {
        ErrorToastText.Text = text;
        ErrorToast.Visibility = Visibility.Visible;

        if (_errorToastTimer is null)
        {
            _errorToastTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(5),
            };
            _errorToastTimer.Tick += (_, _) =>
            {
                _errorToastTimer?.Stop();
                ErrorToast.Visibility = Visibility.Collapsed;
            };
        }

        _errorToastTimer.Stop();
        _errorToastTimer.Start();
    }

    /// <summary>页码条显隐：既有文档、又没在设置里关掉「显示底部页码」才显示。</summary>
    private void UpdatePageIndicatorVisibility()
    {
        var vm = Vm;
        PageIndicatorPanel.Visibility = vm?.HasDocument == true && vm.ShowPageIndicator
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void OnShowPageIndicatorClick(object sender, RoutedEventArgs e) => UpdateModeChrome();

    private void UpdatePageIndicator()
    {
        UpdateQuickScrollBar();
        var vm = Vm;
        var count = vm?.PageCount ?? 0;
        if (vm?.HasDocument != true || count == 0)
        {
            PageIndicatorPanel.Visibility = Visibility.Collapsed;
            PageIndicatorText.Text = "";
            ToolbarPageText.Text = "";
            return;
        }

        UpdatePageIndicatorVisibility();

        if (_spreadActive)
        {
            var (left, right) = PdfSpreadLayout.VisiblePages(_spreadStart, count);
            PageIndicatorText.Text = (left, right) switch
            {
                ({ } l, { } r) => $"第 {l + 1}–{r + 1} 页 / 共 {count} 页",
                ({ } l, null) => $"第 {l + 1} 页 / 共 {count} 页",
                _ => $"共 {count} 页",
            };
            ToolbarPageText.Text = PageIndicatorText.Text;

            var currentStart = PdfSpreadLayout.NormalizeStart(_spreadStart, count);
            UpdatePageJumpTooltip(currentStart);
            Vm?.NoteReadingPosition(currentStart, PdfSpreadLayout.ProgressRatio(currentStart, count));
            return;
        }

        if (_layout is null || _layout.IsEmpty)
        {
            PageIndicatorText.Text = $"共 {count} 页";
            ToolbarPageText.Text = PageIndicatorText.Text;
            return;
        }

        var page = PdfContinuousLayout.PageIndexAtOffset(_layout, _builtMode, GetReadingOffset());
        PageIndicatorText.Text = $"第 {page + 1} / {count} 页";
        ToolbarPageText.Text = PageIndicatorText.Text;
        UpdatePageJumpTooltip(page);
        Vm?.NoteReadingPosition(page, PdfContinuousLayout.RatioOf(GetReadingOffset(), MaximumOffset));
    }

    /// <summary>跳页输入框的可用状态（没打开 PDF 时禁用并清空）。</summary>
    private void UpdatePageJumpChrome()
    {
        if (PageJumpBox is null) return;

        var hasDocument = Vm?.HasDocument == true;
        PageJumpBox.IsEnabled = hasDocument;
        PageJumpButton.IsEnabled = hasDocument;
        if (!hasDocument) PageJumpBox.Clear();
    }

    /// <summary>跳页输入框的悬停提示带上总页数 / 当前页（不用额外占界面位置）。</summary>
    private void UpdatePageJumpTooltip(int currentPageIndex)
    {
        if (PageJumpBox is null) return;

        var count = Vm?.PageCount ?? 0;
        PageJumpBox.ToolTip = count > 0
            ? $"输入页码后回车跳到该页（1 ~ {count}）；当前第 {Math.Clamp(currentPageIndex + 1, 1, count)} 页"
            : "输入页码后回车跳到该页";
    }

    private void OnPageJumpBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            TryJumpToPageInput();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            PageJumpBox.Clear();
            Keyboard.ClearFocus();
        }
    }

    private void OnPageJumpClick(object sender, RoutedEventArgs e) => TryJumpToPageInput();

    /// <summary>读「跳页」输入框 → 校验页码 → 跳到对应页；非法页码弹提示并把输入框全选。</summary>
    private void TryJumpToPageInput()
    {
        var vm = Vm;
        if (vm?.HasDocument != true) return;

        if (!vm.TryParsePageNumber(PageJumpBox.Text, out var pageIndex))
        {
            ShowErrorToast($"页码要填 1 ~ {vm.PageCount} 之间的整数");
            PageJumpBox.SelectAll();
            PageJumpBox.Focus();
            return;
        }

        JumpToPage(pageIndex);
        PageJumpBox.Clear();
        Keyboard.ClearFocus();
    }

    private void UpdateProgress()
    {
        if (ReadingProgressFill is null) return;

        var ratio = _spreadActive
            ? PdfSpreadLayout.ProgressRatio(_spreadStart, Vm?.PageCount ?? 0)
            : PdfContinuousLayout.RatioOf(GetReadingOffset(), MaximumOffset);

        ReadingProgressFill.HorizontalAlignment = HorizontalAlignment.Left;
        ReadingProgressFill.Width = Math.Clamp(ratio, 0, 1) * Math.Max(0, ViewportGrid.ActualWidth);

        UpdateQuickScrollBar();
    }

    /// <summary>右侧快速浏览滚动条：值 0 ~ 1000 映射整篇阅读进度（连续模式按偏移比例，双页按屏序号）。</summary>
    private void UpdateQuickScrollBar()
    {
        if (QuickScrollBar is null) return;

        var vm = Vm;
        if (vm?.HasDocument != true || vm.PageCount == 0)
        {
            QuickScrollBar.Visibility = Visibility.Collapsed;
            return;
        }

        QuickScrollBar.Visibility = Visibility.Visible;
        var ratio = _spreadActive
            ? PdfSpreadLayout.ProgressRatio(_spreadStart, vm.PageCount)
            : PdfContinuousLayout.RatioOf(GetReadingOffset(), MaximumOffset);

        _syncingQuickScroll = true;
        QuickScrollBar.Value = Math.Clamp(ratio, 0, 1) * 1000;
        _syncingQuickScroll = false;
    }

    /// <summary>拖右侧滚动条 / 点轨道：按比例快速跳到对应阅读位置。</summary>
    private void OnQuickScrollBarValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingQuickScroll || Vm is not { } vm || !vm.HasDocument || vm.PageCount == 0) return;

        var ratio = Math.Clamp(e.NewValue / 1000.0, 0, 1);
        if (_spreadActive)
        {
            JumpToPage((int)Math.Round(ratio * Math.Max(0, vm.PageCount - 1)));
            return;
        }

        SetReadingOffset(PdfContinuousLayout.OffsetForRatio(ratio, MaximumOffset));
    }

    // ---------------------------------------------------------------- 通用小工具

    /// <summary>造一个「页占位 + Image」的界面对象，并摆到 Canvas 上。</summary>
    private PageHost CreatePageHost(int pageIndex, double x, double y, double width, double height)
    {
        var safeWidth = Math.Max(1, width);
        var safeHeight = Math.Max(1, height);

        var placeholder = new TextBlock
        {
            Text = $"第 {pageIndex + 1} 页",
            FontSize = Math.Clamp(Math.Min(safeWidth, safeHeight) / 12, 12, 26),
            Foreground = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var image = new Image
        {
            Stretch = Stretch.Fill,
            Visibility = Visibility.Collapsed,
            SnapsToDevicePixels = true,
        };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        var content = new Grid();
        content.Children.Add(placeholder);
        content.Children.Add(image);

        var border = new Border
        {
            Width = safeWidth,
            Height = safeHeight,
            Background = new SolidColorBrush(Color.FromRgb(0x15, 0x1A, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = content,
            SnapsToDevicePixels = true,
        };

        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);

        return new PageHost
        {
            PageIndex = pageIndex,
            Container = border,
            ImageControl = image,
            Placeholder = placeholder,
        };
    }

    /// <summary>翻页动画：把元素从 fromX 平移到 toX、透明度 from → to，动画结束后落到终值。</summary>
    private static async Task PlaySlideAsync(
        FrameworkElement element, double fromX, double toX, double fromOpacity, double toOpacity, int durationMilliseconds)
    {
        var duration = TimeSpan.FromMilliseconds(durationMilliseconds);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

        var transform = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = transform;
        transform.X = fromX;
        element.Opacity = fromOpacity;

        transform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(fromX, toX, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd });
        element.BeginAnimation(OpacityProperty,
            new DoubleAnimation(fromOpacity, toOpacity, duration) { EasingFunction = easing, FillBehavior = FillBehavior.HoldEnd });

        await Task.Delay(durationMilliseconds);

        transform.BeginAnimation(TranslateTransform.XProperty, null);
        element.BeginAnimation(OpacityProperty, null);
        transform.X = toX;
        element.Opacity = toOpacity;
    }

    /// <summary>事件源是不是「阅读区里的东西」（工具条 / 下拉弹层不算）。</summary>
    private bool IsFromViewport(DependencyObject? source)
    {
        if (source is null) return false;
        if (ReferenceEquals(source, ViewportGrid)) return true;
        return source is Visual && ViewportGrid.IsAncestorOf(source);
    }

    /// <summary>这一下点击是不是落在按钮之类的可点击控件上（翻页按钮的点击不能被拖拽吃掉）。</summary>
    private bool IsOnClickableControl(DependencyObject? source)
    {
        while (source is not null && !ReferenceEquals(source, ViewportGrid))
        {
            if (source is ButtonBase or TextBoxBase or Slider or ComboBox or ScrollBar) return true;
            source = source is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    /// <summary>点击 / 滚轮是不是落在「目录 / 设置」浮层上（浮层里的操作不能带动后面的页面）。</summary>
    private bool IsInsideOverlayPanel(DependencyObject? source)
    {
        while (source is not null && !ReferenceEquals(source, ViewportGrid))
        {
            if (ReferenceEquals(source, OutlinePanel) || ReferenceEquals(source, SettingsPanel)) return true;
            source = source is Visual visual
                ? VisualTreeHelper.GetParent(visual)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private static double NowMilliseconds() => Environment.TickCount64;

    /// <summary>
    /// 开发 / 截图用：<c>YLT_PDF_SCROLL=0~1</c> 在连续模式搭好长带后先滚到指定比例
    /// （核对横向模式 / 长带布局用；不设环境变量时完全是空转）。
    /// </summary>
    private void ApplyDebugScrollHook()
    {
        var text = Environment.GetEnvironmentVariable("YLT_PDF_SCROLL");
        if (string.IsNullOrWhiteSpace(text)) return;
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio)) return;

        SetReadingOffset(PdfContinuousLayout.OffsetForRatio(ratio, MaximumOffset));
    }
}
