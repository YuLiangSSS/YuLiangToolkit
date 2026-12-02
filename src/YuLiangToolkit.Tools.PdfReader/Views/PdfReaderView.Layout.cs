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
    // ---------------------------------------------------------------- 拖入打开（从资源管理器拖 .pdf 进工具页）

    /// <summary>
    /// 拖动经过工具页：有能打开的 <c>.pdf</c> 才显示「复制」光标，否则显示禁止（判断在 ViewModel 里，
    /// 自检可以直接断言 <c>CanAcceptDrop</c>）。
    /// </summary>
    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = TryGetDroppedPdf(e) is null ? DragDropEffects.None : DragDropEffects.Copy;
    }

    /// <summary>
    /// 在工具页松开拖放：第一个 <c>.pdf</c> 交给 ViewModel 打开（拖多个文件时只取第一个，其余忽略）。
    /// 一个 <c>.pdf</c> 都没有时也交给 VM，让它按「不支持」在状态栏给提示，绝不错开别的文件。
    /// </summary>
    private void OnFileDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Vm is not { } vm) return;

        try
        {
            if (TryGetDroppedPdf(e) is { } pdf)
            {
                vm.OpenDroppedPath(pdf);
                return;
            }

            if (TryGetFirstDroppedPath(e) is { } first) vm.OpenDroppedPath(first);
        }
        catch (Exception ex)
        {
            // 拖放回调由原生 OLE 直接调用，这里抛出去会把整个程序带崩
            vm.StatusText = $"用 PDF 阅读器打开失败：{ex.Message}";
        }
    }

    /// <summary>拖放数据里第一个能打开的 <c>.pdf</c>（用 ViewModel 的统一判断，便于自检）。</summary>
    private string? TryGetDroppedPdf(DragEventArgs e)
        => Vm is { } vm ? TryGetDroppedPaths(e).FirstOrDefault(path => vm.CanAcceptDrop(path)) : null;

    /// <summary>拖放数据里第一个路径（用来在「一个 .pdf 都没有」时给状态栏提示）。</summary>
    private static string? TryGetFirstDroppedPath(DragEventArgs e)
        => TryGetDroppedPaths(e).FirstOrDefault();

    /// <summary>拖放数据里的文件路径列表（不是文件拖放就返回空数组）。</summary>
    private static string[] TryGetDroppedPaths(DragEventArgs e)
        => e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? paths
            : Array.Empty<string>();

    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        UpdateModeChrome();
        UpdateEmptyStatus();
        UpdateSearchChrome();
        UpdateOutlineChrome();
        UpdateTextLayerHint();
        MaybeShowStatusError();

        var vm = Vm;
        if (vm?.HasDocument != true)
        {
            CancelInertia();
            ClearContinuousVisuals();
            ClearSpreadVisuals();
            _spreadActive = false;
            _builtSession = null;
            ClearSearch(clearText: false);
            return;
        }

        // 程序自己加载（演示 / 环境变量 / 双击启动）由 OnLoaded 负责搭界面，避免重复重建
        if (_loadingProgrammatically) return;

        // 打开新 PDF 失败时 _session 还是原来那份：状态文案弹提示就行，别把阅读位置重置回第一页
        if (ReferenceEquals(vm.Session, _builtSession)) return;

        _ = BuildAsync(keepPage: false);
    }

    private void OnModeChanged(object? sender, EventArgs e)
    {
        UpdateModeChrome();
        if (Vm?.HasDocument == true) _ = BuildAsync(keepPage: true);
    }

    private void OnZoomChanged(object? sender, EventArgs e)
    {
        UpdateModeChrome();
        if (Vm?.HasDocument == true) _ = RebuildKeepingCenterAsync();
    }

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        // 双页间距 / 连续页间距都会触发：双页只重排双页画面，连续模式按当前页重建长带
        if (Vm?.HasDocument == true)
        {
            if (_spreadActive) _ = RebuildSpreadKeepingCenterAsync();
            else _ = BuildAsync(keepPage: true);
        }
    }

    private void OnTextLayerChanged(object? sender, EventArgs e)
    {
        UpdateOutlineChrome();
        UpdateTextLayerHint();
        UpdateSearchChrome();

        // 提取期间用户已经输入了搜索词：提取完自动跑一次并跳到第一个命中
        if (_pendingSearchQuery is { } query)
        {
            _pendingSearchQuery = null;
            RunSearch(query, autoJump: true);
        }
    }

    // ---------------------------------------------------------------- 建视图（连续 / 双页统一切换）

    private async Task BuildAsync(bool keepPage)
    {
        if (_building)
        {
            _buildQueued = true;
            _buildQueuedKeepPage |= keepPage;
            return;
        }

        _building = true;
        try
        {
            var vm = Vm;
            if (vm?.Session is not { } session)
            {
                _builtSession = null;
                ClearContinuousVisuals();
                ClearSpreadVisuals();
                _spreadActive = false;
                UpdateModeChrome();
                return;
            }

            // 换模式时停在当前页；打开新 PDF 时：截图定位页（环境变量）> 上次阅读位置 > 第一页
            PdfReadingPosition? restore = null;
            int targetPage;
            if (keepPage)
            {
                targetPage = CurrentPageIndex();
                if (_restoreOnViewLoad is { } viewRestore)
                {
                    restore = viewRestore;
                    targetPage = viewRestore.PageIndex;
                }
            }
            else
            {
                var pendingPage = vm.ConsumePendingPageIndex();
                if (pendingPage is null) restore = vm.ConsumeRestorePosition();
                targetPage = pendingPage ?? restore?.PageIndex ?? 0;
            }

            if (PdfReadModes.IsSpread(vm.CurrentReadMode))
            {
                CancelInertia();
                if (_dragging) EndDrag();
                ClearContinuousVisuals();
                _spreadActive = true;
                _spreadStart = PdfSpreadLayout.StartForPage(targetPage, session.PageCount);
                ContinuousScroll.Visibility = Visibility.Collapsed;
                SpreadHost.Visibility = Visibility.Visible;
                await ShowSpreadAsync();
            }
            else
            {
                ClearSpreadVisuals();
                _spreadActive = false;
                SpreadHost.Visibility = Visibility.Collapsed;
                ContinuousScroll.Visibility = Visibility.Visible;
                var restoreRatio = restore is { } stored && stored.ModeEffective == vm.CurrentReadMode
                    ? stored.ReadingRatio
                    : (double?)null;
                await BuildContinuousAsync(targetPage, restoreReadingRatio: restoreRatio);
            }

            _builtSession = session;
            UpdateModeChrome();
            UpdatePageIndicator();
            UpdateProgress();
            UpdateTextLayerHint();
        }
        finally
        {
            _building = false;
            if (_buildQueued)
            {
                _buildQueued = false;
                var keep = _buildQueuedKeepPage;
                _buildQueuedKeepPage = false;
                _ = BuildAsync(keep);
            }
        }
    }

    /// <summary>当前阅读位置对应的页号（换阅读方式 / 窗口缩放时尽量停在这一页）。</summary>
    private int CurrentPageIndex()
    {
        var vm = Vm;
        if (vm?.Session is not { } session || session.PageCount == 0) return 0;

        if (_spreadActive) return _spreadStart;
        if (_layout is null || _layout.IsEmpty) return 0;

        return PdfContinuousLayout.PageIndexAtOffset(_layout, _builtMode, GetReadingOffset());
    }

    // ---------------------------------------------------------------- 连续滚动：排版 / 渲染

    private async Task BuildContinuousAsync(
        int targetPage,
        (double Main, double Cross)? center = null,
        double? restoreReadingRatio = null)
    {
        var vm = Vm;
        if (vm?.Session is not { } session)
        {
            ClearContinuousVisuals();
            return;
        }

        var width = ViewportGrid.ActualWidth;
        var height = ViewportGrid.ActualHeight;
        if (width <= 1 || height <= 1) return;   // 视口还没量出来：等 SizeChanged 再来

        CancelInertia();
        if (_dragging) EndDrag();

        ClearContinuousVisuals();
        var generation = _generation;

        _spreadActive = false;
        _builtMode = vm.CurrentReadMode;
        _horizontal = PdfReadModes.IsHorizontal(_builtMode);

        _layout = PdfContinuousLayout.Compute(
            _builtMode,
            session.Pages,
            width,
            height,
            vm.Cfg.PageGapEffective,
            PdfReaderConfig.SideMarginPixels,
            vm.Cfg.ZoomScale);

        PageCanvas.Width = _layout.ContentWidth;
        PageCanvas.Height = _layout.ContentHeight;
        ContinuousScroll.UpdateLayout();

        if (center is { } viewCenter)
        {
            ApplyViewportCenter(viewCenter.Main, viewCenter.Cross);
        }
        else if (restoreReadingRatio is { } storedRatio)
        {
            // 上次也是连续滚动：按整体阅读比例恢复（比只回到页开头更接近离开时的位置）
            SetReadingOffset(PdfContinuousLayout.OffsetForRatio(storedRatio, MaximumOffset));
            SetCrossOffset(0);
        }
        else
        {
            SetReadingOffset(PdfContinuousLayout.OffsetOfPage(_layout, _builtMode, targetPage));
            SetCrossOffset(0);
        }

        await Dispatcher.Yield(DispatcherPriority.Loaded);
        if (generation != _generation || _layout is null) return;

        RefreshVisiblePages(force: true);
        ApplyDebugScrollHook();
        UpdatePageIndicator();
        UpdateProgress();
    }

    private void ClearContinuousVisuals()
    {
        _generation++;

        foreach (var host in _pageHosts.Values)
        {
            host.ImageControl.Source = null;
            host.Loaded = false;
        }
        _pageHosts.Clear();
        PageCanvas.Children.Clear();

        _renderQueue.Clear();
        _renderQueued.Clear();

        _layout = null;
        _readingOffset = 0;
        _crossOffset = 0;
        _visibleFirst = -1;
        _visibleLast = -1;

        if (ContinuousScroll is not null)
        {
            ContinuousScroll.ScrollToHorizontalOffset(0);
            ContinuousScroll.ScrollToVerticalOffset(0);
        }
    }

    /// <summary>改阅读偏移（连续模式唯一入口）：夹进 [0, 最大值] 并同步 ScrollViewer。</summary>
    private void SetReadingOffset(double offset)
    {
        if (_layout is null)
        {
            _readingOffset = 0;
            return;
        }

        _readingOffset = PdfContinuousLayout.ClampOffset(offset, MaximumOffset);
        ApplyScrollOffsets();
        UpdatePageIndicator();
        UpdateProgress();
        ScheduleVisibleRefresh();
    }

    /// <summary>改跨轴偏移（缩放后纵向模式的左右 / 横向模式的上下）。</summary>
    private void SetCrossOffset(double offset)
    {
        if (_layout is null)
        {
            _crossOffset = 0;
            return;
        }

        _crossOffset = PdfContinuousLayout.ClampOffset(offset, MaximumCrossOffset);
        ApplyScrollOffsets();
        ScheduleVisibleRefresh();
    }

    private void ApplyScrollOffsets()
    {
        if (_horizontal)
        {
            ContinuousScroll.ScrollToHorizontalOffset(_readingOffset);
            ContinuousScroll.ScrollToVerticalOffset(_crossOffset);
        }
        else
        {
            ContinuousScroll.ScrollToHorizontalOffset(_crossOffset);
            ContinuousScroll.ScrollToVerticalOffset(_readingOffset);
        }
    }

    private (double Main, double Cross) CaptureViewportCenter()
    {
        if (_layout is null) return (0.5, 0.5);

        var readingLength = ReadingLength;
        var readingViewport = ReadingViewportLength;
        var main = readingLength > 0
            ? Math.Clamp((GetReadingOffset() + readingViewport / 2) / readingLength, 0, 1)
            : 0.5;

        var crossLength = CrossLength;
        var crossViewport = CrossViewportLength;
        var cross = crossLength > crossViewport && crossLength > 0
            ? Math.Clamp((GetCrossOffset() + crossViewport / 2) / crossLength, 0, 1)
            : 0.5;

        return (main, cross);
    }

    private void ApplyViewportCenter(double mainRatio, double crossRatio)
    {
        if (_layout is null) return;

        var readingLength = ReadingLength;
        var readingViewport = ReadingViewportLength;
        SetReadingOffset(mainRatio * readingLength - readingViewport / 2);

        var crossLength = CrossLength;
        var crossViewport = CrossViewportLength;
        SetCrossOffset(crossLength > crossViewport ? crossRatio * crossLength - crossViewport / 2 : 0);
    }

    private void OnContinuousScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_spreadActive) return;
        UpdatePageIndicator();
        UpdateProgress();
        ScheduleVisibleRefresh();
    }

    /// <summary>滚完 / 拖完延后补一次「可见页渲染」。已经在计时就不重置（连续滚时才能等到到期时刻）。</summary>
    private void ScheduleVisibleRefresh()
    {
        _needsVisibleRefresh = true;

        if (_visibleRefreshTimer is null)
        {
            _visibleRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(VisibleRefreshDelayMilliseconds),
            };
            _visibleRefreshTimer.Tick += (_, _) =>
            {
                _visibleRefreshTimer?.Stop();
                if (!_needsVisibleRefresh) return;
                _needsVisibleRefresh = false;
                RefreshVisiblePages(force: false);
            };
        }

        if (!_visibleRefreshTimer.IsEnabled) _visibleRefreshTimer.Start();
    }

    /// <summary>把视口附近（前后各一屏缓冲）的页排进渲染队列，离屏太远的释放掉。</summary>
    private void RefreshVisiblePages(bool force)
    {
        if (_spreadActive || _layout is null || _layout.IsEmpty) return;

        var viewport = ReadingViewportLength;
        if (viewport <= 0) return;

        var (first, last) = PdfContinuousLayout.VisibleRange(_layout, _builtMode, GetReadingOffset(), viewport);
        _visibleFirst = first;
        _visibleLast = last;

        var keepFrom = Math.Max(0, first - 1);
        var keepTo = Math.Min(_layout.PageCount - 1, last + 1);

        foreach (var index in _pageHosts.Keys.ToList())
        {
            if (index < keepFrom || index > keepTo) RemovePageHost(index);
        }

        for (var i = keepFrom; i <= keepTo; i++)
        {
            var host = EnsurePageHost(i);
            if (host.Loaded || host.Failed || host.RenderStarted) continue;
            EnqueueRender(i);
        }

        UpdatePageIndicator();
        UpdateProgress();
    }

    private PageHost EnsurePageHost(int pageIndex)
    {
        if (_pageHosts.TryGetValue(pageIndex, out var existing)) return existing;

        var box = _layout!.Boxes[pageIndex];
        var host = CreatePageHost(box.PageIndex, box.X, box.Y, box.Width, box.Height);
        PageCanvas.Children.Add(host.Container);
        _pageHosts[pageIndex] = host;
        return host;
    }

    private void RemovePageHost(int pageIndex)
    {
        if (!_pageHosts.Remove(pageIndex, out var host)) return;
        host.ImageControl.Source = null;
        PageCanvas.Children.Remove(host.Container);
    }

    private void EnqueueRender(int pageIndex)
    {
        if (!_renderQueued.Add(pageIndex)) return;
        _renderQueue.Enqueue(pageIndex);

        if (_renderDraining) return;
        _renderDraining = true;
        _ = DrainRendersAsync();
    }

    /// <summary>一个 worker 顺序渲染队列里的页（旧代 / 已滚出屏幕的条目直接丢）。</summary>
    private async Task DrainRendersAsync()
    {
        try
        {
            while (true)
            {
                if (_renderQueue.Count == 0) break;

                var pageIndex = _renderQueue.Dequeue();
                _renderQueued.Remove(pageIndex);

                if (_spreadActive) continue;
                if (!_pageHosts.TryGetValue(pageIndex, out var host)) continue;
                if (host.Loaded || host.Failed || host.RenderStarted) continue;

                await RenderHostAsync(host, _generation);
            }
        }
        finally
        {
            _renderDraining = false;
            if (_renderQueue.Count > 0 && !_spreadActive)
            {
                _renderDraining = true;
                _ = DrainRendersAsync();
            }
        }
    }

    /// <summary>把一页渲染进界面对象（连续 / 双页共用）。</summary>
    private async Task RenderHostAsync(PageHost host, int generation)
    {
        var vm = Vm;
        if (vm?.Session is not { } session || host.PageIndex >= session.PageCount) return;

        host.RenderStarted = true;
        try
        {
            var page = session.Pages[host.PageIndex];
            var desiredWidth = (int)Math.Ceiling(Math.Max(1, host.Container.Width) * DpiScale);
            var pixelWidth = PdfDocumentSession.EffectiveRenderWidth(page, desiredWidth);
            var bitmap = await session.RenderPageAsync(host.PageIndex, pixelWidth);

            if (_unloaded) return;
            if (generation != (_spreadActive ? _spreadGeneration : _generation)) return;

            host.ImageControl.Source = bitmap;
            host.ImageControl.Visibility = Visibility.Visible;
            host.Placeholder.Visibility = Visibility.Collapsed;
            host.Loaded = true;
        }
        catch (Exception ex)
        {
            if (_unloaded) return;
            if (generation != (_spreadActive ? _spreadGeneration : _generation)) return;

            host.Failed = true;
            host.Placeholder.Text = $"第 {host.PageIndex + 1} 页渲染失败";
            host.Placeholder.Foreground = new SolidColorBrush(Color.FromRgb(0xB0, 0x6A, 0x6A));
            if (vm is not null) vm.StatusText = $"第 {host.PageIndex + 1} 页渲染失败：{ex.Message}";
        }
        finally
        {
            host.RenderStarted = false;
        }
    }

    // ---------------------------------------------------------------- 双页翻页

    /// <summary>按当前 <see cref="_spreadStart"/> / 间距 / 缩放重排双页画面（不带动画）。</summary>
    private async Task ShowSpreadAsync(double? panCenterX = null, double? panCenterY = null)
    {
        if (!_spreadActive) return;

        var vm = Vm;
        if (vm?.Session is not { } session)
        {
            ClearSpreadVisuals();
            return;
        }

        var width = SpreadViewport.ActualWidth;
        var height = SpreadViewport.ActualHeight;
        if (width <= 1 || height <= 1) return;   // 还没量出来：等 SizeChanged

        ClearSpreadVisuals();
        var generation = _spreadGeneration;

        var layout = PdfSpreadLayout.Compute(
            session.Pages,
            _spreadStart,
            width,
            height,
            vm.Cfg.SpreadGapEffective,
            PdfReaderConfig.SideMarginPixels,
            vm.Cfg.ZoomScale);

        _spreadContentWidth = layout.ContentWidth;
        _spreadContentHeight = layout.ContentHeight;
        SpreadCanvas.Width = layout.ContentWidth;
        SpreadCanvas.Height = layout.ContentHeight;

        if (layout.Left is { } leftSlot)
        {
            _spreadLeft = CreatePageHost(leftSlot.PageIndex, leftSlot.X, leftSlot.Y, leftSlot.Width, leftSlot.Height);
            SpreadCanvas.Children.Add(_spreadLeft.Container);
        }

        if (layout.Right is { } rightSlot)
        {
            _spreadRight = CreatePageHost(rightSlot.PageIndex, rightSlot.X, rightSlot.Y, rightSlot.Width, rightSlot.Height);
            SpreadCanvas.Children.Add(_spreadRight.Container);
        }

        if (panCenterX is { } centerX && panCenterY is { } centerY)
            SetSpreadPanCenter(centerX, centerY);
        else
            SetSpreadPan(0, 0);

        UpdateSpreadChrome();
        UpdatePageIndicator();
        UpdateProgress();

        if (_spreadLeft is not null) await RenderHostAsync(_spreadLeft, generation);
        if (generation != _spreadGeneration) return;
        if (_spreadRight is not null) await RenderHostAsync(_spreadRight, generation);
    }

    private void ClearSpreadVisuals()
    {
        _spreadGeneration++;

        if (_spreadLeft is not null)
        {
            _spreadLeft.ImageControl.Source = null;
            _spreadLeft.Loaded = false;
        }
        if (_spreadRight is not null)
        {
            _spreadRight.ImageControl.Source = null;
            _spreadRight.Loaded = false;
        }

        _spreadLeft = null;
        _spreadRight = null;
        _spreadAnimating = false;
        _pendingSpreadForward = null;
        _spreadPanX = 0;
        _spreadPanY = 0;
        _spreadContentWidth = 0;
        _spreadContentHeight = 0;
        _spreadPanTransform = null;

        if (SpreadCanvas is not null)
        {
            SpreadCanvas.Children.Clear();
            SpreadCanvas.RenderTransform = new TranslateTransform();
        }
    }

    /// <summary>双页平移：内容跟着手走（放大到超出视口后才有得动）。</summary>
    private void SetSpreadPan(double x, double y)
    {
        var (clampedX, clampedY) = PdfSpreadLayout.ClampPan(
            x, y, _spreadContentWidth, _spreadContentHeight,
            SpreadViewport.ActualWidth, SpreadViewport.ActualHeight);

        _spreadPanX = clampedX;
        _spreadPanY = clampedY;

        _spreadPanTransform ??= new TranslateTransform();
        SpreadCanvas.RenderTransform = _spreadPanTransform;
        _spreadPanTransform.X = -_spreadPanX;
        _spreadPanTransform.Y = -_spreadPanY;
    }

    private (double X, double Y) CaptureSpreadPanCenter()
    {
        var width = SpreadViewport.ActualWidth;
        var height = SpreadViewport.ActualHeight;
        var centerX = _spreadContentWidth > width && _spreadContentWidth > 0
            ? Math.Clamp((_spreadPanX + width / 2) / _spreadContentWidth, 0, 1)
            : 0.5;
        var centerY = _spreadContentHeight > height && _spreadContentHeight > 0
            ? Math.Clamp((_spreadPanY + height / 2) / _spreadContentHeight, 0, 1)
            : 0.5;
        return (centerX, centerY);
    }

    private void SetSpreadPanCenter(double centerX, double centerY)
    {
        SetSpreadPan(
            centerX * _spreadContentWidth - SpreadViewport.ActualWidth / 2,
            centerY * _spreadContentHeight - SpreadViewport.ActualHeight / 2);
    }

    /// <summary>翻一屏（一次翻两页）：先把新页渲染好，再让旧页滑出、新页滑入。</summary>
    private async Task TurnSpreadAsync(bool forward)
    {
        if (!_spreadActive) return;

        if (_spreadAnimating)
        {
            _pendingSpreadForward = forward;   // 动画期间又翻了：记下来，动画结束补跑
            return;
        }

        var vm = Vm;
        if (vm?.Session is not { } session) return;

        var target = PdfSpreadLayout.Step(_spreadStart, session.PageCount, forward);
        if (target == _spreadStart) return;

        _spreadAnimating = true;
        var generation = ++_spreadGeneration;
        try
        {
            var width = SpreadViewport.ActualWidth;
            var height = SpreadViewport.ActualHeight;
            if (width <= 1 || height <= 1) return;

            var layout = PdfSpreadLayout.Compute(
                session.Pages,
                target,
                width,
                height,
                vm.Cfg.SpreadGapEffective,
                PdfReaderConfig.SideMarginPixels,
                vm.Cfg.ZoomScale);

            _spreadContentWidth = layout.ContentWidth;
            _spreadContentHeight = layout.ContentHeight;
            SpreadCanvas.Width = layout.ContentWidth;
            SpreadCanvas.Height = layout.ContentHeight;

            var oldHosts = new List<PageHost>(2);
            if (_spreadLeft is not null) oldHosts.Add(_spreadLeft);
            if (_spreadRight is not null) oldHosts.Add(_spreadRight);

            PageHost? newLeft = null;
            PageHost? newRight = null;
            if (layout.Left is { } leftSlot)
            {
                newLeft = CreatePageHost(leftSlot.PageIndex, leftSlot.X, leftSlot.Y, leftSlot.Width, leftSlot.Height);
                SpreadCanvas.Children.Add(newLeft.Container);
            }
            if (layout.Right is { } rightSlot)
            {
                newRight = CreatePageHost(rightSlot.PageIndex, rightSlot.X, rightSlot.Y, rightSlot.Width, rightSlot.Height);
                SpreadCanvas.Children.Add(newRight.Container);
            }

            // 旧页继续显示，新页在后台渲染好再滑进来（不闪白）
            if (newLeft is not null) await RenderHostAsync(newLeft, generation);
            if (generation != _spreadGeneration) return;
            if (newRight is not null) await RenderHostAsync(newRight, generation);
            if (generation != _spreadGeneration) return;

            var newHosts = new List<PageHost>(2);
            if (newLeft is not null) newHosts.Add(newLeft);
            if (newRight is not null) newHosts.Add(newRight);

            var slide = forward ? -SpreadSlidePixels : SpreadSlidePixels;   // 旧页往哪边滑出
            var duration = SpreadAnimationMilliseconds;
            var animations = new List<Task>();
            var zoomed = _spreadPanX > 0.5 || _spreadPanY > 0.5
                         || _spreadContentWidth > width + 0.5 || _spreadContentHeight > height + 0.5;
            if (!zoomed)
            {
                foreach (var oldHost in oldHosts)
                    animations.Add(PlaySlideAsync(oldHost.Container, 0, slide, 1, 0, duration));
                foreach (var newHost in newHosts)
                    animations.Add(PlaySlideAsync(newHost.Container, -slide, 0, 0, 1, duration));
                await Task.WhenAll(animations);
                if (generation != _spreadGeneration) return;
            }

            foreach (var oldHost in oldHosts) SpreadCanvas.Children.Remove(oldHost.Container);
            foreach (var newHost in newHosts)
            {
                newHost.Container.RenderTransform = new TranslateTransform();
                newHost.Container.Opacity = 1;
            }

            _spreadLeft = newLeft;
            _spreadRight = newRight;
            _spreadStart = target;

            // 翻页后回到左上角（放大状态下也不要把上一屏的平移带过去）
            SetSpreadPan(0, 0);
            UpdateSpreadChrome();
            UpdatePageIndicator();
            UpdateProgress();
        }
        finally
        {
            _spreadAnimating = false;

            if (_pendingSpreadForward is { } pending)
            {
                _pendingSpreadForward = null;
                if (!_unloaded && _spreadActive) await TurnSpreadAsync(pending);
            }
        }
    }

    /// <summary>双页跳到某一屏（Home / End / 搜索 / 目录用）。</summary>
    private void GoToSpreadStart(int pageIndex)
    {
        if (!_spreadActive) return;
        var count = Vm?.PageCount ?? 0;
        var normalized = PdfSpreadLayout.NormalizeStart(pageIndex, count);
        if (normalized == _spreadStart) return;

        _spreadStart = normalized;
        _pendingSpreadForward = null;
        _ = ShowSpreadAsync();
    }

    private void OnPrevPageClick(object sender, RoutedEventArgs e) => _ = TurnSpreadAsync(forward: false);

    private void OnNextPageClick(object sender, RoutedEventArgs e) => _ = TurnSpreadAsync(forward: true);

    private void UpdateSpreadChrome()
    {
        var count = Vm?.PageCount ?? 0;
        var canPrevious = PdfSpreadLayout.CanGoPrevious(_spreadStart, count);
        var canNext = PdfSpreadLayout.CanGoNext(_spreadStart, count);

        PrevPageButton.IsEnabled = canPrevious;
        NextPageButton.IsEnabled = canNext;
        ToolbarPrevButton.IsEnabled = canPrevious;
        ToolbarNextButton.IsEnabled = canNext;
    }

    // ---------------------------------------------------------------- 缩放 / 窗口尺寸变化后的重排

    private async Task RebuildKeepingCenterAsync()
    {
        if (_unloaded) return;
        var vm = Vm;
        if (vm?.HasDocument != true || vm.IsBusy) return;

        if (_building)
        {
            _buildQueued = true;
            _buildQueuedKeepPage = true;
            return;
        }

        if (_spreadActive)
        {
            await RebuildSpreadKeepingCenterAsync();
            return;
        }

        if (_layout is null)
        {
            await BuildAsync(keepPage: true);
            return;
        }

        var center = CaptureViewportCenter();
        await BuildContinuousAsync(CurrentPageIndex(), center);
    }

    private async Task RebuildSpreadKeepingCenterAsync()
    {
        if (!_spreadActive) return;
        var center = CaptureSpreadPanCenter();
        await ShowSpreadAsync(center.X, center.Y);
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_layoutQueued) return;
        _layoutQueued = true;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            _layoutQueued = false;
            _ = RebuildForViewportChangeAsync();
        }), DispatcherPriority.Background);
    }

    /// <summary>
    /// 双页视口自己量出尺寸时补一次排版：SpreadHost 刚从 Collapsed 变 Visible 时 ActualWidth 还是 0，
    /// 第一次双页排版会拿到 0 而直接返回 —— 不补这一次，双页模式就会停在「只有页码、没有页」的空屏（踩过）。
    /// </summary>
    private void OnSpreadViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_spreadActive || _spreadAnimating || _unloaded) return;
        if (_spreadLeft is not null || _spreadRight is not null) return;   // 已有画面：窗口缩放走 ViewportGrid 的 handler

        _ = ShowSpreadAsync();
    }

    private async Task RebuildForViewportChangeAsync()
    {
        if (_unloaded) return;
        var vm = Vm;
        if (vm?.HasDocument != true || vm.IsBusy) return;
        if (ViewportGrid.ActualWidth <= 1 || ViewportGrid.ActualHeight <= 1) return;

        await RebuildKeepingCenterAsync();
    }
}
