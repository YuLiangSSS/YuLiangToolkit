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
    // ---------------------------------------------------------------- 全屏（沉浸阅读）

    /// <summary>全屏时鼠标进入距窗口顶部多少像素，工具条才从上边滑出来（在阅读区中间晃鼠标不会触发）。</summary>
    private const double ToolbarRevealZonePixels = 84;

    /// <summary>鼠标离开工具条底部多少像素后才开始滑回去（留一点缓冲，手抖不会立刻收）。</summary>
    private const double ToolbarLeaveGracePixels = 24;

    /// <summary>全屏工具条现在是不是停在屏幕内（视觉状态；和 VM 的 ControlsVisible 分开，方便做滑动动画）。</summary>
    private bool _toolbarShown;

    /// <summary>鼠标离开顶部 / 工具条后延时收起工具条。</summary>
    private DispatcherTimer? _toolbarAutoHideTimer;

    /// <summary>最近一次鼠标位置（判断是不是还停在顶部热区）。</summary>
    private Point _lastFullscreenPointer;

    /// <summary>是否已经处理过「进入全屏」：视图 Loaded 可能触发多次，重复同步时不能把已滑出的工具条又藏回去。</summary>
    private bool _fullscreenApplied;

    /// <summary>全屏状态变了 → 让外壳去藏 / 恢复标题栏、侧边栏、状态栏并把窗口铺满屏幕。</summary>
    private void OnFullscreenChanged(object? sender, bool on)
    {
        _fullscreenHost?.SetFullscreen(on);
        UpdateModeChrome();

        if (!on)
        {
            _fullscreenApplied = false;
            _idleTimer?.Stop();
            _toolbarAutoHideTimer?.Stop();
            _toolbarShown = false;
            ResetToolbarToWindowed();
            Cursor = null;    // 退出全屏把鼠标指针还回来（不然会一直是“隐藏”状态）
            HideFullscreenHint();
            return;
        }

        if (_fullscreenApplied)
        {
            // 视图重建 / 重复同步：保持当前显隐状态，别把已经滑出来的工具条又藏回去
            if (_toolbarShown) ShowToolbarAnimated();
            else ApplyToolbarHiddenPosition();
            return;
        }

        _fullscreenApplied = true;

        // 进全屏先藏着（鼠标移到顶部才滑出来）；布局后按真实高度重算隐藏位置
        _toolbarShown = false;
        ToolbarBorder.Visibility = Visibility.Visible;
        ToolbarBorder.IsHitTestVisible = false;
        ApplyToolbarHiddenPosition();
        Vm?.HideControls();
        Cursor = null;
        StartIdleTimer();
        ShowFullscreenHint();

        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (Vm?.IsFullscreen == true && !_toolbarShown) ApplyToolbarHiddenPosition();
        }));
    }

    /// <summary>工具条藏起来时整块平移到窗口上方（保留 Visibility，滑动动画才有得动）。</summary>
    private double ToolbarHiddenOffset => Math.Max(ToolbarBorder.ActualHeight, 48) + 24;

    private void ApplyToolbarHiddenPosition()
    {
        ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ToolbarSlideTransform.Y = -ToolbarHiddenOffset;
        ToolbarBorder.IsHitTestVisible = false;
    }

    private void ResetToolbarToWindowed()
    {
        ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ToolbarSlideTransform.Y = 0;
        ToolbarBorder.Visibility = Visibility.Visible;
        ToolbarBorder.IsHitTestVisible = true;
    }

    private void OnToolbarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Vm?.IsFullscreen == true && !_toolbarShown) ApplyToolbarHiddenPosition();
    }

    /// <summary>鼠标移到顶部热区：工具条从上边滑下来（约 180ms）。</summary>
    private void ShowToolbarAnimated()
    {
        if (Vm is not { } vm || !vm.IsFullscreen) return;

        _toolbarAutoHideTimer?.Stop();
        _toolbarShown = true;
        vm.ShowControls();

        ToolbarBorder.Visibility = Visibility.Visible;
        ToolbarBorder.IsHitTestVisible = true;

        ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        var from = ToolbarSlideTransform.Y;
        if (double.IsNaN(from) || from > 0) from = -ToolbarHiddenOffset;

        // 把基准值也放到起点：否则 Show 动画的基准还是 -118，Hide 一清动画就会瞬间掉回去（用户看到“瞬间消失”）
        ToolbarSlideTransform.Y = from;
        var animation = new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        animation.Completed += (_, _) =>
        {
            if (!_toolbarShown) return;
            ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            ToolbarSlideTransform.Y = 0;
        };
        ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, animation);

        Cursor = null;
        StartIdleTimer();
    }

    /// <summary>鼠标离开顶部 / 闲置：工具条向上滑回去（约 160ms）。</summary>
    private void HideToolbarAnimated(bool animate = true)
    {
        if (Vm is not { } vm || !vm.IsFullscreen) return;

        if (_forceShowControlsForScreenshot) return;   // 截图钉住时不收

        _toolbarShown = false;
        vm.HideControls();
        ToolbarBorder.IsHitTestVisible = false;

        // 点过工具条按钮后键盘焦点会留在按钮上；工具条一收，把焦点还给阅读区，
        // 不然下次按空格 / 回车还会去触发那个看不见的按钮。
        if (ToolbarBorder.IsKeyboardFocusWithin && Keyboard.FocusedElement is not TextBox)
        {
            try { Keyboard.ClearFocus(); } catch { /* 焦点清理失败不影响收起 */ }
        }

        var startY = ToolbarSlideTransform.Y;
        if (double.IsNaN(startY) || startY > 0) startY = 0;
        ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ToolbarSlideTransform.Y = startY;   // 保住当前视觉位置，下面从当前位置滑上去

        var target = -ToolbarHiddenOffset;
        if (!animate)
        {
            ToolbarSlideTransform.Y = target;
            return;
        }

        var animation = new DoubleAnimation(startY, target, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        animation.Completed += (_, _) =>
        {
            if (_toolbarShown) return;
            ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, null);
            ToolbarSlideTransform.Y = target;
        };
        ToolbarSlideTransform.BeginAnimation(TranslateTransform.YProperty, animation);
    }

    /// <summary>
    /// 全屏时鼠标移动：只有靠近顶部才滑出工具条；在阅读区中间晃鼠标只让指针显示，不弹工具条。
    /// 工具条已经出来时，离开顶部 / 工具条 650ms 后自动滑回去。
    /// </summary>
    private void HandleFullscreenPointer(MouseEventArgs e)
        => HandleFullscreenPointerAt(e.GetPosition(this));

    /// <summary>按给定窗口内坐标处理「全屏鼠标位置」（抽出来给调试钩子模拟靠近顶部用）。</summary>
    private void HandleFullscreenPointerAt(Point position)
    {
        if (_forceHideControlsForScreenshot || _forceShowControlsForScreenshot) return;
        if (Vm is not { } vm || !vm.IsFullscreen) return;

        Cursor = null;   // 全屏里一动鼠标先把指针亮出来
        _lastFullscreenPointer = position;

        var inTopZone = position.Y <= ToolbarRevealZonePixels;
        var inToolbar = ToolbarBorder.IsMouseOver
                        || (_toolbarShown && position.Y <= ToolbarBorder.ActualHeight + ToolbarLeaveGracePixels);

        if (inTopZone)
        {
            _toolbarAutoHideTimer?.Stop();
            if (!_toolbarShown) ShowToolbarAnimated();
            else StartIdleTimer();
            return;
        }

        if (!_toolbarShown)
        {
            StartIdleTimer();   // 中间晃鼠标：不弹工具条，只让指针显示 / 保持
            return;
        }

        if (inToolbar)
        {
            _toolbarAutoHideTimer?.Stop();
            StartIdleTimer();
            return;
        }

        // 鼠标已经离开顶部 / 工具条（哪怕设置 / 目录面板还开着）：1 秒后自动滑回去
        StartToolbarAutoHideTimer();
    }

    private void StartToolbarAutoHideTimer()
    {
        _toolbarAutoHideTimer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1000),
        };
        if (_toolbarAutoHideTimer.Tag is null)
        {
            _toolbarAutoHideTimer.Tick += OnToolbarAutoHideTick;
            _toolbarAutoHideTimer.Tag = true;
        }

        _toolbarAutoHideTimer.Stop();
        _toolbarAutoHideTimer.Start();
    }

    private void OnToolbarAutoHideTick(object? sender, EventArgs e)
    {
        _toolbarAutoHideTimer?.Stop();
        if (Vm is not { } vm || !vm.IsFullscreen || !_toolbarShown) return;

        if (ToolbarBorder.IsMouseOver || IsToolbarTextInputFocused()
            || _lastFullscreenPointer.Y <= ToolbarRevealZonePixels)
        {
            StartIdleTimer();
            return;
        }

        HideToolbarAnimated();
    }

    /// <summary>鼠标一动 / 键盘需要（Ctrl+F）：把工具条滑出来（不在全屏 / 截图强制收起时是空转）。</summary>
    private void WakeControls()
    {
        if (_forceHideControlsForScreenshot) return;
        if (Vm is not { } vm || !vm.IsFullscreen) return;

        if (!_toolbarShown) ShowToolbarAnimated();
        else StartIdleTimer();
    }

    /// <summary>截图模式：强制收起工具条后忽略鼠标活动（拍“沉浸”那一帧时鼠标可能正好在窗口里）。</summary>
    private bool _forceHideControlsForScreenshot;

    /// <summary>进入全屏时在右下角提示 4 秒「F11 / Esc 退出 · 鼠标移到顶部显示工具条」。</summary>
    private void ShowFullscreenHint()
    {
        if (FullscreenHintPanel is null) return;

        FullscreenHintPanel.Visibility = Visibility.Visible;

        _fullscreenHintTimer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(4),
        };
        if (_fullscreenHintTimer.Tag is null)
        {
            _fullscreenHintTimer.Tick += (_, _) => HideFullscreenHint();
            _fullscreenHintTimer.Tag = true;
        }

        _fullscreenHintTimer.Stop();
        _fullscreenHintTimer.Start();
    }

    private void HideFullscreenHint()
    {
        _fullscreenHintTimer?.Stop();
        if (FullscreenHintPanel is not null) FullscreenHintPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>工具条里的输入框（搜索 / 缩放 / 跳页）正拿着键盘焦点：这时别自动收，免得打字时工具条消失。</summary>
    private bool IsToolbarTextInputFocused()
        => ToolbarBorder.IsKeyboardFocusWithin
           && Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem;

    /// <summary>开始 / 重新开始“鼠标闲置”倒计时（只挂一次 Tick）。</summary>
    private void StartIdleTimer()
    {
        _idleTimer ??= new DispatcherTimer(DispatcherPriority.Background) { Interval = IdleDelay };
        if (_idleTimer.Tag is null)
        {
            _idleTimer.Tick += OnIdleTick;
            _idleTimer.Tag = true;
        }

        _idleTimer.Stop();
        _idleTimer.Start();
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        _idleTimer?.Stop();

        if (Vm is not { } vm || !vm.IsFullscreen) return;

        if (_forceShowControlsForScreenshot)
        {
            Cursor = null;
            StartIdleTimer();
            return;
        }

        // 工具条还露着：鼠标停在上面 / 正在工具条输入框里打字 / 还贴着顶部 → 别收，重新计时
        if (_toolbarShown
            && (ToolbarBorder.IsMouseOver || IsToolbarTextInputFocused()
                || _lastFullscreenPointer.Y <= ToolbarRevealZonePixels))
        {
            StartIdleTimer();
            return;
        }

        if (_toolbarShown) HideToolbarAnimated();
        Cursor = Cursors.None;   // 指针也一起藏起来（沉浸式）
    }

    /// <summary>截图模式：强制让工具条保持滑出（拍“工具条”那一帧，不受鼠标位置影响）。</summary>
    private bool _forceShowControlsForScreenshot;

    /// <summary>截图 / 调试：全屏启动后按 <c>YLT_PDF_CONTROLS</c> 决定工具条露不露（1 = 滑出来，0 = 收起拍“沉浸”帧）。</summary>
    private void ApplyFullscreenDebugHooks()
    {
        if (Vm is not { } vm || !vm.IsFullscreen) return;

        var text = Environment.GetEnvironmentVariable("YLT_PDF_CONTROLS");
        if (text is "0" or "off" or "false" or "no")
        {
            _forceHideControlsForScreenshot = true;
            HideToolbarAnimated(animate: false);
            Cursor = Cursors.None;
            HideFullscreenHint();   // 拍“沉浸”帧时连提示也别露
        }
        else if (text is "1" or "on" or "true")
        {
            _forceShowControlsForScreenshot = true;
            ShowToolbarAnimated();
        }
        else
        {
            ApplyToolbarHiddenPosition();   // 默认进全屏是藏着的：等鼠标移到顶部
        }

        // 调试 / 截图：模拟鼠标在顶部热区 / 阅读区中间，验证「靠近顶部才滑出」
        if (PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_HOVER_TOP")
            || PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_HOVER_MIDDLE"))
        {
            var top = PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_HOVER_TOP");
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                HandleFullscreenPointerAt(top
                    ? new Point(ActualWidth / 2, 4)
                    : new Point(ActualWidth / 2, Math.Max(200, ActualHeight / 2)));
            };
            timer.Start();
        }

        // 调试 / 截图：先模拟靠近顶部滑出，再模拟鼠标移开；验证「离开顶部 1 秒后自动上滑收起」
        if (PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_HOVER_SEQUENCE"))
        {
            HandleFullscreenPointerAt(new Point(ActualWidth / 2, 4));
            if (PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_HOVER_SEQUENCE_FOCUS"))
            {
                // 模拟「点过工具条按钮」：键盘焦点留在工具条里，旧逻辑会因此永远不自动收起
                FullscreenButton.Focus();
            }
            var sequenceTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(100),
            };
            sequenceTimer.Tick += (_, _) =>
            {
                sequenceTimer.Stop();
                HandleFullscreenPointerAt(new Point(ActualWidth / 2, Math.Max(200, ActualHeight / 2)));
            };
            sequenceTimer.Start();
        }
    }

    /// <summary>
    /// 开发 / 截图钩子（不设环境变量时全是空转）：
    /// <c>YLT_PDF_SEARCH=文字</c> 打开后直接搜一次、<c>YLT_PDF_OUTLINE=1</c> 打开目录面板、
    /// <c>YLT_PDF_SETTINGS=1</c> 打开设置面板。
    /// </summary>
    private void ApplyDebugUiHooks()
    {
        var vm = Vm;
        if (vm is null || !vm.HasDocument) return;

        if (PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_OUTLINE")) vm.IsOutlineVisible = true;
        if (PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_SETTINGS")) vm.IsSettingsVisible = true;
        if (PdfReaderViewModel.IsEnvironmentOn("YLT_PDF_RECENT")) vm.IsRecentVisible = true;

        var search = Environment.GetEnvironmentVariable("YLT_PDF_SEARCH");
        if (!string.IsNullOrWhiteSpace(search))
        {
            SearchBox.Text = search.Trim();
            RunSearch(SearchBox.Text, autoJump: true);
        }

        // 截图 / 调试：YLT_PDF_JUMP=4 打开后直接走一次「跳页输入框」跳到第 4 页
        var jump = Environment.GetEnvironmentVariable("YLT_PDF_JUMP");
        if (!string.IsNullOrWhiteSpace(jump))
        {
            PageJumpBox.Text = jump.Trim();
            TryJumpToPageInput();
        }

        // 截图 / 调试：YLT_PDF_WHEEL_SIM=-120 打开后模拟「向下滚一格」，用来核对滚轮惯性
        if (!_wheelSimScheduled && int.TryParse(Environment.GetEnvironmentVariable("YLT_PDF_WHEEL_SIM"), out var wheelSimDelta))
        {
            _wheelSimScheduled = true;
            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                SimulateWheel(wheelSimDelta);
            };
            timer.Start();
        }
    }

    /// <summary>调试 / 截图用：构造一个滚轮事件走正常处理链路（方向 / 惯性 / 页码都会跟着变）。</summary>
    private void SimulateWheel(int delta)
    {
        var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
        {
            RoutedEvent = UIElement.PreviewMouseWheelEvent,
            Source = _spreadActive ? SpreadHost : ContinuousScroll,
        };
        OnPreviewMouseWheel(this, args);
    }

    private async Task RunProgrammaticallyAsync(Func<Task> load)
    {
        _loadingProgrammatically = true;
        try
        {
            await load();
        }
        finally
        {
            _loadingProgrammatically = false;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _unloaded = true;

        if (_hostWindow is not null)
        {
            _hostWindow.PreviewKeyDown -= OnHostPreviewKeyDown;
            _hostWindow.Closing -= OnHostWindowClosing;
            _hostWindow = null;
        }
        _vmForClose = null;

        if (Vm is { } vm)
        {
            // ⚠ 顺序不能反：先 ExitFullscreen（此时还订阅着，事件能传出去让外壳还原窗口），再摘事件。
            // 反过来的话外壳会一直停在“藏了壳”的全屏状态，切到别的页面就没有标题栏了。
            vm.ExitFullscreen();
            vm.FlushReadingPosition(saveNow: true);   // 关窗口 / 切走的最后兜底：记住读到哪
            vm.FullscreenChanged -= OnFullscreenChanged;

            vm.DocumentChanged -= OnDocumentChanged;
            vm.ModeChanged -= OnModeChanged;
            vm.ZoomChanged -= OnZoomChanged;
            vm.LayoutChanged -= OnLayoutChanged;
            vm.TextLayerChanged -= OnTextLayerChanged;
            vm.PdfPicker = null;
        }
        _fullscreenHost = null;

        _idleTimer?.Stop();
        _idleTimer = null;
        _fullscreenHintTimer?.Stop();
        _fullscreenHintTimer = null;
        Cursor = null;

        if (_dragging)
        {
            _dragging = false;
            _dragMoved = false;
            Cursor = null;
            ReleaseMouseCaptureSafely();
        }

        CancelInertia();
        _visibleRefreshTimer?.Stop();
        _visibleRefreshTimer = null;
        _needsVisibleRefresh = false;
        _searchDebounceTimer?.Stop();
        _searchDebounceTimer = null;
        _errorToastTimer?.Stop();
        _errorToastTimer = null;

        ClearContinuousVisuals();
        ClearSpreadVisuals();
        _spreadActive = false;

        PageIndicatorPanel.Visibility = Visibility.Collapsed;
        HintPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>主窗口关闭 / 退出程序时把最后阅读位置立刻写盘（这条路径不一定会走到 View.Unloaded）。</summary>
    private void OnHostWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        => (Vm ?? _vmForClose)?.FlushReadingPosition(saveNow: true);

    private string? PickPdf()
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 PDF 文件",
            Filter = "PDF 文件 (*.pdf)|*.pdf|所有文件 (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false,
        };

        var last = Vm?.Cfg.LastFolder;
        if (!string.IsNullOrWhiteSpace(last) && Directory.Exists(last)) dialog.InitialDirectory = last;
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
