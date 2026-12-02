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
    // ---------------------------------------------------------------- 拖拽 + 惯性

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Vm is not { } vm || !vm.HasDocument || vm.IsBusy) return;
        if (Mouse.Captured is not null && !ReferenceEquals(Mouse.Captured, this)) return;

        var source = (e.OriginalSource ?? e.Source) as DependencyObject;
        if (!IsFromViewport(source) || IsInsideOverlayPanel(source)) return;

        e.Handled = true;

        // Ctrl+滚轮 = 以画面中心缩放（两种模式都生效）
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            AbortInertia();
            if (e.Delta > 0) vm.ZoomInCommand.Execute(null);
            else if (e.Delta < 0) vm.ZoomOutCommand.Execute(null);
            return;
        }

        var step = vm.Cfg.WheelStepEffective;

        if (_spreadActive)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                var beforePan = _spreadPanY;
                SetSpreadPan(_spreadPanX, beforePan + (e.Delta < 0 ? step : -step));
                StartWheelInertia(0, _spreadPanY - beforePan, step);
                return;
            }

            AbortInertia();
            _ = TurnSpreadAsync(forward: e.Delta < 0);
            return;        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            var beforeCross = GetCrossOffset();
            SetCrossOffset(beforeCross + (e.Delta < 0 ? step : -step));
            StartWheelInertia(0, GetCrossOffset() - beforeCross, step);
            return;
        }

        var beforeMain = GetReadingOffset();
        SetReadingOffset(beforeMain + (e.Delta < 0 ? step : -step));
        StartWheelInertia(GetReadingOffset() - beforeMain, 0, step);
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        var vm = Vm;
        if (vm?.HasDocument != true) return;

        // 点 / 拖右侧快速滚动条时绝不接管：滚动条很窄，命中来源可能是它模板里的 Thumb / RepeatButton，
        // 也可能因为窗口边缘 / 鼠标捕获让 OriginalSource 不是 ScrollBar，所以再按坐标兜一道底。
        if (IsPointOverQuickScrollBar(e))
        {
            // 上一次拖动若还残留鼠标捕获，先还回去，否则 ScrollBar 收不到这次点击 / 拖动
            if (ReferenceEquals(Mouse.Captured, this)) ReleaseMouseCaptureSafely();
            AbortInertia();
            return;
        }

        // 别的控件正握着鼠标（ComboBox 下拉弹层 / 输入框选字）时整个都别碰
        if (Mouse.Captured is not null && !ReferenceEquals(Mouse.Captured, this)) return;
        if (e.ChangedButton != MouseButton.Left) return;

        var source = e.OriginalSource as DependencyObject;
        if (!IsFromViewport(source)) return;
        if (IsOnClickableControl(source)) return;   // 翻页按钮的点击不能被拖拽吃掉
        if (IsInsideOverlayPanel(source)) return;   // 目录 / 设置面板上的点击不拖画面

        e.Handled = true;
        BeginDrag(e);
    }

    /// <summary>鼠标按下的位置是不是落在右侧快速滚动条上（按坐标兜底，防止命中来源被模板 / 捕获藏住）。</summary>
    private bool IsPointOverQuickScrollBar(MouseButtonEventArgs e)
    {
        if (QuickScrollBar is null || QuickScrollBar.Visibility != Visibility.Visible) return false;

        var point = e.GetPosition(QuickScrollBar);
        return point.X >= 0 && point.X <= QuickScrollBar.ActualWidth
            && point.Y >= 0 && point.Y <= QuickScrollBar.ActualHeight;
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        HandleFullscreenPointer(e);   // 全屏时只有靠近顶部才滑出工具条（窗口模式里是空转）

        if (!_dragging) return;

        var position = e.GetPosition(this);
        var dx = position.X - _dragStart.X;
        var dy = position.Y - _dragStart.Y;
        if (!_dragMoved && Math.Abs(dx) + Math.Abs(dy) < DragThresholdPixels) return;

        if (!_dragMoved)
        {
            // 第一次真正移动才开始算平均速度：不要把“按下后先停一会儿”的时间算进去
            _dragMoved = true;
            _inertia.Reset();
            var (startMain, startCross) = GetInertiaOffsets();
            _inertia.Note(NowMilliseconds(), startMain, startCross);
        }

        e.Handled = true;

        if (_spreadActive)
        {
            // 双页放大后：内容跟着手走
            SetSpreadPan(_dragStartPanX - dx, _dragStartPanY - dy);
        }
        else
        {
            // 阅读轴沿用原来的方向规则，跨轴按「内容跟着手走」算
            var reading = _dragStartReading + (_horizontal ? -dx : -dy);
            var cross = _dragStartCross + (_horizontal ? -dy : -dx);
            SetReadingOffset(reading);
            SetCrossOffset(cross);
        }

        // 惯性速度用「实际生效的偏移」采样：撞到边界就不动了，松手自然不会在边上滑
        var (mainOffset, crossOffset) = GetInertiaOffsets();
        _inertia.Note(NowMilliseconds(), mainOffset, crossOffset);
    }

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !_dragging) return;

        var moved = _dragMoved;
        var (mainVelocity, crossVelocity) = moved ? _inertia.ComputeDragVelocity(NowMilliseconds()) : (0.0, 0.0);
        EndDrag();

        if (moved)
        {
            e.Handled = true;
            StartInertia(mainVelocity, crossVelocity);
        }
        else
        {
            AbortInertia();   // 只是点了一下：把残余速度扔掉，别继续滑
        }
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_releasingMouse) return;
        if (!_dragging) return;

        _dragging = false;
        _dragMoved = false;
        Cursor = null;
    }

    private void BeginDrag(MouseButtonEventArgs e)
    {
        // 连续甩动越滑越快：先把残余速度接过来（惯性设置开着才叠加），再停掉当前惯性
        var accumulate = Vm?.Cfg.InertiaEnabled == true;
        _carriedMainVelocity = accumulate ? _inertiaMainVelocity : 0;
        _carriedCrossVelocity = accumulate ? _inertiaCrossVelocity : 0;
        CancelInertia();

        _dragging = true;
        _dragMoved = false;
        _dragStart = e.GetPosition(this);
        _dragStartReading = GetReadingOffset();
        _dragStartCross = GetCrossOffset();
        _dragStartPanX = _spreadPanX;
        _dragStartPanY = _spreadPanY;
        _inertia.Reset();
        var (mainOffset, crossOffset) = GetInertiaOffsets();
        _inertia.Note(NowMilliseconds(), mainOffset, crossOffset);

        Cursor = Cursors.SizeAll;
        CaptureMouse();
    }

    private void EndDrag()
    {
        _dragging = false;
        _dragMoved = false;
        Cursor = null;
        ReleaseMouseCaptureSafely();
    }

    private void ReleaseMouseCaptureSafely()
    {
        if (!IsMouseCaptured) return;
        _releasingMouse = true;
        try { ReleaseMouseCapture(); }
        finally { _releasingMouse = false; }
    }

    private void StartInertia(double sampleMainVelocity, double sampleCrossVelocity)
    {
        if (Vm is not { } vm || !vm.Cfg.InertiaEnabled)
        {
            AbortInertia();
            return;
        }

        // ⚠ 先看**本次拖动**算出来的平均速度够不够快；不够快就直接取消（不拿上一段惯性速度兜底），
        // 这样「原地轻点一下 / 只挪一两像素再松开」不会继承残余速度继续滑。
        if (!_inertia.IsFastEnough(sampleMainVelocity, sampleCrossVelocity))
        {
            AbortInertia();
            return;
        }

        var (mainVelocity, crossVelocity) = PdfInertia.Combine(
            sampleMainVelocity, sampleCrossVelocity,
            _carriedMainVelocity, _carriedCrossVelocity,
            accumulate: true, PdfInertia.DefaultMaxSpeed);
        _carriedMainVelocity = 0;
        _carriedCrossVelocity = 0;

        if (!_inertia.IsFastEnough(mainVelocity, crossVelocity)) return;

        _inertiaMainVelocity = mainVelocity;
        _inertiaCrossVelocity = crossVelocity;

        StartInertiaTimer();
    }

    /// <summary>
    /// 滚轮惯性：滚一格后用滚轮步长算初速度继续滑一段（和拖动惯性分开，设置里可关）。
    /// <paramref name="appliedMain"/> / <paramref name="appliedCross"/> 是这一格**实际**走掉的偏移
    /// （撞到边界可能不足一格甚至为 0），方向直接取它的符号，横向 / 反向阅读模式也不会滑反。
    /// </summary>
    private void StartWheelInertia(double appliedMain, double appliedCross, double stepPixels)
    {
        if (Vm is not { } vm || !vm.Cfg.WheelInertiaEnabled) return;
        if (Math.Abs(appliedMain) < 0.01 && Math.Abs(appliedCross) < 0.01) return;   // 已经在头 / 尾了

        // 滚轮惯性**累加**：连续快滚时在当前速度上继续加，越滚越快；反向滚会先减速 / 反向。
        var (mainVelocity, crossVelocity) = PdfInertia.AccumulateWheel(
            _inertiaMainVelocity, _inertiaCrossVelocity, appliedMain, appliedCross, stepPixels);
        _inertiaMainVelocity = mainVelocity;
        _inertiaCrossVelocity = crossVelocity;

        if (!_inertia.IsFastEnough(_inertiaMainVelocity, _inertiaCrossVelocity)) return;

        StartInertiaTimer();
    }

    /// <summary>启动 / 重启惯性动画（拖动松手与滚轮惯性共用同一套定时器与衰减逻辑）。</summary>
    private void StartInertiaTimer()
    {
        _inertiaTimer ??= new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(16),
        };
        if (_inertiaTimer.Tag is null)
        {
            _inertiaTimer.Tick += OnInertiaTick;
            _inertiaTimer.Tag = true;
        }

        _inertiaLastTimestamp = Stopwatch.GetTimestamp();
        _inertiaTimer.Start();
    }

    private void OnInertiaTick(object? sender, EventArgs e)
    {
        if ((!_spreadActive && _layout is null) || (_spreadActive && _spreadContentWidth <= 0))
        {
            CancelInertia();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var elapsed = (now - _inertiaLastTimestamp) * 1000.0 / Stopwatch.Frequency;
        _inertiaLastTimestamp = now;
        if (elapsed <= 0 || elapsed > 100) elapsed = 16.0;   // 掉帧 / 休眠回来：别一下跳很远

        var (main, cross) = _inertia.Decay(_inertiaMainVelocity, _inertiaCrossVelocity, elapsed);

        var (beforeMain, beforeCross) = GetInertiaOffsets();
        var targetMain = beforeMain + main * elapsed;
        var targetCross = beforeCross + cross * elapsed;

        ApplyInertiaOffsets(targetMain, targetCross);

        var (afterMain, afterCross) = GetInertiaOffsets();
        // 撞到边界（请求了但实际没动）就把这一轴速度清掉，别在边上“嗡嗡”震
        if (Math.Abs(afterMain - targetMain) > 0.5) main = 0;
        if (Math.Abs(afterCross - targetCross) > 0.5) cross = 0;

        _inertiaMainVelocity = main;
        _inertiaCrossVelocity = cross;

        if (!_inertia.IsFastEnough(main, cross)) CancelInertia();
    }

    /// <summary>停下惯性动画（保留「残余速度」，下一次拖拽还能叠加）。</summary>
    private void CancelInertia()
    {
        _inertiaTimer?.Stop();
        _inertiaMainVelocity = 0;
        _inertiaCrossVelocity = 0;
    }

    /// <summary>彻底停下惯性：动画 + 残余速度一起清掉（滚轮 / 换模式 / 切工具时用）。</summary>
    private void AbortInertia()
    {
        CancelInertia();
        _carriedMainVelocity = 0;
        _carriedCrossVelocity = 0;
    }

    /// <summary>惯性采样 / 施加用的「当前偏移」：连续模式是两个轴，双页模式是平移。</summary>
    private (double Main, double Cross) GetInertiaOffsets()
        => _spreadActive ? (_spreadPanX, _spreadPanY) : (GetReadingOffset(), GetCrossOffset());

    private void ApplyInertiaOffsets(double main, double cross)
    {
        if (_spreadActive) SetSpreadPan(main, cross);
        else
        {
            SetReadingOffset(main);
            SetCrossOffset(cross);
        }
    }

    // ---------------------------------------------------------------- 文字搜索

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => ScheduleSearch();

    private void ScheduleSearch()
    {
        var query = SearchBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            ClearSearch(clearText: false);
            return;
        }

        _pendingSearchQuery = query;

        if (_searchDebounceTimer is null)
        {
            _searchDebounceTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(SearchDebounceMilliseconds),
            };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer?.Stop();
                var pending = _pendingSearchQuery;
                _pendingSearchQuery = null;
                if (!string.IsNullOrEmpty(pending)) RunSearch(pending, autoJump: false);
            };
        }

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    private void OnSearchBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var forward = (Keyboard.Modifiers & ModifierKeys.Shift) != ModifierKeys.Shift;
            RunSearch(SearchBox.Text.Trim(), autoJump: true, forward: forward);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ClearSearch(clearText: true);
            Keyboard.ClearFocus();
        }
    }

    /// <summary>跑一次搜索；<paramref name="autoJump"/> = 搜完直接跳到第一个 / 最后一个命中。</summary>
    private void RunSearch(string query, bool autoJump, bool forward = true)
    {
        _pendingSearchQuery = null;

        var vm = Vm;
        if (vm is null || !vm.HasDocument)
        {
            _searchHits = Array.Empty<PdfSearchHit>();
            _searchIndex = -1;
            UpdateSearchChrome();
            return;
        }

        query = query.Trim();
        if (query.Length == 0)
        {
            _searchHits = Array.Empty<PdfSearchHit>();
            _searchIndex = -1;
            UpdateSearchChrome();
            return;
        }

        if (vm.TextLayer is null)
        {
            _searchHits = Array.Empty<PdfSearchHit>();
            _searchIndex = -1;
            if (vm.IsTextLayerLoading) _pendingSearchQuery = query;   // 提取完自动再搜
            UpdateSearchChrome();
            return;
        }

        _searchHits = vm.Search(query);
        _searchIndex = _searchHits.Count == 0 ? -1 : (forward ? 0 : _searchHits.Count - 1);
        UpdateSearchChrome();

        if (autoJump && _searchIndex >= 0) JumpToHit(_searchIndex);
    }

    private void OnSearchNextClick(object sender, RoutedEventArgs e) => StepSearch(1);

    private void OnSearchPrevClick(object sender, RoutedEventArgs e) => StepSearch(-1);

    private void StepSearch(int delta)
    {
        if (_searchHits.Count == 0)
        {
            RunSearch(SearchBox.Text.Trim(), autoJump: true, forward: delta >= 0);
            return;
        }

        var count = _searchHits.Count;
        _searchIndex = ((_searchIndex + delta) % count + count) % count;
        UpdateSearchChrome();
        JumpToHit(_searchIndex);
    }

    private void JumpToHit(int index)
    {
        if (index < 0 || index >= _searchHits.Count) return;
        JumpToPage(_searchHits[index].PageIndex);
        UpdateSearchChrome();
    }

    private void OnSearchClearClick(object sender, RoutedEventArgs e) => ClearSearch(clearText: true);

    private void ClearSearch(bool clearText)
    {
        _searchHits = Array.Empty<PdfSearchHit>();
        _searchIndex = -1;
        if (clearText) SearchBox.Text = "";
        UpdateSearchChrome();
    }

    private void UpdateSearchChrome()
    {
        if (SearchBox is null) return;

        var vm = Vm;
        var hasDocument = vm?.HasDocument == true;
        SearchBox.IsEnabled = hasDocument;
        SearchPrevButton.IsEnabled = hasDocument && _searchHits.Count > 0;
        SearchNextButton.IsEnabled = hasDocument && _searchHits.Count > 0;
        SearchClearButton.IsEnabled = hasDocument
                                       && (SearchBox.Text.Length > 0 || _searchHits.Count > 0);

        if (!hasDocument)
        {
            SearchCountText.Text = "";
            return;
        }

        var query = SearchBox.Text.Trim();
        if (_searchHits.Count > 0)
        {
            SearchCountText.Text = $"{_searchIndex + 1} / {_searchHits.Count} 处";
            return;
        }

        if (query.Length == 0)
        {
            SearchCountText.Text = vm?.IsTextLayerLoading == true ? "提取文字…" : "";
            return;
        }

        SearchCountText.Text = vm?.IsTextLayerLoading == true
            ? "正在提取文字…"
            : vm?.TextLayer is null || !vm.TextLayer.HasText
                ? "无可搜索文字"
                : "没有找到";
    }

    /// <summary>跳到指定页（连续模式滚到该页开头；双页模式翻到该页所在的一屏）。</summary>
    private void JumpToPage(int pageIndex)
    {
        var vm = Vm;
        if (vm?.Session is not { } session) return;

        var page = Math.Clamp(pageIndex, 0, session.PageCount - 1);

        if (_spreadActive)
        {
            _spreadStart = PdfSpreadLayout.StartForPage(page, session.PageCount);
            _pendingSpreadForward = null;
            _ = ShowSpreadAsync();
            return;
        }

        if (_layout is null) return;

        SetReadingOffset(PdfContinuousLayout.OffsetOfPage(_layout, _builtMode, page));
        SetCrossOffset(0);
    }

    // ---------------------------------------------------------------- 目录 / 设置面板

    private void UpdateOutlineChrome()
    {
        if (OutlineEmptyText is null) return;

        var vm = Vm;
        var hasOutline = vm?.HasOutline == true;
        OutlineEmptyText.Visibility = hasOutline ? Visibility.Collapsed : Visibility.Visible;
        OutlineEmptyText.Text = vm is null
            ? ""
            : vm.IsTextLayerLoading
                ? "正在读取目录…"
                : (!string.IsNullOrWhiteSpace(vm.TextLayerStatusText)
                    ? vm.TextLayerStatusText
                    : "这个 PDF 没有书签目录。");
    }

    private void UpdateTextLayerHint()
    {
        if (TextLayerHintText is null) return;

        var vm = Vm;
        TextLayerHintText.Text = vm?.HasDocument != true
            ? ""
            : vm.IsTextLayerLoading
                ? "正在提取文字与目录…"
                : vm.TextLayer is null
                    ? "文字层不可用"
                    : !vm.TextLayer.HasText
                        ? "这个 PDF 没有可搜索的文字"
                        : vm.HasOutline
                            ? $"目录 {vm.OutlineEntries.Count} 项 · Ctrl+F 搜索"
                            : "Ctrl+F 搜索文字";
    }

    private void OnOutlineItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int pageIndex }) JumpToPage(pageIndex);
    }

    private void OnCloseOutlineClick(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.IsOutlineVisible = false;
    }

    private void OnCloseSettingsClick(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) vm.IsSettingsVisible = false;
    }

    // ---------------------------------------------------------------- 键盘

    private void OnHostPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;

        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            e.Handled = true;
            vm.OpenPdfCommand.Execute(null);
            return;
        }

        // Ctrl+F：聚焦搜索框（正在输入框里也允许，方便再按一次全选）
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            e.Handled = true;
            WakeControls();   // 全屏时工具条可能藏着：Ctrl+F 先把它滑出来再聚焦搜索框
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }

        // F11：全屏 / 退出全屏（没打开 PDF 也能切，壳不会藏）
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.F11)
        {
            e.Handled = true;
            vm.ToggleFullscreen();
            return;
        }

        if (!vm.HasDocument || vm.IsBusy) return;

        // Esc：关搜索 → 关目录 / 设置面板 → 退出全屏
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Escape)
        {
            if (SearchBox.IsKeyboardFocusWithin)
            {
                ClearSearch(clearText: true);
                Keyboard.ClearFocus();
                e.Handled = true;
                return;
            }
            if (vm.IsRecentVisible)
            {
                vm.IsRecentVisible = false;
                e.Handled = true;
                return;
            }
            if (vm.IsOutlineVisible || vm.IsSettingsVisible)
            {
                vm.IsOutlineVisible = false;
                vm.IsSettingsVisible = false;
                e.Handled = true;
                return;
            }
            if (vm.IsFullscreen)
            {
                e.Handled = true;
                vm.ToggleFullscreen();
                return;
            }
        }

        // 正在输入框 / 下拉框里时别抢键
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem or ListBox or ListBoxItem
            or Slider or CheckBox or RadioButton) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;

        if (_spreadActive)
        {
            switch (e.Key)
            {
                case Key.Left:
                case Key.PageUp:
                    e.Handled = true;
                    _ = TurnSpreadAsync(forward: false);
                    return;

                case Key.Right:
                case Key.PageDown:
                case Key.Space:
                    e.Handled = true;
                    _ = TurnSpreadAsync(forward: true);
                    return;

                case Key.Home:
                    e.Handled = true;
                    GoToSpreadStart(0);
                    return;

                case Key.End:
                    e.Handled = true;
                    GoToSpreadStart(PdfSpreadLayout.LastStartIndex(vm.PageCount));
                    return;
            }
            return;
        }

        var smallStep = vm.Cfg.WheelStepEffective;
        var bigStep = Math.Max(smallStep, ReadingViewportLength * 0.9);

        switch (e.Key)
        {
            case Key.Up:
            case Key.Left:
                e.Handled = true;
                SetReadingOffset(GetReadingOffset() - smallStep);
                break;

            case Key.Down:
            case Key.Right:
                e.Handled = true;
                SetReadingOffset(GetReadingOffset() + smallStep);
                break;

            case Key.PageUp:
                e.Handled = true;
                SetReadingOffset(GetReadingOffset() - bigStep);
                break;

            case Key.PageDown:
            case Key.Space:
                e.Handled = true;
                SetReadingOffset(GetReadingOffset() + bigStep);
                break;

            case Key.Home:
                e.Handled = true;
                SetReadingOffset(0);
                break;

            case Key.End:
                e.Handled = true;
                SetReadingOffset(MaximumOffset);
                break;
        }
    }

    /// <summary>缩放输入框：回车立刻生效并离开焦点；Esc 还原成当前值。</summary>
    private void OnZoomBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            ZoomBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            Keyboard.ClearFocus();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ZoomBox.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();   // 还原显示
            Keyboard.ClearFocus();
        }
    }
}
