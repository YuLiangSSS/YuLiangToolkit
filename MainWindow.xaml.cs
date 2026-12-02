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





}
