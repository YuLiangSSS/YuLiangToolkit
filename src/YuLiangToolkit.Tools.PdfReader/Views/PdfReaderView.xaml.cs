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

/// <summary>
/// 「PDF 阅读器」的界面后台。这个工具的核心是「PDF 按需渲染 + 自己接管滚动 / 缩放 / 翻页」，所以代码后置比一般功能重：
///
/// <list type="bullet">
///   <item><b>纯逻辑</b>（页怎么排、滚多少、双页怎么配对、惯性怎么衰减、文字怎么搜）全在
///         <see cref="PdfContinuousLayout"/>、<see cref="PdfSpreadLayout"/>、<see cref="PdfInertia"/>、
///         <see cref="PdfTextSearch"/> 里，自检直接断言；</item>
///   <item><b>这里</b>只做必须碰界面的部分：把可见页渲染成 Image、滚动 / 平移偏移、鼠标拖拽 / 惯性、
///         双页翻页动画、缩放、搜索跳页、目录面板、键盘；</item>
///   <item><b>ViewModel</b> 管设置、打开的 PDF、文字层 / 目录、文件关联状态。</item>
/// </list>
///
/// <para><b>「只渲染可见页」</b>：连续模式用 Canvas 摆一条长带，只给视口附近（前后各一屏缓冲）的页创建 Image
/// 并按需渲染，滚出范围的释放掉 —— 大文件也不会把内存吃满；缩放后按新的显示尺寸重新渲染可见页。</para>
///
/// <para><b>「两个轴」</b>：连续模式的阅读轴是纵向（横向模式是水平轴），缩放后另一个轴也能滚；
/// 双页模式放大后可以按住左键拖动平移。偏移量都自己记（不每帧反读 ScrollViewer，原因见
/// docs/dev/pitfalls.md「图片连续阅读器」那条）。</para>
/// </summary>
public partial class PdfReaderView : UserControl
{
    // ---------------------------------------------------------------- 一页的界面对象

    private sealed class PageHost
    {
        public int PageIndex;
        /// <summary>占位底色 + 页码文字 + 渲染出来的 Image。</summary>
        public FrameworkElement Container = null!;
        public Image ImageControl = null!;
        public TextBlock Placeholder = null!;
        public bool Loaded;
        public bool Failed;
        public bool RenderStarted;
    }

    // ---------------------------------------------------------------- 常量

    /// <summary>滚动后延迟多久补一次「可见页渲染 / 离屏释放」（一次滚轮会触发一堆 ScrollChanged）。</summary>
    private const double VisibleRefreshDelayMilliseconds = 120;

    /// <summary>双页翻页滑动动画时长（毫秒）与滑动距离（像素）。</summary>
    private const int SpreadAnimationMilliseconds = 170;
    private const double SpreadSlidePixels = 56;

    /// <summary>拖拽判定阈值：手抖 / 单击不算拖拽。</summary>
    private const double DragThresholdPixels = 4;

    /// <summary>搜索输入防抖（毫秒）：边打字边搜，但不要每个字符都全量扫一遍。</summary>
    private const int SearchDebounceMilliseconds = 280;

    // ---------------------------------------------------------------- 拖动惯性（两个轴）

    private readonly PdfInertia _inertia = new();
    private DispatcherTimer? _inertiaTimer;
    private double _inertiaMainVelocity;
    private double _inertiaCrossVelocity;
    private long _inertiaLastTimestamp;

    /// <summary>「还在滑的残余速度」：下一次拖拽开始时先存下来，松手时叠加（越甩越快）。</summary>
    private double _carriedMainVelocity;
    private double _carriedCrossVelocity;

    // ---------------------------------------------------------------- 连续滚动状态

    private PdfContinuousLayoutResult? _layout;
    private PdfReadMode _builtMode = PdfReadMode.Vertical;
    private bool _horizontal;

    /// <summary>「阅读偏移」的唯一真值（0 = 第一页开头）。</summary>
    private double _readingOffset;

    /// <summary>正在用代码同步右侧滚动条时不回灌滚动位置（防止拖拽 / 滚动时抖动）。</summary>
    private bool _syncingQuickScroll;

    /// <summary>跨轴偏移（纵向模式的水平偏移 / 横向模式的垂直偏移；缩放后可滚）。</summary>
    private double _crossOffset;

    private readonly Dictionary<int, PageHost> _pageHosts = new();
    private readonly Queue<int> _renderQueue = new();
    private readonly HashSet<int> _renderQueued = new();
    private bool _renderDraining;
    private int _generation;

    private int _visibleFirst = -1;
    private int _visibleLast = -1;

