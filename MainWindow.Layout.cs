using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.ViewModels;
using YuLiangToolkit.App.Views;
using YuLiangToolkit.Core.Services;
using YuLiangToolkit.Core.Tools;

namespace YuLiangToolkit.App;

public partial class MainWindow
{
    // ---------- 关闭按钮行为：关闭应用 / 最小化到托盘（主页设置里选） ----------

    /// <summary>
    /// 拦截关闭：主页设置里选了「最小化到托盘」时，点 ×（以及 Alt+F4 / 系统菜单关闭）只是把窗口藏起来，
    /// 应用继续在后台跑（托盘图标由 <see cref="App"/> 创建，单击图标恢复）。
    ///
    /// <para>⚠ 真正的退出路径（托盘「退出」、截图模式、系统关机）会先置
    /// <see cref="App.IsExiting"/>，所以这里不会把它们也拦下来；
    /// 托盘图标没建出来时（<see cref="App.IsTrayVisible"/> = false）也正常关闭，免得窗口藏起来后找不回来。</para>
    /// </summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (!App.IsExiting && App.IsTrayVisible && DataContext is MainViewModel { MinimizeToTrayOnClose: true })
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        CloseMiniCalendar();
        base.OnClosing(e);
    }

    /// <summary>把主窗口藏到任务栏右侧的托盘（进程不退）。</summary>
    /// <remarks>v0.26.0 起「主页设置」是主窗口里的一个页面（不是从属小窗），藏窗口时不用再单独关它。</remarks>
    public void HideToTray() => Hide();

    /// <summary>从托盘恢复窗口：显示、把最小化还原、提到前台。</summary>
    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();

        // 从托盘点出来时偶尔会被前台锁挡一下（窗口在但没到最前）：用 Topmost 闪一下把它顶上来。
        // 全屏（播放器）期间不能动 Topmost —— 那套逻辑由 SyncTaskbar / 看门狗专门管着。
        if (!_fullscreen)
        {
            Topmost = true;
            Topmost = false;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        // 最大化时切换为“还原”图标
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";

        SyncTaskbar();   // 全屏时被最小化 / 还原 → 任务栏该还就还
    }

    // ---------- 左侧「功能列表」栏：显隐 / 宽度 ----------

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_shellVm is not null) _shellVm.PropertyChanged -= OnShellPropertyChanged;
        _shellVm = e.NewValue as MainViewModel;
        if (_shellVm is not null) _shellVm.PropertyChanged += OnShellPropertyChanged;
        ApplyLeftDockLayout();
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 空属性名 = OnPropertyChanged(string.Empty)（重建外壳配置后所有绑定重读）→ 左侧栏也要重按设置摆一次
        if (string.IsNullOrEmpty(e.PropertyName)
            || e.PropertyName is nameof(MainViewModel.ShowSidebar)
                or nameof(MainViewModel.ShowLeftTabs)
                or nameof(MainViewModel.ToolTabsEnabled)
                or nameof(MainViewModel.SelectedToolTabPlacement)
                or nameof(MainViewModel.TabSidebarLeftOfSidebar))
        {
            ApplyLeftDockLayout();
        }
    }

    /// <summary>
    /// 按当前设置摆左侧两个栏（标签栏 / 功能列表栏）：
    /// 先按「谁后打开谁在最左」算出顺序，再给两个槽位分配面板、宽度和分隔条。
    ///
    /// <para>⚠ 列宽用像素动态改而不是绑定：隐藏 / 全屏都要把列宽真的收成 0，
    /// 而 <see cref="ColumnDefinition.MinWidth"/> 会把它撑回去，所以显示 / 隐藏时动态改 MinWidth。</para>
    /// </summary>
    private void ApplyLeftDockLayout()
    {
        if (_fullscreen)
        {
            HideAllLeftChrome();
            return;
        }

        var showSidebar = _shellVm?.ShowSidebar ?? true;
        var showTabs = _shellVm?.ShowLeftTabs ?? false;

        // 每次摆之前抓一次当前实际宽度：拖过分隔条后再切标签位置 / 显隐，不会弹回默认值。
        // 面板还没布局（ActualWidth = 0）时 Capture 会保留上次记住的值。
        CaptureSidebarWidth();
        CaptureTabSidebarWidth();

        ResetDockSlot(DockAColumn, DockASplitterColumn);
        ResetDockSlot(DockBColumn, DockBSplitterColumn);
        TabSidebarPanel.Visibility = Visibility.Collapsed;
        TabSidebarSplitter.Visibility = Visibility.Collapsed;
        SidebarPanel.Visibility = Visibility.Collapsed;
        SidebarSplitter.Visibility = Visibility.Collapsed;

        if (!showSidebar && !showTabs) return;

        if (showSidebar && showTabs)
        {
            var tabsFirst = _shellVm?.TabSidebarLeftOfSidebar ?? true;
            if (tabsFirst)
            {
                PlaceDockPanel(first: true, TabSidebarPanel, TabSidebarSplitter,
                    ClampTabSidebarWidth(_tabSidebarWidth), TabSidebarMinWidth, TabSidebarMaxWidth);
                PlaceDockPanel(first: false, SidebarPanel, SidebarSplitter,
                    ClampSidebarWidth(_sidebarWidth), SidebarMinWidth, SidebarMaxWidth);
            }
            else
            {
                PlaceDockPanel(first: true, SidebarPanel, SidebarSplitter,
                    ClampSidebarWidth(_sidebarWidth), SidebarMinWidth, SidebarMaxWidth);
                PlaceDockPanel(first: false, TabSidebarPanel, TabSidebarSplitter,
                    ClampTabSidebarWidth(_tabSidebarWidth), TabSidebarMinWidth, TabSidebarMaxWidth);
            }
            return;
        }

        if (showSidebar)
        {
            // 只有一个栏时放第二槽：分隔条紧挨内容区，拖起来才是「栏 ↔ 内容」的宽度。
            PlaceDockPanel(first: false, SidebarPanel, SidebarSplitter,
                ClampSidebarWidth(_sidebarWidth), SidebarMinWidth, SidebarMaxWidth);
        }
        else
        {
            PlaceDockPanel(first: false, TabSidebarPanel, TabSidebarSplitter,
                ClampTabSidebarWidth(_tabSidebarWidth), TabSidebarMinWidth, TabSidebarMaxWidth);
        }
    }

    /// <summary>把一块面板 + 它的分隔条放进第 1（左）或第 2（右）个槽位。</summary>
    private void PlaceDockPanel(bool first, FrameworkElement panel, FrameworkElement splitter,
        double width, double minWidth, double maxWidth)
    {
        var panelColumn = first ? 0 : 2;
        var splitterColumn = first ? 1 : 3;
        Grid.SetColumn(panel, panelColumn);
        Grid.SetColumn(splitter, splitterColumn);
        panel.Visibility = Visibility.Visible;
        splitter.Visibility = Visibility.Visible;

        var column = first ? DockAColumn : DockBColumn;
        var splitterColumnDefinition = first ? DockASplitterColumn : DockBSplitterColumn;
        column.MinWidth = minWidth;
        column.MaxWidth = maxWidth;
        column.Width = new GridLength(width);
        splitterColumnDefinition.Width = new GridLength(DockSplitterWidth);
    }

    private void ResetDockSlot(ColumnDefinition column, ColumnDefinition splitterColumn)
    {
        column.MinWidth = 0;
        column.MaxWidth = double.PositiveInfinity;
        column.Width = new GridLength(0);
        splitterColumn.Width = new GridLength(0);
    }

    /// <summary>把左侧所有栏收起来（隐藏侧边栏 / 进入全屏共用）。</summary>
    private void HideAllLeftChrome()
    {
        CaptureSidebarWidth();
        CaptureTabSidebarWidth();
        TabSidebarPanel.Visibility = Visibility.Collapsed;
        TabSidebarSplitter.Visibility = Visibility.Collapsed;
        SidebarPanel.Visibility = Visibility.Collapsed;
        SidebarSplitter.Visibility = Visibility.Collapsed;
        ResetDockSlot(DockAColumn, DockASplitterColumn);
        ResetDockSlot(DockBColumn, DockBSplitterColumn);
    }

    /// <summary>隐藏 / 全屏前把功能列表实际宽度记下来；还没布局（0）时保持上次的值。</summary>
    private void CaptureSidebarWidth()
    {
        var actual = SidebarPanel.ActualWidth;
        if (actual >= SidebarMinWidth) _sidebarWidth = actual;
    }

    /// <summary>隐藏 / 全屏前把标签栏实际宽度记下来。</summary>
    private void CaptureTabSidebarWidth()
    {
        var actual = TabSidebarPanel.ActualWidth;
        if (actual >= TabSidebarMinWidth) _tabSidebarWidth = actual;
    }

    private static double ClampSidebarWidth(double width)
        => Math.Clamp(double.IsFinite(width) && width > 0 ? width : SidebarDefaultWidth,
            SidebarMinWidth, SidebarMaxWidth);

    private static double ClampTabSidebarWidth(double width)
        => Math.Clamp(double.IsFinite(width) && width > 0 ? width : TabSidebarDefaultWidth,
            TabSidebarMinWidth, TabSidebarMaxWidth);

    // ---------- 左侧快捷功能栏：拖入 / 排序 / 移除 ----------

    private void OnSidebarDragEnter(object sender, DragEventArgs e) => UpdateSidebarDragOver(e);

    private void OnSidebarDragOver(object sender, DragEventArgs e) => UpdateSidebarDragOver(e);

    /// <summary>
    /// 拖动经过侧栏：认「工具 Id」格式且当前是快捷模式时亮起描边 + 蓝线，并实时算落点；
    /// 其它拖拽（往工具页拖文件之类）一律返回 None，不影响原有行为。
    /// </summary>
    private void UpdateSidebarDragOver(DragEventArgs e)
    {
        if (_shellVm is not { QuickSidebarEnabled: true, ShowSidebar: true }
            || ToolDragData.GetToolId(e) is null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            HideQuickDropFeedback();
            return;
        }

        _lastSidebarDragOverTick = Environment.TickCount;
        _sidebarDragLeaveTimer.Stop();
        SidebarDropHighlight.Visibility = Visibility.Visible;
        ShowQuickDropIndicator(ComputeQuickInsertIndex(e.GetPosition(NavList).Y));
        e.Effects = ResolveQuickDropEffect(e);
        e.Handled = true;
    }

    /// <summary>拖出侧栏：不立刻收提示（条目之间移动会频繁 DragLeave），交给小延时确认。</summary>
    private void OnSidebarDragLeave(object sender, DragEventArgs e)
    {
        _lastSidebarDragOverTick = Environment.TickCount;
        _sidebarDragLeaveTimer.Start();
    }

    private void OnSidebarDragLeaveTimerTick(object? sender, EventArgs e)
    {
        _sidebarDragLeaveTimer.Stop();
        if (Environment.TickCount - _lastSidebarDragOverTick > 80) HideQuickDropFeedback();
    }

    /// <summary>松手：按蓝线所在位置插入 / 重排；已经在快捷栏里的工具就是移动，不会重复。</summary>
    private void OnSidebarDrop(object sender, DragEventArgs e)
    {
        var toolId = ToolDragData.GetToolId(e);
        var index = ComputeQuickInsertIndex(e.GetPosition(NavList).Y);
        var ok = toolId is not null
                 && _shellVm is { QuickSidebarEnabled: true, ShowSidebar: true }
                 && _shellVm.InsertOrMoveQuickTool(toolId, index);
        HideQuickDropFeedback();
        e.Effects = ok ? ResolveQuickDropEffect(e) : DragDropEffects.None;
        e.Handled = true;
    }

    /// <summary>
    /// 光标用 Move 还是 Copy：主页卡片发起的是 Copy、侧栏 ⋮ 发起的是 Move，
    /// 必须回一个**源允许的效果**，否则 WPF 会把光标显示成“禁止拖放”（虽然 Drop 仍会到）。
    /// </summary>
    private static DragDropEffects ResolveQuickDropEffect(DragEventArgs e)
        => (e.AllowedEffects & DragDropEffects.Move) != 0 ? DragDropEffects.Move : DragDropEffects.Copy;

    private void HideQuickDropFeedback()
    {
        _sidebarDragLeaveTimer.Stop();
        QuickDropIndicator.Visibility = Visibility.Collapsed;
        SidebarDropHighlight.Visibility = Visibility.Collapsed;
    }

    /// <summary>
    /// 鼠标 Y（相对 <see cref="NavList"/>）落在第几个快捷项之前（0 ~ 快捷项数量）。
    /// 第 0 项固定是「首页」，所以落点要减 1；超过最后一项 = 放到末尾。
    /// </summary>
    private int ComputeQuickInsertIndex(double y)
    {
        for (var i = 0; i < NavList.Items.Count; i++)
        {
            if (NavList.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem container) continue;
            var top = container.TranslatePoint(new Point(0, 0), NavList).Y;
            if (y < top + container.ActualHeight / 2) return Math.Max(0, i - 1);
        }
        return Math.Max(0, _shellVm?.QuickSidebarCount ?? 0);
    }

    /// <summary>把蓝色插入线摆到对应快捷项的上边（最后一项之后 = 列表底部）。</summary>
    private void ShowQuickDropIndicator(int insertIndex)
    {
        var items = NavList.Items;
        var navIndex = insertIndex + 1;   // +1 跳过固定的「首页」
        double y;
        if (navIndex < items.Count
            && NavList.ItemContainerGenerator.ContainerFromIndex(navIndex) is ListBoxItem next)
        {
            y = next.TranslatePoint(new Point(0, 0), NavList).Y;
        }
        else if (items.Count > 0
                 && NavList.ItemContainerGenerator.ContainerFromIndex(items.Count - 1) is ListBoxItem last)
        {
            y = last.TranslatePoint(new Point(0, 0), NavList).Y + last.ActualHeight;
        }
        else
        {
            y = NavList.ActualHeight;
        }

        y = Math.Clamp(y, 0, NavList.ActualHeight);
        QuickDropIndicator.Margin = new Thickness(10, Math.Max(0, y - 1), 10, 0);
        QuickDropIndicator.Visibility = Visibility.Visible;
    }

    /// <summary>按住快捷项右侧的 ⋮：开始一次“侧栏内排序”拖拽（先捕获鼠标，避免顺带选中 / 导航）。</summary>
    private void OnQuickNavDragHandlePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement handle) return;
        if (handle.DataContext is not NavItem item || !item.IsQuickEntry || item.Tool is null) return;
        if (_shellVm is not { QuickSidebarEnabled: true }) return;

        _quickDragItem = item;
        _quickDragStart = e.GetPosition(this);
        handle.CaptureMouse();
        e.Handled = true;
    }

    private void OnQuickNavDragHandlePreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_quickDragItem is null || e.LeftButton != MouseButtonState.Pressed) return;

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _quickDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(position.Y - _quickDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var item = _quickDragItem;
        _quickDragItem = null;
        if (sender is UIElement handle && handle.IsMouseCaptured) handle.ReleaseMouseCapture();
        if (item.Tool is not { } tool) return;

        DragDrop.DoDragDrop((DependencyObject)sender, ToolDragData.Create(tool.Id), DragDropEffects.Move);
        e.Handled = true;
    }

    private void OnQuickNavDragHandlePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _quickDragItem = null;
        if (sender is UIElement handle && handle.IsMouseCaptured) handle.ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>✕ 移除：按下就先吃掉（防止 ListBoxItem 选中 / 导航），鼠标松开后再真正移除。</summary>
    private void OnQuickNavRemovePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement target) return;
        if (target.DataContext is not NavItem { IsQuickEntry: true }) return;
        target.CaptureMouse();
        e.Handled = true;
    }

    private void OnQuickNavRemovePreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement target)
        {
            if (target.IsMouseCaptured) target.ReleaseMouseCapture();
            if (target.DataContext is NavItem { IsQuickEntry: true, Tool: { } tool })
                _shellVm?.RemoveToolFromQuickSidebar(tool.Id);
        }
        e.Handled = true;
    }
}
