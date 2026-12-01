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

/// <summary>
/// 主窗口。除了自定义标题栏，还负责两件“外壳级”的事：
/// <list type="bullet">
///   <item><see cref="IFullscreenHost"/>：功能页（播放器）要求全屏时，藏掉标题栏 / 工具条 / 侧边栏 / 状态栏，
///   把窗口铺满**整个屏幕**（含任务栏区域，所以要临时置顶），退出时原样还原；</item>
///   <item>左下角迷你播放条由 XAML 里的 <c>views:MiniPlayerPanel</c> 承载（只看外壳的 <c>MiniPanelVisible</c>）。</item>
/// </list>
/// </summary>
public partial class MainWindow : Window, IFullscreenHost
{
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    private const int MonitorDefaultToNearest = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

    [DllImport("user32.dll")]
    private static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr hObject);

    private bool _fullscreen;
    private Rect _restoreBounds;
    private WindowState _restoreState;
    private bool _restoreTopmost;

    // ---------- 左侧「功能列表」栏（v0.66.0：右边缘可拖宽 + 主页设置里可隐藏） ----------

    /// <summary>功能列表默认宽度（双击分隔条恢复成这个；XAML 里的初始列宽也是它）。</summary>
    private const double SidebarDefaultWidth = 232;

    /// <summary>拖拽最小值 / 最大值：太小列表标题会挤成一条，太大内容区没地方。</summary>
    private const double SidebarMinWidth = 180;
    private const double SidebarMaxWidth = 520;

    /// <summary>左侧标签栏默认宽度 / 可拖范围。</summary>
    private const double TabSidebarDefaultWidth = 200;
    private const double TabSidebarMinWidth = 160;
    private const double TabSidebarMaxWidth = 360;

    /// <summary>分隔条自己占的列宽（隐藏侧边栏 / 全屏时一起收成 0）。</summary>
    private const double DockSplitterWidth = 12;

    /// <summary>
    /// 当前功能列表栏宽度：隐藏 / 全屏前从面板实际宽度抓一次，
    /// 恢复显示 / 退出全屏时再套回去（拖过的宽度最终由 PaneSplitter 记在 <c>Config\layout.json</c>）。
    /// </summary>
    private double _sidebarWidth = SidebarDefaultWidth;

    /// <summary>当前左侧标签栏宽度（同上）。</summary>
    private double _tabSidebarWidth = TabSidebarDefaultWidth;

    /// <summary>主 ViewModel（要监听 <c>ShowSidebar</c> 变化；DataContext 在构造之后才由 App 设置）。</summary>
    private MainViewModel? _shellVm;

    // ---------- 左侧快捷功能栏：拖入 / 排序 ----------

    /// <summary>按住快捷项右侧 ⋮ 时记录的是哪一项（拖动超过阈值就发起 DoDragDrop）。</summary>
    private NavItem? _quickDragItem;

    /// <summary>⋮ 按下时的鼠标位置（判断“点击”还是“拖动”）。</summary>
    private Point _quickDragStart;

    /// <summary>
    /// 拖出侧栏后延迟收提示：在条目之间移动时 WPF 会频繁 DragLeave / DragOver，
    /// 立刻隐藏会让蓝色插入线闪个不停（见 <see cref="OnSidebarDragLeaveTimerTick"/>）。
    /// </summary>
    private readonly DispatcherTimer _sidebarDragLeaveTimer;

    /// <summary>最近一次 DragOver 的时间戳（毫秒，<see cref="Environment.TickCount"/>）。</summary>
    private int _lastSidebarDragOverTick;

    /// <summary>全屏期间“盯着任务栏”的看门狗（见 <see cref="OnTaskbarWatchTick"/>）。</summary>
    private readonly DispatcherTimer _taskbarWatch;

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += OnWindowStateChanged;

        // 主页设置里的「显示左侧功能列表栏」：App 在 Show 之前设好 DataContext，这里挂监听；
        // 勾掉 / 勾上时立即收起 / 展开（全屏期间由 EnterFullscreen 自己收，退出时再按设置恢复）。
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) => ApplyLeftDockLayout();

        // 截图 / 调试：把标题栏小日历自动弹出来（验证浮窗位置与观感）
        if (IsMiniCalendarDebugRequested())
        {
            Loaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                OnTitleBarDateClick(TitleBarDateButton, new RoutedEventArgs());
            }));
        }

        // 开在「工作区」正中间：CenterScreen 会把任务栏那 48px 也算进屏幕高度，窗口看着偏低（v0.9.6）。
        // SystemParameters.WorkArea 已经是扣掉任务栏的 DIP 矩形，窗口 Width/Height 也是 DIP，直接算即可。
        var area = SystemParameters.WorkArea;
        Left = area.Left + Math.Max(0, (area.Width - Width) / 2);
        Top = area.Top + Math.Max(0, (area.Height - Height) / 2);

        // 全屏时把任务栏真的藏起来（见 TaskbarHider）；失活 / 最小化 / 关窗口一律还回去，
        // 免得用户 alt-tab 出去发现任务栏没了。
        Activated += (_, _) => SyncTaskbar();
        Deactivated += (_, _) => SyncTaskbar();
        Closed += (_, _) => TaskbarHider.Restore();

        // 看门狗：explorer 有时会把任务栏自己又显示回来（切激活窗口、桌面刷新……），
        // 全屏期间每 400ms 盯一次，冒出来就再藏。不在全屏时它是停着的，没有开销。
        _taskbarWatch = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(400),
        };
        _taskbarWatch.Tick += (_, _) => OnTaskbarWatchTick();

        // 快捷栏拖放的「离开侧栏」延时收尾（见 OnSidebarDragLeaveTimerTick）：
        // 在条目之间移动时 DragLeave / DragOver 会交替触发，直接用 DragLeave 隐藏会让插入线闪。
        _sidebarDragLeaveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120),
        };
        _sidebarDragLeaveTimer.Tick += OnSidebarDragLeaveTimerTick;
    }

    /// <summary>
    /// 按“是否全屏 + 是否前台”决定任务栏藏还是还。
    /// ⚠ 只在「失活 / 又来前台 / 最小化」这些变化里用；**进全屏那一刻别靠它**
    /// （那时 <see cref="Window.IsActive"/> 可能还是 false，会导致任务栏根本没藏，所以 EnterFullscreen 里自己调 Hide）。
    /// </summary>
    private void SyncTaskbar()
    {
        if (!_fullscreen || WindowState == WindowState.Minimized || !IsActive)
        {
            _taskbarWatch?.Stop();
            TaskbarHider.Restore();

            // 全屏窗口失活 / 最小化时**别再置顶**：去掉窗口 Region 之后全屏窗口会盖住整个屏幕，
            // 如果还保持 Topmost，“还回去的任务栏”会被它继续压在下面，用户 alt-tab 出去就以为任务栏没了。
            if (_fullscreen) Topmost = false;
            return;
        }

        Topmost = true;
        TaskbarHider.Hide();
        ClearFullscreenRegion();
        _taskbarWatch?.Start();
    }

    /// <summary>
    /// 全屏期间盯着任务栏：还藏着就什么都不做，又被显示回来了就再藏一次；
    /// 一失活 / 一最小化就收手并把任务栏还回去（<see cref="SyncTaskbar"/> 也会做，这里是双保险）。
    /// </summary>
    private void OnTaskbarWatchTick()
    {
        if (!_fullscreen || WindowState == WindowState.Minimized || !IsActive)
        {
            _taskbarWatch.Stop();
            TaskbarHider.Restore();
            if (_fullscreen) Topmost = false;
            return;
        }

        TaskbarHider.Hide();
        ClearFullscreenRegion();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
    }

    /// <summary>无边框窗口最大化时，将边界钳制到工作区（避免盖住任务栏/溢出屏幕）。全屏时改成整块显示器。</summary>
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmGetMinMaxInfo = 0x0024;
        if (msg == wmGetMinMaxInfo)
        {
            var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            var (left, top, width, height) = GetMaximizeRect();   // 物理像素

            mmi.ptMaxPosition = new NativePoint { X = left, Y = top };
            mmi.ptMaxSize = new NativePoint { X = width, Y = height };
            mmi.ptMaxTrackSize = new NativePoint { X = width, Y = height };

            Marshal.StructureToPtr(mmi, lParam, true);
            handled = true;
        }
        return IntPtr.Zero;
    }

    /// <summary>
    /// 最大化时窗口该占多大（物理像素）：平时是**工作区**；全屏时是**整块显示器**（连任务栏那块也占）。
    ///
    /// <para>⚠ 不要试图用 <c>Left/Top/Width/Height</c> 直接铺满屏幕 —— 会被窗口管理器夹回工作区。
    /// 正路就是“临时改掉 WM_GETMINMAXINFO 再最大化”（就是这里）。</para>
    /// </summary>
    private (int Left, int Top, int Width, int Height) GetMaximizeRect()
    {
        if (_fullscreen)
        {
            var handle = new WindowInteropHelper(this).Handle;
            var monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
            {
                // 窗口最大化时会多出一圈“可拖拽的边框”（属于非客户区），只按显示器尺寸给的话
                // 那圈边框就露在屏幕里、四周出现一道亮边（截图里看得很清楚）。
                // 把它推到屏幕外面：位置各退一个边框宽、尺寸各加两个边框宽 → 客户区正好等于整块屏幕。
                var (scaleX, scaleY) = GetScale();
                var border = SystemParameters.WindowResizeBorderThickness;
                var borderX = (int)Math.Round(border.Left * scaleX);
                var borderY = (int)Math.Round(border.Top * scaleY);

                return (info.rcMonitor.Left - borderX,
                        info.rcMonitor.Top - borderY,
                        info.rcMonitor.Right - info.rcMonitor.Left + borderX * 2,
                        info.rcMonitor.Bottom - info.rcMonitor.Top + borderY * 2);
            }
        }

        var wa = SystemParameters.WorkArea;   // DIP → 物理像素
        var (sx, sy) = GetScale();
        return ((int)Math.Round(wa.Left * sx), (int)Math.Round(wa.Top * sy),
                (int)Math.Round(wa.Width * sx), (int)Math.Round(wa.Height * sy));
    }

    private (double X, double Y) GetScale()
    {
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } ct)
        {
            return (ct.TransformToDevice.M11, ct.TransformToDevice.M22);
        }
        return (1.0, 1.0);
    }

    /// <summary>
    /// 去掉窗口上那条“工作区大小”的 Region —— **全屏底部黑条 / 控制条最底下被裁的根因**（v0.9.5）。
    ///
    /// <para>实测：最大化到整块显示器后 <c>GetWindowRect</c> 是 1928×1088，但系统给窗口套了一个
    /// <c>(4,4)-(1924,1036)</c> 的窗口区域（正好是 1920×1032 的工作区）。于是屏幕最下面 48px
    /// **根本没有被窗口覆盖**：任务栏被藏起来后那里露出黑色桌面，播放器控制条最底下的状态文字
    /// 也被裁掉（看起来就像“任务栏只是被涂黑了”）。<c>WM_GETMINMAXINFO</c> 只改窗口矩形、
    /// **不改这个 Region**，必须显式 <c>SetWindowRgn(hwnd, IntPtr.Zero)</c> 清掉。</para>
    ///
    /// <para>系统在最大化 / 激活变化之后可能又把它套回去，所以进入全屏时清一次、看门狗每 400ms 再兜底。</para>
    /// </summary>
    private void ClearFullscreenRegion()
    {
        if (!_fullscreen) return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        // GetWindowRgn 要一个区域句柄接收结果；拿它判断“到底有没有区域”，没有就不用白调 SetWindowRgn
        // （每次 SetWindowRgn 都会让窗口重绘，400ms 看门狗里能省则省）。
        var probe = CreateRectRgn(0, 0, 1, 1);
        try
        {
            if (GetWindowRgn(hwnd, probe) == 0) return;   // 0 = ERROR，表示本来就没有区域
        }
        finally
        {
            DeleteObject(probe);
        }

        SetWindowRgn(hwnd, IntPtr.Zero, true);
    }

    // ---------- 自定义标题栏窗口控制 ----------

    /// <summary>最大化时按住了标题栏：等鼠标真的拖起来再还原（只点一下不还原，和普通窗口一致）。</summary>
    private bool _titleBarDragPending;

    /// <summary>标题栏按下的位置（窗口内坐标，DIP）—— 还原后光标要抓住的那一点。</summary>
    private Point _titleBarDragStart;

    /// <summary>
    /// 标题栏手动拖拽 + 双击最大化（CaptionHeight=0 时窗口没有原生拖拽区）。
    ///
    /// <para>普通状态直接 <see cref="Window.DragMove"/>；<b>最大化状态先记下按点、抓住鼠标，等鼠标真的拖动起来
    /// 再还原</b>（见 <see cref="OnTitleBarMouseMove"/>）—— 这一点很重要：按下去就还原的话，
    /// 只想点一下标题栏的人会莫名其妙掉出最大化，不是正常窗口的行为。</para>
    /// </summary>
    private void OnTitleBarMouseLeftDown(object sender, MouseButtonEventArgs e)
    {
        // 点击窗口按钮时不触发拖拽/双击最大化（事件会冒泡到这里）
        if (e.OriginalSource is DependencyObject source && FindVisualAncestor<Button>(source) is not null)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            CancelTitleBarDrag(sender);
            OnMaximizeClick(sender, e);
            return;
        }

        if (WindowState == WindowState.Normal)
        {
            try { DragMove(); } catch { /* 拖动过程中被中断等情况忽略 */ }
            return;
        }

        if (WindowState == WindowState.Maximized && !_fullscreen)
        {
            _titleBarDragPending = true;
            _titleBarDragStart = e.GetPosition(this);
            if (sender is UIElement element) element.CaptureMouse();
        }
    }

    /// <summary>
    /// 最大化时按住标题栏拖动：超过系统的拖拽判定距离后，把窗口**按最大化前的尺寸还原**，
    /// 并让光标抓住的那一点留在标题栏上原来的位置，再交给 <see cref="Window.DragMove"/> 继续拖。
    /// </summary>
    private void OnTitleBarMouseMove(object sender, MouseEventArgs e)
    {
        if (!_titleBarDragPending) return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelTitleBarDrag(sender);
            return;
        }

        // 和窗口管理器一致：移动超过系统拖拽距离（默认 4px 左右）才算“拖”，否则只是一次点击
        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _titleBarDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(current.Y - _titleBarDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        _titleBarDragPending = false;
        if (sender is UIElement element) element.ReleaseMouseCapture();

        RestoreMaximizedWindowUnderCursor(current);
    }

    private void OnTitleBarMouseLeftUp(object sender, MouseButtonEventArgs e) => CancelTitleBarDrag(sender);

    private void OnTitleBarLostMouseCapture(object sender, MouseEventArgs e) => _titleBarDragPending = false;

    private void CancelTitleBarDrag(object sender)
    {
        _titleBarDragPending = false;
        if (sender is UIElement element) element.ReleaseMouseCapture();
    }

    /// <summary>
    /// 最大化窗口被拖动时的还原：按最大化之前的尺寸摆好，光标抓住的点保持不动（位置计算见
    /// <see cref="WindowDragRestore"/>，纯逻辑有自检），然后接着原生拖动 —— 就是普通窗口拖标题栏的手感。
    /// </summary>
    private void RestoreMaximizedWindowUnderCursor(Point grabInWindow)
    {
        var restore = RestoreBounds;
        var restoreWidth = restore.Width > 0 ? restore.Width : Width;
        var restoreHeight = restore.Height > 0 ? restore.Height : Height;

        var cursor = ToScreenDip(grabInWindow);
        var placement = WindowDragRestore.Compute(
            cursor.X, cursor.Y,
            _titleBarDragStart.X, _titleBarDragStart.Y,
            ActualWidth,
            restoreWidth, restoreHeight,
            SystemParameters.WorkArea,
            MinWidth, MinHeight);

        WindowState = WindowState.Normal;   // 先还原（系统会把窗口放回最大化前的位置 / 大小）
        Width = placement.Width;            // 再按“光标抓点不动”的位置 / 尺寸摆好
        Height = placement.Height;
        Left = placement.Left;
        Top = placement.Top;

        try { DragMove(); } catch { /* 拖动过程中被中断等情况忽略 */ }
    }

    /// <summary>窗口内坐标（DIP）→ 屏幕坐标（DIP）。<see cref="Visual.PointToScreen"/> 给的是物理像素。</summary>
    private Point ToScreenDip(Point pointInWindow)
    {
        var device = PointToScreen(pointInWindow);
        var (scaleX, scaleY) = GetScale();
        return new Point(device.X / scaleX, device.Y / scaleY);
    }

    private static T? FindVisualAncestor<T>(DependencyObject? obj) where T : DependencyObject
    {
        while (obj is not null)
        {
            if (obj is T match) return match;
            obj = VisualTreeHelper.GetParent(obj);
        }
        return null;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e)
        => Close();

    // ---------- 标题栏「日期时间」→ 弹出小日历（v1.46.0） ----------

    /// <summary>小日历浮窗（复用同一个实例，关闭后只隐藏）。</summary>
    private Window? _miniCalendarWindow;

    /// <summary>截图 / 调试：<c>YLT_MINICAL=1</c> 启动后自动把标题栏小日历弹出来。</summary>
    private static bool IsMiniCalendarDebugRequested()
        => Environment.GetEnvironmentVariable("YLT_MINICAL") is "1" or "on" or "true";

    /// <summary>
    /// 点标题栏右上角的日期 → 在它正下方弹出小日历。
    /// <para>浮窗不抢焦点、不进任务栏；点窗口外 / 按 Esc 就关。
    /// 已经在显示时再点一次 = 收起（和 Windows 那个行为一致）。</para>
    /// </summary>
    private void OnTitleBarDateClick(object sender, RoutedEventArgs e)
    {
        if (_miniCalendarWindow is { IsVisible: true })
        {
            _miniCalendarWindow.Hide();
            return;
        }

        _miniCalendarWindow ??= CreateMiniCalendarWindow();
        PositionMiniCalendar();

        _miniCalendarWindow.Show();
        _miniCalendarWindow.Activate();
    }

    /// <summary>创建（或复用）小日历浮窗。</summary>
    private Window CreateMiniCalendarWindow()
    {
        var window = new Window
        {
            Owner = this,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Topmost = true,
            Content = new MiniCalendarPanel(),
        };

        // 失去焦点就收起（点别处 = 关掉），但不影响「再点一次收起」
        window.Deactivated += (_, _) => window.Hide();

        // 布局完成后把位置算准（SizeToContent 在 Show 之前 ActualWidth 还是 0）
        window.Loaded += OnMiniCalendarLoaded;

        // Esc 关闭
        window.PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            window.Hide();
            args.Handled = true;
        };

        return window;
    }

    /// <summary>把浮窗贴到标题栏按钮的正下方（右侧对齐，别超出屏幕）。</summary>
    private void PositionMiniCalendar()
    {
        if (_miniCalendarWindow is not { } window) return;

        var anchor = TitleBarDateButton;
        if (!anchor.IsVisible) return;

        window.UpdateLayout();

        var origin = anchor.PointToScreen(new Point(0, 0));
        var dpi = VisualTreeHelper.GetDpi(this);

        // 右对齐：浮窗右边缘 = 按钮右边缘
        var anchorWidth = anchor.ActualWidth * dpi.DpiScaleX;
        var width = window.ActualWidth > 0 ? window.ActualWidth * dpi.DpiScaleX : 272 * dpi.DpiScaleX;

        var left = origin.X + anchorWidth - width;
        var top = origin.Y + anchor.ActualHeight * dpi.DpiScaleY + 6 * dpi.DpiScaleY;

        // 别超出屏幕
        var workArea = SystemParameters.WorkArea;
        var maxLeft = workArea.Right - width - 8;
        var minLeft = workArea.Left + 8;
        left = Math.Clamp(left, minLeft, Math.Max(minLeft, maxLeft));

        window.Left = left / dpi.DpiScaleX;
        window.Top = top / dpi.DpiScaleY;
    }

    /// <summary>程序退出前把浮窗关掉（否则「关闭=最小化到托盘」时会留一个孤儿窗口）。</summary>
    private void CloseMiniCalendar()
    {
        if (_miniCalendarWindow is null) return;

        try
        {
            _miniCalendarWindow.Close();
        }
        catch
        {
            // 退出流程忽略
        }

        _miniCalendarWindow = null;
    }

    /// <summary>浮窗显示出来之后把位置算准（SizeToContent 要等布局完成才知道实际尺寸）。</summary>
    private void OnMiniCalendarLoaded(object sender, RoutedEventArgs e)
    {
        if (_miniCalendarWindow is not { IsLoaded: true } window) return;
        PositionMiniCalendar();
    }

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

    // ---------- 标签页：Ctrl+单击 / 右键「在新标签页打开」 / 历史菜单 ----------

    /// <summary>
    /// 浏览器式标签快捷键：Ctrl+T 新建、Ctrl+W 关闭当前、Ctrl+Tab / Ctrl+Shift+Tab 切换。
    /// 只有标签页功能开着时才接管；没开时完全不拦键盘。
    /// </summary>
    private void OnShellPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_shellVm is not { ToolTabsEnabled: true }) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;

        switch (e.Key)
        {
            case Key.T when (Keyboard.Modifiers & ModifierKeys.Shift) == 0:
                _shellVm.NewTab();
                e.Handled = true;
                break;

            case Key.W when (Keyboard.Modifiers & ModifierKeys.Shift) == 0:
                _shellVm.CloseActiveTab();
                e.Handled = true;
                break;

            case Key.Tab:
                _shellVm.SwitchTab((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                e.Handled = true;
                break;
        }
    }

    /// <summary>Ctrl+左键：在标签页功能开启时，把鼠标下的导航项放到新标签页打开（不改变当前页）。</summary>
    private void OnShellPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (_shellVm is not { ToolTabsEnabled: true }) return;

        var target = ResolveNavigationTarget(e.OriginalSource as DependencyObject);
        if (target is null) return;

        _shellVm.OpenLocationInNewTab(target);
        e.Handled = true;
    }

    /// <summary>右键任意可导航的卡片 / 侧栏项 / 面包屑：弹出「在新标签页打开」。</summary>
    private void OnShellPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_shellVm is not { ToolTabsEnabled: true }) return;

        var target = ResolveNavigationTarget(e.OriginalSource as DependencyObject);
        if (target is null) return;

        var menu = new ContextMenu
        {
            Style = (Style)FindResource("DarkContextMenuStyle"),
            Placement = PlacementMode.MousePoint,
            PlacementTarget = e.OriginalSource as UIElement,
        };
        menu.Resources[typeof(MenuItem)] = (Style)FindResource("DarkMenuLeafItemStyle");
        menu.Resources[typeof(Separator)] = (Style)FindResource("DarkMenuSeparatorStyle");

        var openInNewTab = new MenuItem
        {
            Header = "在新标签页打开",
            InputGestureText = "Ctrl+单击",
        };
        openInNewTab.Click += (_, _) => _shellVm?.OpenLocationInNewTab(target);
        menu.Items.Add(openInNewTab);

        menu.IsOpen = true;
        e.Handled = true;
    }

    /// <summary>← / → 右键：列出当前标签页里能后退 / 前进的页面，点一条直接跳过去（Chrome 行为）。</summary>
    private void OnHistoryButtonContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button || _shellVm is null)
        {
            e.Handled = true;
            return;
        }

        var forward = string.Equals(button.Tag as string, "forward", StringComparison.OrdinalIgnoreCase);
        var entries = _shellVm.GetHistoryMenuEntries(forward);
        if (entries.Count == 0)
        {
            e.Handled = true;   // 没有历史就不弹空菜单
            return;
        }

        menu.Items.Clear();
        foreach (var entry in entries)
        {
            var item = new MenuItem
            {
                Header = $"{entry.Location.Emoji} {entry.Location.Title}",
                Style = (Style)FindResource("DarkMenuLeafItemStyle"),
            };
            item.Click += (_, _) => _shellVm.GoToHistoryIndex(entry.Index);
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// 从鼠标下的元素往上找「可导航目标」：主页卡片 / 类别卡片 / 侧栏项 / 面包屑，
    /// 以及少数命令按钮（主页、主页设置）。找不到就返回 null，不影响工具页自己的右键菜单。
    /// </summary>
    private ShellLocation? ResolveNavigationTarget(DependencyObject? source)
    {
        if (_shellVm is null) return null;

        for (var node = source; node is not null; node = ParentOf(node))
        {
            if (node is FrameworkElement { DataContext: { } data })
            {
                switch (data)
                {
                    case ToolCard card:
                        return ShellLocation.ForTool(card.Tool);

                    case CategoryCard card:
                        return ShellLocation.ForCategory(card.Node);

                    case NavItem nav:
                        return nav.Tool is { } navTool
                            ? ShellLocation.ForTool(navTool)
                            : nav.Node is { } navNode
                                ? ShellLocation.ForCategory(navNode)
                                : ShellLocation.Home;

                    case BreadcrumbItem crumb:
                        if (crumb.IsSettings) return ShellLocation.Settings;
                        if (crumb.Tool is { } crumbTool) return ShellLocation.ForTool(crumbTool);
                        if (crumb.Node is { } crumbNode)
                            return crumbNode.IsRoot ? ShellLocation.Home : ShellLocation.ForCategory(crumbNode);
                        break;

                    case ShellLocation location:
                        return location;
                }
            }

            // 部分按钮的 DataContext 是 MainViewModel（例如主页设置 / 主页按钮），按命令反查目标。
            if (node is Button button)
            {
                if (ReferenceEquals(button.Command, _shellVm.OpenSettingsCommand)) return ShellLocation.Settings;
                if (ReferenceEquals(button.Command, _shellVm.GoHomeCommand)) return ShellLocation.Home;
                if (ReferenceEquals(button.Command, _shellVm.NavigateParentCommand)) return _shellVm.CurrentParentLocation;
                if (ReferenceEquals(button.Command, _shellVm.OpenToolCommand))
                {
                    return button.CommandParameter switch
                    {
                        ToolCard card => ShellLocation.ForTool(card.Tool),
                        ITool tool => ShellLocation.ForTool(tool),
                        _ => null,
                    };
                }
            }
        }

        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject? node)
    {
        if (node is null) return null;
        if (node is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent is not null) return visualParent;
        }
        return LogicalTreeHelper.GetParent(node);
    }

    // ---------- 全屏（IFullscreenHost） ----------

    /// <summary>当前是不是全屏状态。</summary>
    public bool IsFullscreen => _fullscreen;

    /// <summary>
    /// 进入 / 退出全屏。返回操作之后的状态。
    ///
    /// <para>做法（两步都要）：</para>
    /// <list type="number">
    ///   <item>把标题栏 / 工具条 / 状态栏的行高改成 0、侧边栏列宽改成 0，并把窗口最大化到**整块显示器**；</item>
    ///   <item><b>把 Windows 任务栏真的藏起来</b>（<see cref="TaskbarHider"/>）。
    ///   光靠“铺满 + 置顶”盖不住它 —— 任务栏自己也是置顶窗口，z 序不一定听我们的（v0.9.2 翻车点）。</item>
    /// </list>
    /// <para>退出时全部还原；失活 / 最小化时也会把任务栏还回去（见 <see cref="SyncTaskbar"/>）。</para>
    /// </summary>
    public bool SetFullscreen(bool on)
    {
        if (on == _fullscreen) return _fullscreen;
        if (on) EnterFullscreen();
        else ExitFullscreen();
        return _fullscreen;
    }

    private void EnterFullscreen()
    {
        _restoreState = WindowState;
        _restoreBounds = new Rect(Left, Top, ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : Height);
        _restoreTopmost = Topmost;

        // 藏掉外壳（行高 / 列宽归零，边框跟着一起消失）
        TitleRow.Height = new GridLength(0);
        ToolbarRow.Height = new GridLength(0);
        StatusRow.Height = new GridLength(0);
        CaptureSidebarWidth();     // 先记住用户拖过的宽度，退出全屏时还原（隐藏着就保持隐藏）
        CaptureTabSidebarWidth();
        HideAllLeftChrome();

        _fullscreen = true;                 // 先置位：下面最大化时 WndProc 才会按整块显示器算
        WindowState = WindowState.Normal;   // 先还原，避免“Normal → Maximized”被当成同尺寸而忽略
        WindowState = WindowState.Maximized;
        Topmost = true;                     // 置顶：盖住其它普通窗口；任务栏另外用 Hide 藏掉

        // 直接藏任务栏：此刻 IsActive 可能还没变成 true，所以不能走 SyncTaskbar 的判断。
        // 之后由看门狗每 400ms 补一次（explorer 会把任务栏自己显示回来，见 OnTaskbarWatchTick）。
        TaskbarHider.Hide();
        _taskbarWatch.Start();

        // 窗口最大化后系统会套一个“工作区大小”的 Region（正好把任务栏那 48px 裁掉）→ 底部黑条 / 控制条被裁。
        // 先清一次，再排一次（最大化 / 激活之后系统可能又套上；看门狗每 400ms 还会兜底）。
        ClearFullscreenRegion();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ClearFullscreenRegion));
    }

    private void ExitFullscreen()
    {
        _taskbarWatch.Stop();
        TaskbarHider.Restore();             // 第一件事就把任务栏还回去
        Topmost = _restoreTopmost;

        TitleRow.Height = new GridLength(40);
        ToolbarRow.Height = GridLength.Auto;
        StatusRow.Height = GridLength.Auto;

        _fullscreen = false;                // 再清：还原窗口时又按工作区算
        ApplyLeftDockLayout();              // 按主页设置恢复左侧栏（隐藏着就保持收起的宽度 / 分隔条）
        var restoreState = _restoreState;
        if (restoreState == WindowState.Maximized)
        {
            // ⚠ 不能直接 WindowState = Maximized：进入全屏时窗口本来就是 Maximized，
            // 直接赋同一个值 WPF 不会重新发 WM_GETMINMAXINFO，窗口会保留“整块显示器”的尺寸
            // （任务栏虽然还回来了，但被窗口盖住，看起来像全屏没退干净）。
            // 先回 Normal 再 Maximized，让 WndProc 按工作区重新算一次最大化矩形。
            WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = restoreState;
            if (restoreState == WindowState.Normal && _restoreBounds.Width > 0 && _restoreBounds.Height > 0)
            {
                Left = _restoreBounds.Left;
                Top = _restoreBounds.Top;
                Width = _restoreBounds.Width;
                Height = _restoreBounds.Height;
            }
        }

        // 退出后再兜一次：正常最大化是有任务栏的普通最大化（不是全屏）
        TaskbarHider.Restore();
    }

    /// <summary>开发调试用：将当前界面渲染为 PNG 并退出（由 App 的 YLT_SHOT 环境变量触发）。</summary>
    public void CaptureTo(string path)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, async () =>
        {
            // 调试：YLT_SHOT_DELAY_MS=2000 让截图前多等一会儿（验证全屏工具条 1 秒自动收起等时序用）
            var captureDelay = 1200;
            if (int.TryParse(Environment.GetEnvironmentVariable("YLT_SHOT_DELAY_MS"), out var customDelay)
                && customDelay >= 0)
            {
                captureDelay = Math.Min(customDelay, 30_000);
            }
            await Task.Delay(captureDelay);
            try
            {
                var w = (int)Math.Max(1, ActualWidth);
                var h = (int)Math.Max(1, ActualHeight);
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);

                // 先铺一层窗口底色：RenderTargetBitmap 只渲染传入的视觉树、**不含 Window.Background**，
                // 不铺的话默认主题（内容区透明）在 PNG 里就是透明像素 → 看图软件垫白底，截图看着发白。
                // 这层只影响调试截图，不影响界面本身。
                var background = new DrawingVisual();
                using (var drawing = background.RenderOpen())
                {
                    drawing.DrawRectangle(Background ?? Brushes.Black, null, new Rect(0, 0, w, h));
                }
                rtb.Render(background);

                if (Content is Visual visual) rtb.Render(visual);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(path))
                {
                    encoder.Save(fs);
                }
            }
            catch (Exception ex)
            {
                try { File.WriteAllText(path + ".err.txt", ex.ToString()); } catch { /* 忽略 */ }
            }
            App.RequestExit();   // 截图模式强制退出（不受「关闭=最小化到托盘」影响）
        });
    }
}