    private DispatcherTimer? _visibleRefreshTimer;
    private bool _needsVisibleRefresh;
    private bool _layoutQueued;

    // ---------------------------------------------------------------- 双页翻页状态

    private bool _spreadActive;
    private int _spreadStart;
    private bool _spreadAnimating;
    private bool? _pendingSpreadForward;
    private int _spreadGeneration;
    private PageHost? _spreadLeft;
    private PageHost? _spreadRight;

    /// <summary>双页缩放后的平移（0 = 左上对齐；放大后拖动 / 惯性改它）。</summary>
    private double _spreadPanX;
    private double _spreadPanY;
    private double _spreadContentWidth;
    private double _spreadContentHeight;
    private TranslateTransform? _spreadPanTransform;

    // ---------------------------------------------------------------- 左键拖拽

    private bool _dragging;
    private bool _dragMoved;
    private bool _releasingMouse;
    private Point _dragStart;
    private double _dragStartReading;
    private double _dragStartCross;
    private double _dragStartPanX;
    private double _dragStartPanY;

    // ---------------------------------------------------------------- 文字搜索

    private IReadOnlyList<PdfSearchHit> _searchHits = Array.Empty<PdfSearchHit>();
    private int _searchIndex = -1;
    private DispatcherTimer? _searchDebounceTimer;
    private string? _pendingSearchQuery;

    // ---------------------------------------------------------------- 其他

    private Window? _hostWindow;

    /// <summary>窗口关闭时可能已经拿不到 DataContext，留一份 VM 引用专门用来落盘阅读位置。</summary>
    private PdfReaderViewModel? _vmForClose;

    /// <summary>宿主窗口（外壳）的全屏开关；视图卸载时就置空（别再往上找 Window，那时已经摘下来了）。</summary>
    private IFullscreenHost? _fullscreenHost;

    /// <summary>全屏时鼠标不动多久就把工具条 + 鼠标指针一起藏起来。</summary>
    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(2.5);
    private DispatcherTimer? _idleTimer;
    private DispatcherTimer? _fullscreenHintTimer;

    private bool _unloaded;

    /// <summary>切走工具后再切回来（视图重新挂载）时，从阅读位置记录里恢复「上次读到哪」。</summary>
    private PdfReadingPosition? _restoreOnViewLoad;

    /// <summary>调试 / 截图：滚轮模拟只触发一次（<c>YLT_PDF_WHEEL_SIM</c>）。</summary>
    private bool _wheelSimScheduled;
    private bool _demoStarted;
    private bool _loadingProgrammatically;

    /// <summary>上一次真正搭出界面的文档：打开新 PDF 失败时它不变，就不用重建。</summary>
    private PdfDocumentSession? _builtSession;

    /// <summary>最近一次看到的状态文本（判断要不要弹错误提示）。</summary>
    private string _lastStatusText = "";

    private DispatcherTimer? _errorToastTimer;

    // 重建防重入：重建途中又来的请求排队补跑（不能静默丢，否则界面停在旧模式）
    private bool _building;
    private bool _buildQueued;
    private bool _buildQueuedKeepPage;

    public PdfReaderView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PreviewMouseWheel += OnPreviewMouseWheel;
        PreviewMouseDown += OnPreviewMouseDown;
        PreviewMouseUp += OnPreviewMouseUp;
        PreviewMouseMove += OnPreviewMouseMove;
        LostMouseCapture += OnLostMouseCapture;
        ViewportGrid.SizeChanged += OnViewportSizeChanged;
        SpreadViewport.SizeChanged += OnSpreadViewportSizeChanged;
        ToolbarBorder.SizeChanged += OnToolbarSizeChanged;
    }

    private PdfReaderViewModel? Vm => DataContext as PdfReaderViewModel;

    private PdfReadMode Mode => Vm?.CurrentReadMode ?? PdfReadMode.Vertical;

    /// <summary>当前 DPI 缩放：渲染宽度要按**设备像素**算，否则 125% / 150% 缩放下 PDF 会糊。</summary>
    private double DpiScale
    {
        get
        {
            try
            {
                var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                return scale > 0 ? scale : 1.0;
            }
            catch
            {
                return 1.0;
            }
        }
    }

    // ---------------------------------------------------------------- 连续模式：偏移 / 尺寸

    /// <summary>连续模式下视口在阅读轴上的长度（纵向看高，横向看宽）。</summary>
    private double ReadingViewportLength => _horizontal ? ViewportGrid.ActualWidth : ViewportGrid.ActualHeight;

    /// <summary>连续模式下视口在跨轴上的长度（纵向看宽，横向看高）。</summary>
    private double CrossViewportLength => _horizontal ? ViewportGrid.ActualHeight : ViewportGrid.ActualWidth;

    private double ReadingLength => PdfContinuousLayout.ReadingLength(_layout, _builtMode);

    private double CrossLength => PdfContinuousLayout.CrossLength(_layout, _builtMode);

    /// <summary>当前长带的最大阅读偏移（内容不够一屏时为 0）。</summary>
    private double MaximumOffset => _layout is null
        ? 0
        : PdfContinuousLayout.MaximumOffset(_layout, _builtMode, ViewportGrid.ActualWidth, ViewportGrid.ActualHeight);

    /// <summary>当前长带的最大跨轴偏移（缩放 ≤ 100% 时为 0）。</summary>
    private double MaximumCrossOffset => _layout is null
        ? 0
        : PdfContinuousLayout.MaximumCrossOffset(_layout, _builtMode, ViewportGrid.ActualWidth, ViewportGrid.ActualHeight);

    private double GetReadingOffset() => PdfContinuousLayout.ClampOffset(_readingOffset, MaximumOffset);

    private double GetCrossOffset() => PdfContinuousLayout.ClampOffset(_crossOffset, MaximumCrossOffset);

    // ---------------------------------------------------------------- 生命周期

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;

        if (Vm is not { } vm) return;

        _hostWindow = Window.GetWindow(this);
        if (_hostWindow is not null)
        {
            _hostWindow.PreviewKeyDown -= OnHostPreviewKeyDown;
            _hostWindow.PreviewKeyDown += OnHostPreviewKeyDown;

            // 关窗口 / 退出程序时把最后阅读位置立刻写盘（这条路径不一定会走到 View.Unloaded）
            _hostWindow.Closing -= OnHostWindowClosing;
            _hostWindow.Closing += OnHostWindowClosing;
        }
        _vmForClose = vm;

        vm.PdfPicker = PickPdf;
        vm.DocumentChanged -= OnDocumentChanged;
        vm.DocumentChanged += OnDocumentChanged;
        vm.ModeChanged -= OnModeChanged;
        vm.ModeChanged += OnModeChanged;
        vm.ZoomChanged -= OnZoomChanged;
        vm.ZoomChanged += OnZoomChanged;
        vm.LayoutChanged -= OnLayoutChanged;
        vm.LayoutChanged += OnLayoutChanged;
        vm.TextLayerChanged -= OnTextLayerChanged;
        vm.TextLayerChanged += OnTextLayerChanged;

        // 全屏：ViewModel 只切状态，真正的窗口操作交给外壳（MainWindow 实现了 IFullscreenHost）
        _fullscreenHost = Window.GetWindow(this) as IFullscreenHost;
        vm.FullscreenChanged -= OnFullscreenChanged;
        vm.FullscreenChanged += OnFullscreenChanged;
        if (vm.IsFullscreen) OnFullscreenChanged(vm, true);   // 截图 / 视图重建时同步一次

        UpdateModeChrome();
        UpdateEmptyStatus();
        UpdateSearchChrome();
        UpdateOutlineChrome();
        UpdateTextLayerHint();
        MaybeShowStatusError();

        // 双击 .pdf 启动（文件关联 / 命令行）：先打开它，再搭界面
        if (vm.HasLaunchPdf)
        {
            await RunProgrammaticallyAsync(vm.LoadLaunchPdfAsync);
            if (vm.HasDocument) await BuildAsync(keepPage: false);
            else UpdateEmptyStatus();
            MaybeShowStatusError();
            ApplyFullscreenDebugHooks();
            return;
        }

        if (vm.HasDocument)
        {
            // 视图是被外壳缓存后重新挂回来的：文档还在（VM 没销毁），从阅读位置记录恢复上次读到哪
            _restoreOnViewLoad = vm.ConsumeRestorePosition();
            await BuildAsync(keepPage: true);
            _restoreOnViewLoad = null;
            ApplyFullscreenDebugHooks();
            return;
        }

        if (_demoStarted) return;
        _demoStarted = true;

        // 开发 / 截图：YLT_PDF_DEMO=1 → 生成演示 PDF；YLT_PDF_OPEN=路径 → 直接打开指定 PDF
        await RunProgrammaticallyAsync(vm.TryStartDemoAsync);
        if (!vm.HasDocument) await RunProgrammaticallyAsync(vm.TryOpenFromEnvironmentAsync);

        if (vm.HasDocument) await BuildAsync(keepPage: false);
        else
        {
            UpdateEmptyStatus();
            UpdateOutlineChrome();
        }

        MaybeShowStatusError();
        ApplyDebugUiHooks();
        ApplyFullscreenDebugHooks();
    }

}
