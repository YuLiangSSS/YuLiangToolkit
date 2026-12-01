using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.Rendering;
using YuLiangToolkit.App.Themes;
using YuLiangToolkit.App.Views;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Effects;
using YuLiangToolkit.Core.Input;
using YuLiangToolkit.Core.Maintenance;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Services;
using YuLiangToolkit.Core.Shell;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Core.Tools;

// 避开 System.Windows.ThemeMode（WPF 自带的同名枚举）：本文件的 ThemeMode 一律指外壳的深浅模式
using ThemeMode = YuLiangToolkit.App.Themes.ThemeMode;

namespace YuLiangToolkit.App.ViewModels;

/// <summary>侧边栏导航项：首页 / 根层类别 / 根层工具（快捷模式里是首页 + 用户挑的工具）。</summary>
public class NavItem
{
    public string Title { get; }
    public string Emoji { get; }
    public ITool? Tool { get; }

    /// <summary>根层类别节点（工具项 / 首页为 null）。</summary>
    public ToolCatalogNode? Node { get; }

    /// <summary>首页项：既不是工具也不是类别。</summary>
    public bool IsHome => Tool is null && Node is null;

    /// <summary>
    /// 是不是「快捷功能栏」里的用户自定义项（首页固定项为 false）。
    /// 界面只给这些项显示 ✕ 移除按钮和 ⋮ 拖拽把手；完整功能列表里不显示。
    /// </summary>
    public bool IsQuickEntry { get; }

    private readonly Action _navigate;

    public NavItem(string title, string emoji, ITool? tool, Action navigate)
        : this(title, emoji, tool, null, navigate)
    {
    }

    public NavItem(string title, string emoji, ITool? tool, ToolCatalogNode? node, Action navigate,
        bool isQuickEntry = false)
    {
        Title = title;
        Emoji = emoji;
        Tool = tool;
        Node = node;
        IsQuickEntry = isQuickEntry;
        _navigate = navigate;
    }

    public void Navigate() => _navigate();
}

/// <summary>当前页面类型：主页 / 类别页 / 工具页 / 主页设置页（决定卡片墙、面包屑、侧边栏选中态）。</summary>
public enum ShellPageKind
{
    Home,
    Category,
    Tool,

    /// <summary>主页设置页（v0.26.0 起从独立小窗改成页面，面包屑「主页 › 主页设置」）。</summary>
    Settings,
}

/// <summary>「← / →」右键历史菜单里的一项：历史下标 + 那一页的位置。</summary>
public readonly record struct HistoryMenuEntry(int Index, ShellLocation Location);

/// <summary>
/// 主窗口视图模型：管理侧边栏、目录树导航（主页 / 类别页 / 工具页 / 主页设置页）、面包屑、主页搜索排序、光标特效设置。
///
/// <para><b>目录结构</b>：工具可以声明任意层级的 <see cref="ITool.CategoryPath"/>，由
/// <see cref="ToolCatalog"/> 建树。主页显示「根层类别卡片 + 根层工具卡片」；
/// 点类别卡片进类别页（可继续下钻子类别）；顶部工具条的可点击面包屑由 <see cref="Breadcrumbs"/> 生成。
/// 没有声明 CategoryPath 的老工具仍然直接挂在主页根层，行为不变。</para>
///
/// <para><b>主页状态存哪</b>：搜索词只留在内存（重启不保留，免得下次打开发现“我的功能不见了”）；
/// 排序方式、每个功能的“上次使用时间”、界面主题、光标特效（自动 / 点击）存进 <c>Config\shell\config.json</c>
/// （见 <see cref="ShellConfig"/>，外壳也算一个“功能”，所以同样走 <see cref="ToolConfig"/> 自动落盘）。</para>
/// </summary>
public class MainViewModel : ObservableObject
{
    /// <summary>外壳自己的功能 Id（配置放在 Config\shell\ 下）。</summary>
    private const string ShellToolId = "shell";

    private readonly ToolConfigStore _shellStore;
    private readonly ShellConfig _shell;

    /// <summary>本次启动实际应用的渲染 GPU 模式（v0.96.0）：用来判断设置改过之后要不要重启。</summary>
    private ShellRenderGpu _renderGpuAppliedAtStartup;

    /// <summary>写 Windows 图形首选项失败时的原因（成功为 null）。</summary>
    private string? _renderGpuWriteError;

    /// <summary>检测到的显卡列表文案（构造时枚举一次；DXGI 只读，失败就是空）。</summary>
    private string _renderGpuAdapterText = string.Empty;

    /// <summary>
    /// 开发 / 截图用的临时主题覆盖（环境变量 <c>YLT_THEME=liquid-glass</c>）。
    /// 有覆盖时只影响本次运行、**不写配置**；用户在设置里点一次主题就清掉覆盖、改回正常持久化。
    /// </summary>
    private UiTheme? _themeOverride;
    private readonly List<ToolCard> _allCards = new();
    private readonly Dictionary<string, ToolCard> _cardById = new(StringComparer.OrdinalIgnoreCase);
    private bool _syncingNav;

    /// <summary>当前活动标签页（每个标签页有自己的导航历史与搜索词）。</summary>
    private ToolTab? _activeTab;

    /// <summary>
    /// 左侧两个栏的先后顺序：true = 标签栏在「功能列表」左边（标签栏后打开时默认这样，
    /// 新栏从最左边出现、把原来的栏往右挤）；false = 功能列表在标签栏左边。
    /// 只在本次运行里记，重启后默认标签栏在外侧。
    /// </summary>
    private bool _tabSidebarLeftOfSidebar = true;

    /// <summary>标签页不设上限：每个标签只是一份导航状态，真正的工具视图仍由 12 个缓存槽控制。</summary>
    /// <summary>true = 正在按历史后退 / 前进或切换标签，此时访问页面不要再往历史里记一条。</summary>
    private bool _replayingHistory;

    /// <summary>目录树根节点（「主页」）。</summary>
    private ToolCatalogNode _catalogRoot = null!;

    /// <summary>类别页 / 主页当前所在的节点。</summary>
    private ToolCatalogNode _currentNode = null!;

    /// <summary>工具页：当前工具与它所属的类别节点。</summary>
    private ITool? _currentTool;
    private ToolCatalogNode _currentToolNode = null!;

    private ShellPageKind _pageKind = ShellPageKind.Home;

    /// <summary>设置页里的「自动效果」勾选项（清单驱动，见 <see cref="CursorEffects"/>）。</summary>
    public IReadOnlyList<ShellEffectOption> AutoEffectOptions { get; private set; } = Array.Empty<ShellEffectOption>();

    /// <summary>设置页里的「点击效果」勾选项（可多选；与自动效果互不影响）。</summary>
    public IReadOnlyList<ShellEffectOption> ClickEffectOptions { get; private set; } = Array.Empty<ShellEffectOption>();

    /// <summary>
    /// 主页设置页底部「清理缓存 / 重建配置」两块面板（v0.39.0）。
    /// 列表按「已发现工具」现算，所以以后新增的工具自动覆盖，不需要改设置页（详见 <see cref="MaintenanceViewModel"/>）。
    /// </summary>
    public MaintenanceViewModel Maintenance { get; }

    /// <summary>
    /// 主页设置 →「AI 设置」面板（全局 Key / 地址 / 模型 + 按工具启用列表）。
    /// <para>列表由工具实现的 <c>IAiTool</c> 自动发现；以后新增 AI 工具不用改设置页。</para>
    /// </summary>
    public AiSettingsViewModel Ai { get; }

    /// <summary>
    /// 全程序的全局快捷键汇总（主页设置 → 快捷键用）。
    /// <para>数据来自各工具实现的 <see cref="IShortcutProvider"/>；外壳启动时把引擎与它接上
    /// （见 <see cref="ShortcutHub"/>），工具增删快捷键后它会自己重扫。</para>
    /// </summary>
    public ShortcutRegistry ShortcutRegistry { get; } = new();

    public ObservableCollection<NavItem> NavItems { get; } = new();

    /// <summary>全部已发现的功能（未过滤）。</summary>
    public ObservableCollection<ITool> Tools { get; } = new();

    /// <summary>当前页实际展示的工具卡片（已按搜索词过滤 + 按当前排序方式排好）。</summary>
    public ObservableCollection<ToolCard> ToolCards { get; } = new();

    /// <summary>当前页实际展示的类别卡片（主页 = 根层类别；类别页 = 子类别；搜索时为空）。</summary>
    public ObservableCollection<CategoryCard> CategoryCards { get; } = new();

    /// <summary>顶部工具条的可点击面包屑（主页永远有；类别 / 工具层级按路径生成）。</summary>
    public ObservableCollection<BreadcrumbItem> Breadcrumbs { get; } = new();

    /// <summary>所有打开的标签页（至少一个；顺序就是标签栏显示顺序）。</summary>
    public ObservableCollection<ToolTab> ToolTabs { get; } = new();

    /// <summary>所有功能用到的标签（去重排序），用于主页“快速筛选”。</summary>
    public IReadOnlyList<string> AllTags { get; }

    // ---------- 页面 / 标题 ----------

    private object? _currentView;
    public object? CurrentView
    {
        get => _currentView;
        private set => Set(ref _currentView, value);
    }

    private NavItem? _selectedNavItem;
    public NavItem? SelectedNavItem
    {
        get => _selectedNavItem;
        set
        {
            if (Set(ref _selectedNavItem, value) && !_syncingNav) value?.Navigate();
        }
    }

    private string _statusText = "";
    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    private string _currentTitle = "工具集主页";
    /// <summary>当前页面标题（主页 / 类别名 / 工具名；窗口标题与调试用）。</summary>
    public string CurrentTitle
    {
        get => _currentTitle;
        private set => Set(ref _currentTitle, value);
    }

    // ---------- 浏览器式导航历史（后退 / 前进） ----------

    /// <summary>能不能后退（工具条 ← 按钮的 IsEnabled；当前标签页没有上一页时为 false）。</summary>
    public bool CanGoBack => _activeTab?.History.CanGoBack ?? false;

    /// <summary>能不能前进（工具条 → 按钮的 IsEnabled；当前标签页没有下一页时为 false）。</summary>
    public bool CanGoForward => _activeTab?.History.CanGoForward ?? false;

    /// <summary>当前活动标签页（切换标签 / 新建 / 关闭都由外壳维护）。</summary>
    public ToolTab? ActiveTab => _activeTab;

    /// <summary>标签页功能总开关（主页设置 → 界面布局 → 工具标签页，默认开）。</summary>
    public bool ToolTabsEnabled
    {
        get => _shell.ToolTabsEnabled;
        set
        {
            if (_shell.ToolTabsEnabled == value) return;
            _shell.ToolTabsEnabled = value;
            if (value && ShowSidebar && _shell.TabPlacement == ToolTabPlacement.Left)
            {
                // 重新打开标签栏 = 新栏从最左边出现
                TabSidebarLeftOfSidebar = true;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowTopTabs));
            OnPropertyChanged(nameof(ShowLeftTabs));
            OnPropertyChanged(nameof(ToolTabSettingsEnabled));
            OnPropertyChanged(nameof(LeftDockOrderText));
        }
    }

    /// <summary>标签栏位置选项（上方 / 左侧）。</summary>
    public IReadOnlyList<OptionItem<ToolTabPlacement>> ToolTabPlacementOptions { get; } = OptionItem.From(
        (ToolTabPlacement.Top, "上方标签栏"),
        (ToolTabPlacement.Left, "左侧标签栏"));

    /// <summary>当前标签栏位置（改一下立即重排，自动保存）。</summary>
    public OptionItem<ToolTabPlacement> SelectedToolTabPlacement
    {
        get => OptionItem<ToolTabPlacement>.Find(ToolTabPlacementOptions, _shell.TabPlacement)
               ?? ToolTabPlacementOptions[0];
        set
        {
            if (value is null || _shell.TabPlacement == value.Value) return;
            _shell.TabPlacement = value.Value;
            if (value.Value == ToolTabPlacement.Left && ShowSidebar)
            {
                // 切到左侧 = 标签栏刚出现，放到最左边
                TabSidebarLeftOfSidebar = true;
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowTopTabs));
            OnPropertyChanged(nameof(ShowLeftTabs));
            OnPropertyChanged(nameof(LeftDockOrderText));
        }
    }

    /// <summary>顶部标签栏是否显示（总开关开 + 位置 = 上方）。</summary>
    public bool ShowTopTabs => ToolTabsEnabled && _shell.TabPlacement == ToolTabPlacement.Top;

    /// <summary>左侧标签栏是否显示（总开关开 + 位置 = 左侧）。</summary>
    public bool ShowLeftTabs => ToolTabsEnabled && _shell.TabPlacement == ToolTabPlacement.Left;

    /// <summary>设置页里标签页相关控件是否可改位置（总开关开着才让选位置）。</summary>
    public bool ToolTabSettingsEnabled => ToolTabsEnabled;

    /// <summary>左侧两个栏的先后（见 <see cref="_tabSidebarLeftOfSidebar"/>）。</summary>
    public bool TabSidebarLeftOfSidebar
    {
        get => _tabSidebarLeftOfSidebar;
        private set
        {
            if (Set(ref _tabSidebarLeftOfSidebar, value))
            {
                OnPropertyChanged(nameof(LeftDockOrderText));
            }
        }
    }

    /// <summary>设置页里解释左侧两个栏谁在左边的一句话。</summary>
    public string LeftDockOrderText => ShowLeftTabs && ShowSidebar
        ? (TabSidebarLeftOfSidebar
            ? "当前顺序：标签栏在左，功能列表在右。"
            : "当前顺序：功能列表在左，标签栏在右。")
        : "";

    /// <summary>是否显示顶部面包屑（主页设置里可开，默认关）。</summary>
    public bool ShowBreadcrumb
    {
        get => _shell.ShowBreadcrumb;
        set
        {
            if (_shell.ShowBreadcrumb == value) return;
            _shell.ShowBreadcrumb = value;
            OnPropertyChanged();
        }
    }

    /// <summary>当前是不是主页。</summary>
    public bool IsHomePage => _pageKind == ShellPageKind.Home;

    /// <summary>当前是不是类别页。</summary>
    public bool IsCategoryPage => _pageKind == ShellPageKind.Category;

    /// <summary>当前是不是工具页。</summary>
    public bool IsToolPage => _pageKind == ShellPageKind.Tool;

    /// <summary>当前是不是「主页设置」页（v0.26.0 起设置是页面而不是独立小窗）。</summary>
    public bool IsSettingsPage => _pageKind == ShellPageKind.Settings;

    // ---------- 类别页标题区 ----------

    private string _currentNodeName = "工具集主页";
    public string CurrentNodeName
    {
        get => _currentNodeName;
        private set => Set(ref _currentNodeName, value);
    }

    private string _currentNodeEmoji = "🏠";
    public string CurrentNodeEmoji
    {
        get => _currentNodeEmoji;
        private set => Set(ref _currentNodeEmoji, value);
    }

    private string _currentNodeDescription = "";
    public string CurrentNodeDescription
    {
        get => _currentNodeDescription;
        private set
        {
            if (Set(ref _currentNodeDescription, value)) OnPropertyChanged(nameof(HasCurrentNodeDescription));
        }
    }

    /// <summary>当前类别有没有描述（没有就不显示那行，别留一条空白）。</summary>
    public bool HasCurrentNodeDescription => !string.IsNullOrWhiteSpace(_currentNodeDescription);

    private string _currentNodeSummary = "";
    /// <summary>类别页标题右侧的统计文案，例如「共 4 个工具 · 2 个子分类」。</summary>
    public string CurrentNodeSummary
    {
        get => _currentNodeSummary;
        private set => Set(ref _currentNodeSummary, value);
    }

    // ---------- 搜索 ----------

    private string _searchText = "";

    /// <summary>
    /// 搜索词：空格分隔多个关键词（都要命中）。匹配名称 / 分类 / 标签 / 描述 / Id。
    /// 主页有搜索词时在**全部工具**里扁平过滤（被收进类别的工具同样能搜到）；类别页则在本类别子树里过滤。
    /// </summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!Set(ref _searchText, value)) return;
            if (_activeTab is not null) _activeTab.SearchText = value;
            OnPropertyChanged(nameof(HasSearchText));
            OnPropertyChanged(nameof(ShowTagBar));
            RefreshToolCards();
        }
    }

    /// <summary>搜索框里有没有内容（用来显示“清空”按钮）。</summary>
    public bool HasSearchText => !string.IsNullOrWhiteSpace(_searchText);

    /// <summary>没在搜索、且设置里没关掉标签墙时，才显示标签快捷筛选条（有搜索词时让位给结果）。</summary>
    public bool ShowTagBar => !HasSearchText && ShowHomeTags;

    private string _filterSummary = "";
    /// <summary>搜索框右侧计数，例如 "匹配 2 / 12 个功能"。</summary>
    public string FilterSummary
    {
        get => _filterSummary;
        private set => Set(ref _filterSummary, value);
    }

    private bool _hasNoResults;
    /// <summary>当前页没有可显示的内容（显示空状态提示）。</summary>
    public bool HasNoResults
    {
        get => _hasNoResults;
        private set => Set(ref _hasNoResults, value);
    }

    private string _noResultHint = "";
    public string NoResultHint
    {
        get => _noResultHint;
        private set => Set(ref _noResultHint, value);
    }

    private bool _showCategoryCards;
    /// <summary>当前页要不要显示类别卡片区（有类别且不在搜索中）。</summary>
    public bool ShowCategoryCards
    {
        get => _showCategoryCards;
        private set => Set(ref _showCategoryCards, value);
    }

    private bool _showToolCards;
    /// <summary>当前页要不要显示工具卡片区。</summary>
    public bool ShowToolCards
    {
        get => _showToolCards;
        private set => Set(ref _showToolCards, value);
    }

    private string _toolSectionTitle = "全部功能";
    /// <summary>工具卡片区的小标题（全部功能 / 搜索结果 / 工具）。</summary>
    public string ToolSectionTitle
    {
        get => _toolSectionTitle;
        private set => Set(ref _toolSectionTitle, value);
    }

    // ---------- 主页标签墙（v0.33.0：3 行 + 横向滚动 / 展开 / 设置里可隐藏） ----------

    /// <summary>
    /// 截图 / 调试用：<c>YLT_HOME_TAGS=hidden</c> 临时隐藏标签墙（看设置里关掉后的样子），
    /// <c>YLT_HOME_TAGS=expanded</c> 临时展开；只影响本次运行、**不写配置**。
    /// </summary>
    private bool? _homeTagsVisibleOverride;

    /// <summary>
    /// 主页「快速筛选」标签墙要不要显示（「主页设置 → 主页显示」；读写
    /// <see cref="ShellConfig.ShowHomeTags"/>，自动落盘）。关掉后整块标签墙隐藏，
    /// 搜索框仍然能按标签搜到功能（标签本身还是卡片搜索索引的一部分）。
    /// </summary>
    public bool ShowHomeTags
    {
        get => _homeTagsVisibleOverride ?? _shell.ShowHomeTags;
        set
        {
            // 用户在设置页手动改过 → 以配置为准，清掉截图 / 调试用的临时覆盖
            var hadOverride = _homeTagsVisibleOverride is not null;
            _homeTagsVisibleOverride = null;

            if (_shell.ShowHomeTags == value)
            {
                if (!hadOverride) return;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ShowTagBar));
                return;
            }

            _shell.ShowHomeTags = value;
            if (!value) IsTagBarExpanded = false;   // 藏起来时顺手收起，免得下次显示直接是一大坨
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowTagBar));
        }
    }

    // ---------- 左侧「功能列表」栏（v0.66.0：可拖宽 + 设置里可隐藏） ----------

    /// <summary>
    /// 是否显示左侧「功能列表」栏（「主页设置 → 界面布局」里的开关；读写
    /// <see cref="ShellConfig.ShowSidebar"/>，自动落盘）。主窗口监听这个属性来收起 / 展开侧边栏与分隔条。
    /// </summary>
    public bool ShowSidebar
    {
        get => _shell.ShowSidebar;
        set
        {
            if (_shell.ShowSidebar == value) return;
            var wasVisible = _shell.ShowSidebar;
            _shell.ShowSidebar = value;

            // 「后打开的栏从最左边出现」：标签栏已经开着时再打开功能列表，
            // 功能列表放到左边、标签栏往右让。
            if (value && !wasVisible && ShowLeftTabs)
            {
                TabSidebarLeftOfSidebar = false;
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowQuickSidebarDragHint));
            OnPropertyChanged(nameof(LeftDockOrderText));
        }
    }

    // ---------- 左侧「快捷功能栏」（v0.88.0：可自定义常用功能 + 拖拽排序） ----------

    /// <summary>
    /// 是否启用左侧「快捷功能栏」（「主页设置 → 界面布局」里的开关；读写
    /// <see cref="ShellConfig.QuickSidebarEnabled"/>，自动落盘）。
    /// <para>启用后侧栏只显示「首页 + 快捷栏里的工具」，关掉立即恢复完整功能列表
    /// （快捷栏内容仍保留在配置里，下次打开还在）。</para>
    /// </summary>
    public bool QuickSidebarEnabled
    {
        get => _shell.QuickSidebarEnabled;
        set
        {
            if (_shell.QuickSidebarEnabled == value) return;
            _shell.QuickSidebarEnabled = value;
            RebuildNavItems();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsQuickSidebarMode));
        }
    }

    /// <summary>当前是不是快捷功能栏模式（侧栏标题 / 主页拖拽提示等绑定用）。</summary>
    public bool IsQuickSidebarMode => _shell.QuickSidebarEnabled;

    /// <summary>侧栏标题：完整模式「功能列表」，快捷模式「快捷功能」。</summary>
    public string SidebarTitle => IsQuickSidebarMode ? "快捷功能" : "功能列表";

    /// <summary>侧栏标题的鼠标提示（说明怎么往快捷栏里放功能）。</summary>
    public string SidebarHeaderToolTip => IsQuickSidebarMode
        ? "快捷功能栏：从主页按住功能卡片拖到这里添加；拖动条目右侧的 ⋮ 调整顺序；点 ✕ 移除（主页设置里可关掉）"
        : "全部功能列表：首页、根层分类与根层工具；可在主页设置 → 界面布局里换成「快捷功能栏」";

    /// <summary>快捷栏里配置了几个功能（只看配置，缺插件的旧 Id 会在启动时被清掉）。</summary>
    public int QuickSidebarCount => _shell.QuickSidebarTools.Count;

    /// <summary>快捷栏为空的提示（只在快捷模式且一个功能都没放时显示）。</summary>
    public bool ShowQuickSidebarEmptyHint => IsQuickSidebarMode && QuickSidebarCount == 0;

    /// <summary>主页 / 分类页上那句「可以拖到左侧快捷栏」的提示要不要显示。</summary>
    public bool ShowQuickSidebarDragHint => IsQuickSidebarMode && ShowSidebar;

    /// <summary>设置页里的快捷栏状态文案（几个功能 / 怎么操作）。</summary>
    public string QuickSidebarSummary => !IsQuickSidebarMode
        ? "关掉时显示完整的功能列表；打开后左侧只保留你放进去的常用功能，随时可以关掉恢复。"
        : QuickSidebarCount == 0
            ? "快捷栏里还没有功能：回到主页，按住功能卡片拖到左侧即可添加。"
            : $"快捷栏里已有 {QuickSidebarCount} 个功能：在左侧栏拖动条目右侧的 ⋮ 调整顺序，点 ✕ 移除。";

    /// <summary>
    /// 把某个工具插入 / 移动到快捷栏的指定位置（下拉点 = 快捷项内部下标，0 ~ 当前数量）。
    /// <para>返回是否真的改变了顺序。拖拽落点由主窗口按鼠标位置算好后传进来；
    /// 拖进来的工具已经在快捷栏里时就是重排，不会出现重复项（顺序纯逻辑见 <see cref="QuickSidebarList"/>）。</para>
    /// </summary>
    public bool InsertOrMoveQuickTool(string? toolId, int insertIndex)
    {
        if (string.IsNullOrWhiteSpace(toolId)) return false;

        var tool = Tools.FirstOrDefault(t =>
            string.Equals(t.Id, toolId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (tool is null) return false;

        var current = _shell.QuickSidebarTools;
        var next = QuickSidebarList.Move(current, tool.Id, insertIndex);
        if (SameOrder(current, next)) return false;

        _shell.QuickSidebarTools = next;
        RebuildNavItems();
        return true;
    }

    /// <summary>从快捷栏移除一个工具（点条目上的 ✕）；返回是否确实移除了。</summary>
    public bool RemoveToolFromQuickSidebar(string? toolId)
    {
        var current = _shell.QuickSidebarTools;
        var next = QuickSidebarList.Remove(current, toolId);
        if (SameOrder(current, next)) return false;

        _shell.QuickSidebarTools = next;
        RebuildNavItems();
        return true;
    }

    /// <summary>按当前模式重建侧栏项（完整列表 / 快捷栏），并恢复「当前页面」对应的选中项。</summary>
    private void RebuildNavItems()
    {
        _syncingNav = true;
        try
        {
            NavItems.Clear();
            NavItems.Add(new NavItem("首页", "🏠", null, GoHome));

            if (IsQuickSidebarMode)
            {
                foreach (var tool in ResolveQuickTools())
                {
                    var t = tool;
                    NavItems.Add(new NavItem(t.Name, t.EmojiIcon, t, null, () => OpenTool(t), isQuickEntry: true));
                }
            }
            else
            {
                foreach (var category in _catalogRoot.Children)
                {
                    var node = category;
                    NavItems.Add(new NavItem(category.Name, category.EmojiIcon, null, node,
                        () => NavigateToNode(node)));
                }
                foreach (var tool in _catalogRoot.Tools)
                {
                    var t = tool;
                    NavItems.Add(new NavItem(t.Name, t.EmojiIcon, t, () => OpenTool(t)));
                }
            }

            // 重建会清掉旧对象，按当前页面重新选一遍；设置页不选任何项
            SelectedNavItem = FindSelectedNavForCurrentPage();
        }
        finally
        {
            _syncingNav = false;
        }

        OnPropertyChanged(nameof(SidebarTitle));
        OnPropertyChanged(nameof(SidebarHeaderToolTip));
        OnPropertyChanged(nameof(QuickSidebarCount));
        OnPropertyChanged(nameof(ShowQuickSidebarEmptyHint));
        OnPropertyChanged(nameof(ShowQuickSidebarDragHint));
        OnPropertyChanged(nameof(QuickSidebarSummary));
    }

    /// <summary>按配置里的 Id 顺序把快捷栏工具实例找出来（找不到的跳过，例如插件被删了）。</summary>
    private IEnumerable<ITool> ResolveQuickTools()
    {
        foreach (var id in _shell.QuickSidebarTools)
        {
            var tool = Tools.FirstOrDefault(t =>
                string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
            if (tool is not null) yield return tool;
        }
    }

    /// <summary>重建侧栏后，当前页面应该选中哪一项。</summary>
    private NavItem? FindSelectedNavForCurrentPage() => _pageKind switch
    {
        ShellPageKind.Home => NavItems.FirstOrDefault(n => n.IsHome),
        ShellPageKind.Category => FindNavItemForNode(_currentNode),
        ShellPageKind.Tool when _currentTool is { } tool => FindNavItemForTool(tool),
        _ => null,
    };

    private static bool SameOrder(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    // ---------- 工具页分隔条提示线（v0.42.0：平时可调成看不见 / 淡淡一条 / 实心蓝线） ----------

    /// <summary>
    /// 「分隔条提示线」透明度（0~100，主页设置 → 界面布局里的滑块）。读写
    /// <see cref="ShellConfig.PaneSplitterHintOpacity"/>；0 = 鼠标不在上面时完全看不见，
    /// 100 = 一直显示一条实心蓝线。改一下立刻推给所有工具页（<see cref="PaneSplitterSettings"/>）。
    /// </summary>
    public double SplitterHintOpacity
    {
        get => Math.Clamp(_shell.PaneSplitterHintOpacity * 100, 0, 100);
        set
        {
            var normalized = Math.Round(Math.Clamp(value, 0, 100)) / 100;
            if (Math.Abs(_shell.PaneSplitterHintOpacity - normalized) < 0.0005) return;
            _shell.PaneSplitterHintOpacity = normalized;
            PaneSplitterSettings.SetRestOpacity(normalized);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SplitterHintOpacityText));
        }
    }

    /// <summary>滑块右边的百分比文案（例如「18%」）。</summary>
    public string SplitterHintOpacityText => $"{Math.Round(SplitterHintOpacity)}%";

    /// <summary>
    /// 把配置里的「提示线透明度」推给所有工具页的分隔条。
    /// 启动时调一次；「重建配置（主页 / 外壳设置）」把配置原地改回默认后也要调一次。
    /// </summary>
    public void ApplyPaneSplitterHintOpacity()
        => PaneSplitterSettings.SetRestOpacity(_shell.PaneSplitterHintOpacity);

    private bool _isTagBarExpanded;

    /// <summary>
    /// 标签墙当前是不是「展开全部」（只存内存、不写配置：应用启动时默认还是 3 行；
    /// 本次运行里切来切去会记住，回到主页不强制收起）。
    /// </summary>
    public bool IsTagBarExpanded
    {
        get => _isTagBarExpanded;
        private set
        {
            if (!Set(ref _isTagBarExpanded, value)) return;
            OnPropertyChanged(nameof(TagBarToggleText));
            OnPropertyChanged(nameof(TagBarToggleToolTip));
        }
    }

    /// <summary>展开 / 收起按钮的文案（展开 = 铺开全部标签，收起 = 回到 3 行 + 横向滚动）。</summary>
    public string TagBarToggleText => _isTagBarExpanded ? "收起 ▴" : "展开全部 ▾";

    /// <summary>展开 / 收起按钮的鼠标提示。</summary>
    public string TagBarToggleToolTip => _isTagBarExpanded
        ? "收起标签，回到 3 行 + 横向滚动"
        : "一次性铺开全部标签（按原来的换行方式），再点一下收起";

    /// <summary>标签数量文案（标签墙标题行右侧，例如「共 151 个标签」）。</summary>
    public string TagCountText => $"共 {AllTags.Count} 个标签";

    // ---------- 排序 ----------

    /// <summary>排序下拉框选项。</summary>
    public IReadOnlyList<OptionItem<ToolSortMode>> SortOptions { get; } = OptionItem.From(
        (ToolSortMode.Default, "默认顺序"),
        (ToolSortMode.RecentlyUsed, "最近使用"),
        (ToolSortMode.NameAsc, "名称 A→Z"),
        (ToolSortMode.NameDesc, "名称 Z→A"),
        (ToolSortMode.Category, "按分类"));

    /// <summary>当前排序（改一下即写入 Config\shell\config.json，重启后保持）。</summary>
    public OptionItem<ToolSortMode> SelectedSort
    {
        get => OptionItem<ToolSortMode>.Find(SortOptions, _shell.SortMode) ?? SortOptions[0];
        set
        {
            if (value is null || value.Value == _shell.SortMode) return;
            _shell.SortMode = value.Value;   // 属性变更 → 框架自动落盘
            OnPropertyChanged();
            RefreshToolCards();
        }
    }

    // ---------- 光标特效（自动效果 / 点击效果，v0.26.0） ----------
    //
    // 两套特效完全独立、各自可多选（清单见 Core/Effects/CursorEffects.cs）：
    //   自动效果：particle-trail 粒子拖尾 / cursor-glow 鼠标散光；
    //   点击效果：particle-burst 粒子爆炸 / dispersion 散光扩散 / glow-flash 光晕闪烁 / invert-circle 反色圆环。
    // 勾选状态存进 Config\shell\config.json 的 autoEffects / clickEffects（字符串数组）。
    // 设置页按清单自动渲染，以后加新特效不用改设置页 XAML。

    /// <summary>自动效果 Id 列表（逗号分隔，绑给 <c>ParticleOverlay.AutoEffects</c>）。</summary>
    public string AutoEffectIds => CursorEffects.Join(SelectedEffectIds(AutoEffectOptions));

    /// <summary>点击效果 Id 列表（逗号分隔，绑给 <c>ParticleOverlay.ClickEffects</c>）。</summary>
    public string ClickEffectIds => CursorEffects.Join(SelectedEffectIds(ClickEffectOptions));

    /// <summary>
    /// 当前勾选里有没有「粒子类」效果（拖尾 / 爆炸）—— 设置页用它决定「粒子颜色」卡是否可用：
    /// 只开散光 / 闪光时，粒子颜色没有意义，置灰即可。
    /// </summary>
    public bool HasParticleEffectSelected
        => IsEffectSelected(AutoEffectOptions, CursorEffects.ParticleTrail)
           || IsEffectSelected(ClickEffectOptions, CursorEffects.ParticleBurst);

    /// <summary>构建特效勾选项 + 迁移老配置（老版本只有 <c>showParticles</c> 布尔开关）。</summary>
    private void InitializeEffects()
    {
        // 老配置没有 autoEffects / clickEffects 字段时：沿用老的 showParticles 语义
        // （开 = 粒子拖尾 + 粒子爆炸；关 = 两个都空），保证升级后行为不变。
        var fallbackAuto = _shell.ShowParticles
            ? CursorEffects.DefaultSelection(CursorEffectTrigger.Auto)
            : Array.Empty<string>();
        var fallbackClick = _shell.ShowParticles
            ? CursorEffects.DefaultSelection(CursorEffectTrigger.Click)
            : Array.Empty<string>();

        var auto = CursorEffects.Normalize(_shell.AutoEffects, CursorEffectTrigger.Auto, fallbackAuto);
        var click = CursorEffects.Normalize(_shell.ClickEffects, CursorEffectTrigger.Click, fallbackClick);

        // 立刻写回配置：老配置文件在这一步补上两个数组字段（之后不再靠 showParticles 迁移）。
        _shell.AutoEffects = auto.ToList();
        _shell.ClickEffects = click.ToList();

        // 每个特效的参数滑块直接挂到它自己的 ShellEffectOption 上：设置页把滑块嵌在勾选框下面，
        // 只有勾选了该特效才显示（v0.37.3 起不再把所有参数堆在卡片底部）。
        var autoSliders = BuildAutoEffectSliders();
        var clickSliders = BuildClickEffectSliders();

        AutoEffectOptions = BuildEffectOptions(CursorEffectTrigger.Auto, auto, autoSliders);
        ClickEffectOptions = BuildEffectOptions(CursorEffectTrigger.Click, click, clickSliders);
    }

    /// <summary>
    /// 当前特效参数（绑给 <c>ParticleOverlay.Tuning</c>）：任何滑块一改就通知，渲染层立即生效。
    /// 值从配置读，越界 / 手改坏的值由 <see cref="CursorEffectTuning.Normalized"/> 兜住。
    /// </summary>
    public CursorEffectTuning EffectTuning => new CursorEffectTuning(
        _shell.TrailParticleCount,
        _shell.TrailParticleSize,
        _shell.CursorGlowRadius,
        _shell.BurstParticleCount,
        _shell.BurstRange,
        _shell.DispersionRadius,
        _shell.GlowFlashRadius,
        _shell.InvertCircleRadius,
        _shell.InvertCircleOverlapCancels).Normalized();

    /// <summary>
    /// 反色圆环：两个圆重叠时，重叠处是否**再反一次变回正色**（主页设置「反色圆环」参数下面的复选框）。
    /// 写配置并通知渲染层（<see cref="EffectTuning"/>）立即生效；关掉 = 后触发的圆直接盖住先前的。
    /// </summary>
    public bool InvertCircleOverlapCancels
    {
        get => _shell.InvertCircleOverlapCancels;
        set
        {
            if (_shell.InvertCircleOverlapCancels == value) return;
            _shell.InvertCircleOverlapCancels = value;
            OnPropertyChanged();
            NotifyTuningChanged();
        }
    }

    /// <summary>构造一条滑块：值变 → 写配置 + 通知 <see cref="EffectTuning"/> 让渲染层跟着改。</summary>
    private ShellSliderOption Slider(
        string id,
        string effectId,
        string label,
        string description,
        CursorEffectRange range,
        double value,
        string unit,
        Action<double> write)
        => new(id, effectId, label, description, range, value, unit, write);

    /// <summary>自动效果参数：粒子拖尾（数量 / 大小）+ 鼠标散光（半径）。</summary>
    private IReadOnlyList<ShellSliderOption> BuildAutoEffectSliders() => new List<ShellSliderOption>
    {
        Slider("trail-count", CursorEffects.ParticleTrail, "粒子拖尾 · 数量",
            "鼠标移动时每帧冒出的粒子数（个/帧）；调大更密，0.5 一档。",
            CursorEffectTuning.TrailCountRange, _shell.TrailParticleCount, " 个/帧",
            value => { _shell.TrailParticleCount = value; NotifyTuningChanged(); }),
        Slider("trail-size", CursorEffects.ParticleTrail, "粒子拖尾 · 大小",
            "粒子初始直径的倍率（1.0 = 原来的 5px 左右）。",
            CursorEffectTuning.TrailSizeRange, _shell.TrailParticleSize, " ×",
            value => { _shell.TrailParticleSize = value; NotifyTuningChanged(); }),
        Slider("glow-radius", CursorEffects.CursorGlow, "鼠标散光 · 半径",
            "鼠标位置那圈发散光的半径（DIP），调大更明显。",
            CursorEffectTuning.GlowRadiusRange, _shell.CursorGlowRadius, " DIP",
            value => { _shell.CursorGlowRadius = value; NotifyTuningChanged(); }),
    };

    /// <summary>点击效果参数：爆炸（数量 / 范围）、散光扩散半径、光晕闪烁半径、反色圆环半径。</summary>
    private IReadOnlyList<ShellSliderOption> BuildClickEffectSliders() => new List<ShellSliderOption>
    {
        Slider("burst-count", CursorEffects.ParticleBurst, "粒子爆炸 · 数量",
            "一次点击炸开多少颗（颗）；右键按同样比例更多。",
            CursorEffectTuning.BurstCountRange, _shell.BurstParticleCount, " 颗",
            value => { _shell.BurstParticleCount = value; NotifyTuningChanged(); }),
        Slider("burst-range", CursorEffects.ParticleBurst, "粒子爆炸 · 范围",
            "爆炸粒子飞出的距离倍率（1.0 = 原来的射程）。",
            CursorEffectTuning.BurstRangeRange, _shell.BurstRange, " ×",
            value => { _shell.BurstRange = value; NotifyTuningChanged(); }),
        Slider("dispersion-radius", CursorEffects.Dispersion, "散光扩散 · 半径",
            "点击处色散光环扩散到的最大半径（DIP）。",
            CursorEffectTuning.DispersionRadiusRange, _shell.DispersionRadius, " DIP",
            value => { _shell.DispersionRadius = value; NotifyTuningChanged(); }),
        Slider("flash-radius", CursorEffects.GlowFlash, "光晕闪烁 · 半径",
            "点击处那团柔光闪到多大（DIP）。",
            CursorEffectTuning.GlowFlashRadiusRange, _shell.GlowFlashRadius, " DIP",
            value => { _shell.GlowFlashRadius = value; NotifyTuningChanged(); }),
        Slider("invert-radius", CursorEffects.InvertCircle, "反色圆环 · 半径",
            "反色圆形区域的最大半径（DIP，直径 = 2 倍）；默认 150。",
            CursorEffectTuning.InvertRadiusRange, _shell.InvertCircleRadius, " DIP",
            value => { _shell.InvertCircleRadius = value; NotifyTuningChanged(); }),
    };

    /// <summary>滑块改动后通知渲染层（<c>ParticleOverlay.Tuning</c> 绑定的是这个属性）。</summary>
    private void NotifyTuningChanged() => OnPropertyChanged(nameof(EffectTuning));

    /// <summary>按清单建特效勾选项，并把属于它的参数滑块一起挂上（设置页嵌在勾选框下面显示）。</summary>
    private IReadOnlyList<ShellEffectOption> BuildEffectOptions(
        CursorEffectTrigger trigger,
        IReadOnlyList<string> selected,
        IReadOnlyList<ShellSliderOption> sliders)
        => CursorEffects.For(trigger)
            .Select(definition => new ShellEffectOption(
                definition,
                selected.Contains(definition.Id, StringComparer.OrdinalIgnoreCase),
                OnEffectSelectionChanged,
                sliders.Where(slider =>
                        string.Equals(slider.EffectId, definition.Id, StringComparison.OrdinalIgnoreCase))
                    .ToList()))
            .ToList();

    /// <summary>任一特效勾选变化：写配置（自动落盘）+ 通知渲染层与「粒子颜色」可用性。</summary>
    private void OnEffectSelectionChanged()
    {
        _shell.AutoEffects = SelectedEffectIds(AutoEffectOptions).ToList();
        _shell.ClickEffects = SelectedEffectIds(ClickEffectOptions).ToList();

        OnPropertyChanged(nameof(AutoEffectIds));
        OnPropertyChanged(nameof(ClickEffectIds));
        OnPropertyChanged(nameof(HasParticleEffectSelected));
    }

    private static IReadOnlyList<string> SelectedEffectIds(IReadOnlyList<ShellEffectOption> options)
        => CursorEffects.For(options.Count > 0 ? options[0].Definition.Trigger : CursorEffectTrigger.Auto)
            .Where(definition => IsEffectSelected(options, definition.Id))
            .Select(definition => definition.Id)
            .ToList();

    private static bool IsEffectSelected(IReadOnlyList<ShellEffectOption> options, string id)
        => options.Any(option => option.IsSelected
                                 && string.Equals(option.Id, id, StringComparison.OrdinalIgnoreCase));

    // ---------- 界面风格 / 外观模式 / 配色（v0.25.0 起；v0.90.0 扩到六套 + 深浅色 + 配色） ----------

    /// <summary>开发 / 截图用的临时主题覆盖（<c>YLT_THEME=dao</c>）；只影响本次运行、不写配置。</summary>
    private ThemeMode? _appearanceModeOverride;

    /// <summary>开发 / 截图用的临时配色覆盖（<c>YLT_PALETTE=teal</c>）。</summary>
    private string? _paletteOverride;

    /// <summary>「跟随系统」时定时看 Windows 应用模式有没有变（2 秒一次，只在 System 模式跑）。</summary>
    private readonly DispatcherTimer _systemThemeTimer;

    /// <summary>标题栏日期时间的刷新计时器（每秒一次；窗口关掉时停）。</summary>
    private readonly DispatcherTimer _titleBarClockTimer;

    private bool _syncingPalette;

    /// <summary>
    /// 当前界面主题（读写 <see cref="ShellConfig.UiTheme"/>，由 <see cref="ToolConfigStore"/> 自动落盘）。
    /// 真正的换肤由 <see cref="ApplyTheme"/> → <see cref="ThemeManager.Apply"/> 完成。
    /// </summary>
    public UiTheme UiTheme => _themeOverride ?? _shell.UiTheme;

    /// <summary>设置窗口「默认」单选按钮（五选一，只处理 true）。</summary>
    public bool DefaultThemeSelected
    {
        get => UiTheme == UiTheme.Default;
        set { if (value) SelectUiTheme(UiTheme.Default); }
    }

    /// <summary>设置窗口「液态玻璃」单选按钮。</summary>
    public bool LiquidGlassThemeSelected
    {
        get => UiTheme == UiTheme.LiquidGlass;
        set { if (value) SelectUiTheme(UiTheme.LiquidGlass); }
    }

    /// <summary>设置窗口「毛玻璃」单选按钮（v0.43.0）。</summary>
    public bool FrostedGlassThemeSelected
    {
        get => UiTheme == UiTheme.FrostedGlass;
        set { if (value) SelectUiTheme(UiTheme.FrostedGlass); }
    }

    /// <summary>设置窗口「亚克力」单选按钮（v0.43.0）。</summary>
    public bool AcrylicThemeSelected
    {
        get => UiTheme == UiTheme.Acrylic;
        set { if (value) SelectUiTheme(UiTheme.Acrylic); }
    }

    /// <summary>设置窗口「道系（墨金）」单选按钮（v0.89.0，参考道阶表）。</summary>
    public bool DaojiThemeSelected
    {
        get => UiTheme == UiTheme.Daoji;
        set { if (value) SelectUiTheme(UiTheme.Daoji); }
    }

    /// <summary>设置窗口「云间天上」单选按钮（v0.90.0）。</summary>
    public bool CloudSkyThemeSelected
    {
        get => UiTheme == UiTheme.CloudSky;
        set { if (value) SelectUiTheme(UiTheme.CloudSky); }
    }

    /// <summary>当前实际是不是浅色（云间天上用它切白天 / 夜晚装饰）。</summary>
    public bool IsLightMode => ThemeManager.CurrentIsLight;

    /// <summary>当前风格是不是半透明玻璃（液态玻璃 / 毛玻璃 / 亚克力）；道系是纯色 + 装饰背景。</summary>
    public bool IsTranslucentTheme => ThemeManager.HasTranslucentSurface(UiTheme);

    /// <summary>主窗口要不要显示最底下的背景层（背景图 / 底色 / 道系远山 / 光晕）。默认纯色 = false。</summary>
    public bool ShowBackdrop => ThemeManager.UsesBackdrop(UiTheme);

    // ---------- 外观模式（深色 / 浅色 / 跟随系统） ----------

    /// <summary>当前外观模式（读写 <c>Config\shell\config.json</c> 的 themeMode）。</summary>
    public ThemeMode CurrentThemeMode => _appearanceModeOverride ?? _shell.AppearanceMode;

    /// <summary>设置页「深色」单选。</summary>
    public bool DarkModeSelected
    {
        get => CurrentThemeMode == ThemeMode.Dark;
        set { if (value) SelectThemeMode(ThemeMode.Dark); }
    }

    /// <summary>设置页「浅色」单选。</summary>
    public bool LightModeSelected
    {
        get => CurrentThemeMode == ThemeMode.Light;
        set { if (value) SelectThemeMode(ThemeMode.Light); }
    }

    /// <summary>设置页「跟随系统」单选。</summary>
    public bool SystemModeSelected
    {
        get => CurrentThemeMode == ThemeMode.System;
        set { if (value) SelectThemeMode(ThemeMode.System); }
    }

    /// <summary>外观模式下面的状态文案（跟随系统时带当前实际深浅）。</summary>
    public string ThemeModeHint => SystemThemeMode.Describe(CurrentThemeMode);

    private void SelectThemeMode(ThemeMode mode)
    {
        _appearanceModeOverride = null;
        if (_shell.AppearanceMode != mode) _shell.AppearanceMode = mode;

        EnsureSystemThemeTimer();
        ApplyTheme(force: true);
        NotifyUiThemeChanged();
    }

    private void EnsureSystemThemeTimer()
    {
        if (CurrentThemeMode == ThemeMode.System)
        {
            if (!_systemThemeTimer.IsEnabled) _systemThemeTimer.Start();
        }
        else
        {
            _systemThemeTimer.Stop();
        }
    }

    private void OnSystemThemeTimerTick(object? sender, EventArgs e)
    {
        if (CurrentThemeMode != ThemeMode.System)
        {
            _systemThemeTimer.Stop();
            return;
        }

        var wantLight = SystemThemeMode.IsLight();
        if (wantLight == ThemeManager.CurrentIsLight) return;

        ApplyTheme(force: true);
        OnPropertyChanged(nameof(ThemeModeHint));
    }

    // ---------- 配色方案（只作用于「默认」风格） ----------

    /// <summary>设置页的配色卡片（预设 + 自定义；默认选中哪张由配置决定）。</summary>
    public IReadOnlyList<ThemePaletteOption> PaletteOptions { get; private set; } = Array.Empty<ThemePaletteOption>();

    /// <summary>「自定义」那张卡片（三个色块会跟着拾色器更新）。</summary>
    public ThemePaletteOption CustomPaletteOption { get; private set; } = null!;

    /// <summary>当前选中的配色 Id（custom / default / teal / …）。</summary>
    public string CurrentPaletteId
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_paletteOverride)) return _paletteOverride!;
            return _shell.PaletteId;
        }
    }

    /// <summary>当前配色方案（给 ThemeManager 生成 token 用）。</summary>
    public ThemePalette CurrentPalette => BuildCurrentPalette();

    /// <summary>当前是不是「自定义配色」（设置页展开三个拾色器，且提示自定义只对默认风格生效）。</summary>
    public bool IsCustomPaletteSelected => string.Equals(CurrentPaletteId, ThemePalette.CustomId,
        StringComparison.OrdinalIgnoreCase);

    /// <summary>自定义配色主色（双向绑拾色器）。</summary>
    public Color CustomAccentColor
    {
        get => ThemePaletteBuilder.FromHex(_shell.CustomAccentColor, ThemePalette.Default.AccentDark);
        set => SetCustomColor(value, nameof(CustomAccentColor),
            () => _shell.CustomAccentColor, hex => _shell.CustomAccentColor = hex);
    }

    /// <summary>自定义配色的深色模式底色。</summary>
    public Color CustomDarkBackgroundColor
    {
        get => ThemePaletteBuilder.FromHex(_shell.CustomDarkBackground, ThemePalette.Default.DarkBackground);
        set => SetCustomColor(value, nameof(CustomDarkBackgroundColor),
            () => _shell.CustomDarkBackground, hex => _shell.CustomDarkBackground = hex);
    }

    /// <summary>自定义配色的浅色模式底色。</summary>
    public Color CustomLightBackgroundColor
    {
        get => ThemePaletteBuilder.FromHex(_shell.CustomLightBackground, ThemePalette.Default.LightBackground);
        set => SetCustomColor(value, nameof(CustomLightBackgroundColor),
            () => _shell.CustomLightBackground, hex => _shell.CustomLightBackground = hex);
    }

    private void SetCustomColor(Color color, string propertyName, Func<string> read, Action<string> write)
    {
        var hex = ThemePaletteBuilder.ToHex(color);
        if (string.Equals(read(), hex, StringComparison.OrdinalIgnoreCase)) return;
        write(hex);
        OnPropertyChanged(propertyName);
        UpdateCustomPaletteOption();

        if (IsCustomPaletteSelected) ApplyTheme(force: true);
    }

    private void InitializeThemePalettes()
    {
        var selectedId = ResolvePaletteId();
        // 截图 / 调试用的 YLT_PALETTE 只是本次运行的覆盖，别把临时 Id 写进用户配置
        if (string.IsNullOrWhiteSpace(_paletteOverride)
            && !string.Equals(_shell.PaletteId, selectedId, StringComparison.OrdinalIgnoreCase))
        {
            _shell.PaletteId = selectedId;
        }

        var options = ThemePalette.Presets
            .Select(palette => new ThemePaletteOption(palette,
                string.Equals(palette.Id, selectedId, StringComparison.OrdinalIgnoreCase), SelectPalette))
            .ToList();

        CustomPaletteOption = new ThemePaletteOption(BuildCustomPalette(),
            string.Equals(selectedId, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase), SelectPalette);
        options.Add(CustomPaletteOption);
        PaletteOptions = options;
    }

    private string ResolvePaletteId()
    {
        var id = CurrentPaletteId;
        if (string.Equals(id, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase))
            return ThemePalette.CustomId;
        return ThemePalette.Find(id)?.Id ?? ThemePalette.Default.Id;
    }

    private ThemePalette BuildCurrentPalette()
    {
        var id = CurrentPaletteId;
        if (string.Equals(id, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase))
        {
            return ThemePalette.CreateCustom(
                CustomAccentColor, CustomDarkBackgroundColor, CustomLightBackgroundColor);
        }
        return ThemePalette.Find(id) ?? ThemePalette.Default;
    }

    private ThemePalette BuildCustomPalette() => ThemePalette.CreateCustom(
        CustomAccentColor, CustomDarkBackgroundColor, CustomLightBackgroundColor);

    private void UpdateCustomPaletteOption() => CustomPaletteOption?.UpdatePalette(BuildCustomPalette());

    /// <summary>用户点了一张配色卡片：写配置 → 重建侧栏配色预览 → 立即换肤。</summary>
    private void SelectPalette(string id)
    {
        if (_syncingPalette) return;
        _paletteOverride = null;
        var resolved = string.Equals(id, ThemePalette.CustomId, StringComparison.OrdinalIgnoreCase)
            ? ThemePalette.CustomId
            : ThemePalette.Find(id)?.Id ?? ThemePalette.Default.Id;
        if (!string.Equals(_shell.PaletteId, resolved, StringComparison.OrdinalIgnoreCase))
            _shell.PaletteId = resolved;

        _syncingPalette = true;
        try
        {
            foreach (var option in PaletteOptions)
                option.IsSelected = string.Equals(option.Id, resolved, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            _syncingPalette = false;
        }

        UpdateCustomPaletteOption();
        ApplyTheme(force: true);
        NotifyPaletteChanged();
    }

    /// <summary>换主题 / 外观模式 / 配色都走这里：把当前选择交给 ThemeManager 重建主题字典。</summary>
    public void ApplyTheme(bool force = true)
    {
        ThemeManager.Apply(UiTheme, CurrentThemeMode, BuildCurrentPalette(), force);
        OnPropertyChanged(nameof(IsLightMode));
        OnPropertyChanged(nameof(IsTranslucentTheme));
        OnPropertyChanged(nameof(ShowBackdrop));
        OnPropertyChanged(nameof(BackgroundImageBlurRadius));
        OnPropertyChanged(nameof(BackgroundImageThemeHint));
        OnPropertyChanged(nameof(ThemeModeHint));
        // 光标深浅 auto 跟外观模式：跟随系统深浅时这里也要通知，否则自绘光标要等下一次改设置才换色。
        OnPropertyChanged(nameof(InAppCursorToneIsDark));
        // 主题换掉后，右键菜单的「自动」材质 / 有无模糊要重新算（不透明主题自动关闭）。
        SyncContextMenuEffects();
    }

    /// <summary>
    /// 用户点击「换主题」：清掉调试覆盖 → 写配置（自动落盘）→ 立即切换界面。
    /// 六套主题都走这一条，单选按钮的 bool 属性只处理 true（WPF 取消选中时会传 false）。
    /// </summary>
    private void SelectUiTheme(UiTheme theme)
    {
        _themeOverride = null;
        if (_shell.UiTheme != theme) _shell.UiTheme = theme;

        ApplyTheme(force: true);
        NotifyUiThemeChanged();
    }

    /// <summary>换主题 / 外观模式 / 配色 / 重建配置后，把所有相关绑定值一次通知到位。</summary>
    private void NotifyUiThemeChanged()
    {
        OnPropertyChanged(nameof(UiTheme));
        OnPropertyChanged(nameof(DefaultThemeSelected));
        OnPropertyChanged(nameof(LiquidGlassThemeSelected));
        OnPropertyChanged(nameof(FrostedGlassThemeSelected));
        OnPropertyChanged(nameof(AcrylicThemeSelected));
        OnPropertyChanged(nameof(DaojiThemeSelected));
        OnPropertyChanged(nameof(CloudSkyThemeSelected));
        OnPropertyChanged(nameof(IsTranslucentTheme));
        OnPropertyChanged(nameof(IsLightMode));
        OnPropertyChanged(nameof(ShowBackdrop));
        OnPropertyChanged(nameof(BackgroundImageBlurRadius));
        OnPropertyChanged(nameof(BackgroundImageThemeHint));
        OnPropertyChanged(nameof(InAppCursorKind));
        OnPropertyChanged(nameof(InAppCursorToneIsDark));

        OnPropertyChanged(nameof(CurrentThemeMode));
        OnPropertyChanged(nameof(DarkModeSelected));
        OnPropertyChanged(nameof(LightModeSelected));
        OnPropertyChanged(nameof(SystemModeSelected));
        OnPropertyChanged(nameof(ThemeModeHint));

        NotifyPaletteChanged();
        NotifyContextMenuChanged();
    }

    private void NotifyPaletteChanged()
    {
        OnPropertyChanged(nameof(CurrentPaletteId));
        OnPropertyChanged(nameof(CurrentPalette));
        OnPropertyChanged(nameof(PaletteOptions));
        OnPropertyChanged(nameof(IsCustomPaletteSelected));
    }

    // ---------- 背景图（v0.43.0，「主页设置 → 界面风格 → 背景图」） ----------
    //
    // 图片本体复制进 Data\shell\background\（文件操作见 ShellBackgroundImage），配置里只存文件名。
    // 这里只负责：读配置 → 解码成 ImageSource → 给主窗口背景层绑定；
    // 背景图只在半透明风格（液态玻璃 / 毛玻璃 / 亚克力）下显示，默认深色风格不显示。

    /// <summary>解码时最大保留宽度（超大壁纸按这个宽度解码，省内存；之后换图 / 清掉都会重新加载）。</summary>
    private const int MaxBackgroundDecodeWidth = 2560;

    private ImageSource? _backgroundImageSource;

    /// <summary>当前背景图（已解码并冻结；<c>null</c> = 没设置 / 文件不见了）。只读绑定。</summary>
    public ImageSource? BackgroundImageSource => _backgroundImageSource;

    /// <summary>有没有可用的背景图（设置页缩略图 / 主窗口背景层都用它控制显隐）。</summary>
    public bool HasBackgroundImage => _backgroundImageSource is not null;

    /// <summary>
    /// 配置里是不是记着一份背景图（**文件丢了也算 true**）：让「清除背景图」在文件丢失时仍然可点，
    /// 不然用户只能重新选一张才能消掉那段失效配置。
    /// </summary>
    public bool HasBackgroundImageSetting => !string.IsNullOrWhiteSpace(_shell.BackgroundImage);

    /// <summary>
    /// 背景图铺法：<c>false</c>（默认）= 铺满窗口、保持比例、多余部分裁掉；
    /// <c>true</c> = 完整显示整张图（可能留边）。两种都不拉伸变形。读写 <see cref="ShellConfig.BackgroundImageFitWhole"/>。
    /// </summary>
    public bool BackgroundImageFitWhole
    {
        get => _shell.BackgroundImageFitWhole;
        set
        {
            if (_shell.BackgroundImageFitWhole == value) return;
            _shell.BackgroundImageFitWhole = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BackgroundImageStretch));
        }
    }

    /// <summary>WPF 的 <see cref="System.Windows.Media.Stretch"/>（铺满 = UniformToFill / 完整 = Uniform）。</summary>
    public Stretch BackgroundImageStretch => _shell.BackgroundImageFitWhole ? Stretch.Uniform : Stretch.UniformToFill;

    /// <summary>
    /// 背景图模糊半径（**按当前风格读配置**，每套半透明风格各自记住一个值，v0.43.1）：
    /// 液态玻璃默认 0（清晰）、毛玻璃默认 28、亚克力默认 20。
    /// 模糊只作用在背景图上（静态一层，不跑动画），面板 / 文字永远清晰。
    /// </summary>
    public double BackgroundImageBlurRadius => UiTheme switch
    {
        UiTheme.FrostedGlass => ShellBackdropSettings.ClampBlurRadius(_shell.FrostedGlassBlurRadius),
        UiTheme.Acrylic => ShellBackdropSettings.ClampBlurRadius(_shell.AcrylicBlurRadius),
        UiTheme.LiquidGlass => ShellBackdropSettings.ClampBlurRadius(_shell.LiquidGlassBlurRadius),
        _ => 0,
    };

    // ---------- 背景图模糊度滑块（v0.43.1；选中哪个半透明风格，就在它下面出现一条） ----------
    //
    // 三条滑块共用设置页的 EffectSliderTemplate（和点击效果的参数滑块长得一样），
    // 只有对应风格被选中时才由 XAML 显示（Visibility 绑 <风格>ThemeSelected）。
    // 值分别存 ShellConfig 的三个字段，拖动立即生效并自动落盘。

    /// <summary>液态玻璃风格下「背景图模糊度」滑块（选中液态玻璃时才显示）。</summary>
    public ShellSliderOption LiquidGlassBlurOption { get; private set; } = null!;

    /// <summary>毛玻璃风格下「背景图模糊度」滑块（选中毛玻璃时才显示）。</summary>
    public ShellSliderOption FrostedGlassBlurOption { get; private set; } = null!;

    /// <summary>亚克力风格下「背景图模糊度」滑块（选中亚克力时才显示）。</summary>
    public ShellSliderOption AcrylicBlurOption { get; private set; } = null!;

    /// <summary>按当前配置建三条模糊度滑块（构造时调用一次；重建配置后用 <see cref="SyncThemeBlurOptions"/> 同步）。</summary>
    private void InitializeThemeBlurOptions()
    {
        LiquidGlassBlurOption = CreateThemeBlurOption(
            "theme-blur-liquid", UiTheme.LiquidGlass, _shell.LiquidGlassBlurRadius,
            value => _shell.LiquidGlassBlurRadius = value);
        FrostedGlassBlurOption = CreateThemeBlurOption(
            "theme-blur-frosted", UiTheme.FrostedGlass, _shell.FrostedGlassBlurRadius,
            value => _shell.FrostedGlassBlurRadius = value);
        AcrylicBlurOption = CreateThemeBlurOption(
            "theme-blur-acrylic", UiTheme.Acrylic, _shell.AcrylicBlurRadius,
            value => _shell.AcrylicBlurRadius = value);
    }

    private ShellSliderOption CreateThemeBlurOption(
        string id, UiTheme theme, double value, Action<double> write)
        => new(id, "theme", "背景图模糊度", ShellBackdropSettings.DescribeBlur(theme),
            ShellBackdropSettings.BlurRadiusRange, value, ShellBackdropSettings.BlurUnit,
            changed =>
            {
                write(changed);
                // 主窗口的 GlassBackdrop 绑定的是 BackgroundImageBlurRadius，通知它重新套 BlurEffect
                OnPropertyChanged(nameof(BackgroundImageBlurRadius));
            });

    /// <summary>「重建配置」把外壳配置改回默认后，把三条滑块的值同步回配置里的新值。</summary>
    private void SyncThemeBlurOptions()
    {
        LiquidGlassBlurOption.Value = _shell.LiquidGlassBlurRadius;
        FrostedGlassBlurOption.Value = _shell.FrostedGlassBlurRadius;
        AcrylicBlurOption.Value = _shell.AcrylicBlurRadius;
    }

    // ---------- 右键菜单外观（v1.50.x：模糊 + 滑出） ----------
    //
    // 这里只做「配置 → 设置页选项 / 全局渲染器」的桥：
    // 模糊材质只有半透明主题才真正生效（ResolveBlurStyle 统一判定），纯色 / 道系 / 云间天上自动关闭；
    // 出现效果与主题无关，默认也不碰原生弹出。

    /// <summary>「右键菜单模糊」下拉框的选项（自动 / 关闭 / 液态玻璃 / 毛玻璃 / 亚克力）。</summary>
    public IReadOnlyList<ContextMenuBlurOption> ContextMenuBlurOptions => ContextMenuAppearanceSettings.BlurOptions;

    /// <summary>当前选择的右键菜单模糊 Id（存 ShellConfig.ContextMenuBlur）。</summary>
    public string SelectedContextMenuBlurId
    {
        get => ContextMenuAppearanceSettings.IdOf(_shell.ContextMenuBlur);
        set
        {
            if (!ContextMenuAppearanceSettings.TryParseBlurId(value, out var style)) return;
            if (_shell.ContextMenuBlur == style) return;
            _shell.ContextMenuBlur = style;
            NotifyContextMenuChanged();
            SyncContextMenuEffects();
        }
    }

    /// <summary>当前界面主题有没有半透明面板：没有的话右键菜单模糊自动不生效，下拉框也置灰。</summary>
    public bool ContextMenuBlurAvailable => ThemeManager.HasTranslucentSurface(UiTheme);

    /// <summary>模糊度滑块是否显示（不透明主题 / 手动关闭时不显示，省得用户白调）。</summary>
    public bool ContextMenuBlurSliderVisible
        => ContextMenuBlurAvailable && _shell.ContextMenuBlur != ContextMenuBlurStyle.None;

    /// <summary>模糊选择下方的说明（会随主题 / 选择变化）。</summary>
    public string ContextMenuBlurDescription => ContextMenuAppearanceSettings.DescribeBlur(_shell.ContextMenuBlur, UiTheme);

    /// <summary>右键菜单模糊度滑块（复用「特效参数」模板）。</summary>
    public ShellSliderOption ContextMenuBlurOption { get; private set; } = null!;

    /// <summary>「右键菜单出现效果」下拉框的选项（默认 / 滑出）。</summary>
    public IReadOnlyList<ContextMenuAnimationOption> ContextMenuAnimationOptions
        => ContextMenuAppearanceSettings.AnimationOptions;

    /// <summary>当前选择的右键菜单出现效果 Id（存 ShellConfig.ContextMenuAnimation）。</summary>
    public string SelectedContextMenuAnimationId
    {
        get => ContextMenuAppearanceSettings.IdOf(_shell.ContextMenuAnimation);
        set
        {
            var style = ContextMenuAppearanceSettings.ParseAnimationId(value);
            if (_shell.ContextMenuAnimation == style) return;
            _shell.ContextMenuAnimation = style;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ContextMenuAnimationDescription));
            SyncContextMenuEffects();
        }
    }

    /// <summary>出现效果下方的一句说明。</summary>
    public string ContextMenuAnimationDescription
        => ContextMenuAppearanceSettings.DescribeAnimation(_shell.ContextMenuAnimation);

    private void InitializeContextMenuOptions()
    {
        ContextMenuBlurOption = new ShellSliderOption(
            "context-menu-blur", "context-menu", "右键菜单模糊度",
            ContextMenuAppearanceSettings.DescribeBlurRadius(),
            ContextMenuAppearanceSettings.BlurRadiusRange,
            _shell.ContextMenuBlurRadius, " px",
            value =>
            {
                _shell.ContextMenuBlurRadius = value;
                SyncContextMenuEffects();
            });
    }

    /// <summary>把配置里的右键菜单设置同步到滑块 / 说明，并更新全局渲染器。</summary>
    private void SyncContextMenuOptions()
    {
        ContextMenuBlurOption.Value = _shell.ContextMenuBlurRadius;
        NotifyContextMenuChanged();
        SyncContextMenuEffects();
    }

    private void NotifyContextMenuChanged()
    {
        OnPropertyChanged(nameof(SelectedContextMenuBlurId));
        OnPropertyChanged(nameof(ContextMenuBlurAvailable));
        OnPropertyChanged(nameof(ContextMenuBlurSliderVisible));
        OnPropertyChanged(nameof(ContextMenuBlurDescription));
        OnPropertyChanged(nameof(SelectedContextMenuAnimationId));
        OnPropertyChanged(nameof(ContextMenuAnimationDescription));
    }

    /// <summary>把当前有效材质 / 模糊度 / 动画交给全局 ContextMenu 类处理器。</summary>
    private void SyncContextMenuEffects()
        => ContextMenuEffects.Configure(
            ContextMenuAppearanceSettings.ResolveBlurStyle(_shell.ContextMenuBlur, UiTheme),
            ContextMenuAppearanceSettings.ClampBlurRadius(_shell.ContextMenuBlurRadius),
            _shell.ContextMenuAnimation);

    // ---------- 云间天上：云朵速度 / 密度（v0.91.0，只在选中云间天上时显示） ----------

    /// <summary>云朵速度（倍率，绑给 <c>GlassBackdrop.CloudSpeed</c>）。</summary>
    public double CloudSpeed => _shell.CloudSpeed;

    /// <summary>云朵密度（白天 / 夜晚每层显示几朵，绑给 <c>GlassBackdrop.CloudDensity</c>）。</summary>
    public int CloudDensity => _shell.CloudDensity;

    /// <summary>云间天上的两条设置滑块（设置页用和特效参数同一个模板）。</summary>
    public IReadOnlyList<ShellSliderOption> CloudSliders { get; private set; } = Array.Empty<ShellSliderOption>();

    private void InitializeCloudOptions()
    {
        CloudSliders = new[]
        {
            new ShellSliderOption(
                "cloud-speed", "cloud", "云朵速度", "云从右往左飘的横向速度；1.0 × = 原来的基准速度，最高 150 ×。",
                new CursorEffectRange(0.0, 150.0, 0.5), _shell.CloudSpeed, " ×",
                value =>
                {
                    _shell.CloudSpeed = value;
                    OnPropertyChanged(nameof(CloudSpeed));
                }),
            new ShellSliderOption(
                "cloud-density", "cloud", "云朵密度", "白天 / 夜晚每层显示几朵云；按窗口高度上下均匀分布。",
                new CursorEffectRange(1.0, 100.0, 1.0), _shell.CloudDensity, " 个",
                value =>
                {
                    _shell.CloudDensity = (int)Math.Round(value);
                    OnPropertyChanged(nameof(CloudDensity));
                }),
        };
    }

    private void SyncCloudOptions()
    {
        if (CloudSliders.Count < 2) return;
        CloudSliders[0].Value = _shell.CloudSpeed;
        CloudSliders[1].Value = _shell.CloudDensity;
    }

    // ---------- 渲染 GPU（v0.96.0，「主页设置 → 渲染与性能」） ----------
    //
    // 云间天上的云朵 / 液态玻璃的光晕都由 WPF 画：Windows 把本程序分到核显、或者 WPF 退回软件渲染时
    // 就会卡。这里让用户选择「自动 / 高性能 / 节能 / 软件渲染」，选完写进 Windows 图形首选项
    // （和系统设置里的同名选项是同一份注册表数据），重启本程序后生效。
    // 纯逻辑在 Models/ShellRenderGpu.cs，注册表 / WPF 渲染模式在 Views/Rendering/GpuRenderPreference.cs。

    /// <summary>「渲染显卡」下拉框的四个选项（和自检共用同一份清单）。</summary>
    public IReadOnlyList<ShellRenderGpuOption> RenderGpuOptions => ShellRenderGpuSettings.Options;

    /// <summary>当前选择的渲染 GPU 模式（存 <c>Config\shell\config.json</c> 的 <c>renderGpu</c>）。</summary>
    public ShellRenderGpu RenderGpuMode => _shell.RenderGpu ?? ShellRenderGpu.Auto;

    /// <summary>
    /// 绑定下拉框的 Id（和「光标样式」同一套 SelectedValuePath 写法）。
    /// 改一下就写 Windows 图形首选项（软件渲染不写），并立刻把「需要重启」状态通知到界面。
    /// </summary>
    public string SelectedRenderGpuId
    {
        get => ShellRenderGpuSettings.IdOf(RenderGpuMode);
        set
        {
            if (!ShellRenderGpuSettings.TryParseId(value, out var mode)) return;
            if (mode == RenderGpuMode && _renderGpuWriteError is null) return;

            _shell.RenderGpu = mode;

            // 立即同步到 Windows 的图形首选项（失败只提示，不改配置：重启后还能再试）
            var ok = GpuRenderPreference.TryWriteWindowsPreference(mode, out var error);
            _renderGpuWriteError = ok ? null : error;
            NotifyRenderGpuChanged();
        }
    }

    /// <summary>选中项下面那句说明（四种模式各一句）。</summary>
    public string RenderGpuOptionDescription => ShellRenderGpuSettings.Describe(RenderGpuMode);

    /// <summary>检测到的显卡列表（DXGI 只读；远程桌面 / 无驱动时是一句「读不到」）。</summary>
    public string RenderGpuAdapterText => _renderGpuAdapterText;

    /// <summary>
    /// 设置页状态行：WPF 这次实际是硬件还是软件渲染、Windows 图形首选项里存的是什么、
    /// 以及「改了要不要重启」。每次读取都现算（打开设置页时渲染已经初始化过了）。
    /// </summary>
    public string RenderGpuStatusText
    {
        get
        {
            var parts = new List<string>
            {
                GpuRenderPreference.DescribeCurrentRenderer(),
                GpuRenderPreference.DescribeWindowsPreference(),
                RenderGpuRestartPending
                    ? "改动已保存，重启本程序后生效"
                    : "当前设置已在本次启动应用",
            };
            if (!string.IsNullOrEmpty(_renderGpuWriteError))
                parts.Add("写 Windows 图形首选项失败：" + _renderGpuWriteError);
            return string.Join("；", parts) + "。";
        }
    }

    /// <summary>设置改过、但还没重启（只有重启才生效）。</summary>
    public bool RenderGpuRestartPending
        => ShellRenderGpuSettings.RequiresRestart(RenderGpuMode, _renderGpuAppliedAtStartup);

    /// <summary>重启本程序（渲染设置 / 软件渲染开关都是「下次启动生效」）。</summary>
    public RelayCommand RestartAppCommand { get; }

    /// <summary>打开 Windows 自带的「图形设置」页面（核对 / 手动改同一份首选项）。</summary>
    public RelayCommand OpenWindowsGraphicsSettingsCommand { get; }

    private void InitializeRenderGpu()
    {
        // 正常启动时 App 已经把配置里 / Windows 里继承来的值解析成明确值了，这里直接记下「本次启动用的模式」。
        _renderGpuAppliedAtStartup = RenderGpuMode;
        _renderGpuWriteError = null;
        _renderGpuAdapterText = GpuAdapterProbe.DescribeAdapters(GpuAdapterProbe.Enumerate());
    }

    private void NotifyRenderGpuChanged()
    {
        OnPropertyChanged(nameof(RenderGpuMode));
        OnPropertyChanged(nameof(SelectedRenderGpuId));
        OnPropertyChanged(nameof(RenderGpuOptionDescription));
        OnPropertyChanged(nameof(RenderGpuRestartPending));
        OnPropertyChanged(nameof(RenderGpuStatusText));
    }

    /// <summary>「重建配置」把外壳设置改回默认后：渲染 GPU 也回到「自动」，并清掉注册表里的本程序项（写 GpuPreference=0）。</summary>
    private void ResetRenderGpu()
    {
        _shell.RenderGpu = ShellRenderGpu.Auto;
        GpuRenderPreference.TryWriteWindowsPreference(ShellRenderGpu.Auto, out _);
        _renderGpuWriteError = null;
        NotifyRenderGpuChanged();
    }

    private void RestartForRenderGpu()
    {
        _shellStore.Flush();   // 刚改的设置先落盘，新进程起来才读得到

        if (!GpuRenderPreference.TryRestart(out var error))
        {
            MessageBox.Show(
                $"重启失败：{error}\n\n请手动关闭本程序再重新打开。",
                "渲染与性能", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        YuLiangToolkit.App.App.RequestExit();
    }

    private static void OpenWindowsGraphicsSettings()
    {
        // Windows 10 1803+ 的「图形设置」；老系统 / 改过 URI 的机器退回「高级显示设置」
        foreach (var uri in new[] { "ms-settings:display-advancedgraphics", "ms-settings:display-advanced" })
        {
            try
            {
                Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
                return;
            }
            catch
            {
                // 换下一个 URI 试试
            }
        }

        MessageBox.Show(
            "打不开 Windows 的图形设置页面，请手动打开：设置 → 系统 → 显示 → 图形。",
            "渲染与性能", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>设置页里背景图的状态文字（文件名 + 大小 / 没设置 / 文件丢了）。</summary>
    public string BackgroundImageInfoText
    {
        get
        {
            if (HasBackgroundImage)
            {
                var size = ShellBackgroundImage.SizeText(_shell.BackgroundImage);
                return string.IsNullOrEmpty(size)
                    ? _shell.BackgroundImage!
                    : $"{_shell.BackgroundImage}（{size}）";
            }

            return string.IsNullOrWhiteSpace(_shell.BackgroundImage)
                ? "还没有设置背景图。"
                : "背景图文件不见了（可能被手动删了），请重新选择。";
        }
    }

    /// <summary>设置页里那句提示：当前风格会不会显示背景图。</summary>
    public string BackgroundImageThemeHint => UiTheme switch
    {
        UiTheme.Daoji => "当前是「道系（墨金）」：有背景图时会显示在远山 / 金色光晕上面（会盖住道系装饰）。",
        UiTheme.CloudSky => "当前是「云间天上」：有背景图时会显示图片（会盖住云朵 / 太阳 / 月亮星空）。",
        UiTheme.Default => "当前是「默认」纯色风格：不显示背景图；切到液态玻璃 / 毛玻璃 / 亚克力 / 道系 / 云间天上就会透出来。",
        _ => "当前风格是半透明的：背景图会显示在面板后面（铺满窗口或完整显示，由上面的勾选决定）。",
    };

    /// <summary>选一张图片作为窗口背景（复制进数据目录，原图之后可以随便移动 / 删除）。</summary>
    public RelayCommand ChooseBackgroundImageCommand { get; }

    /// <summary>清除背景图（删掉数据目录里的那份副本）。</summary>
    public RelayCommand ClearBackgroundImageCommand { get; }

    private void ChooseBackgroundImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择窗口背景图",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = ShellBackgroundImage.Exists(_shell.BackgroundImage)
                ? Path.GetDirectoryName(ShellBackgroundImage.Resolve(_shell.BackgroundImage))!
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var newFileName = ShellBackgroundImage.Save(dialog.FileName);
            _shell.BackgroundImage = newFileName;
            RememberBackgroundHistory(newFileName);
            ReloadBackgroundImage();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"背景图设置失败：{ex.Message}", "背景图",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearBackgroundImage()
    {
        var oldFileName = _shell.BackgroundImage;
        if (string.IsNullOrWhiteSpace(oldFileName) && _backgroundImageSource is null) return;

        _shell.BackgroundImage = null;
        ReloadBackgroundImage();
    }

    /// <summary>
    /// 按配置重新加载背景图（启动 / 换图 / 清除 / 「重建配置」恢复默认后调用）。
    /// 文件不在了或图片损坏都当成“没有背景图”，不影响程序启动。
    /// </summary>
    private void ReloadBackgroundImage()
    {
        var path = ShellBackgroundImage.Resolve(_shell.BackgroundImage);
        var image = path is null ? null : LoadBackgroundBitmap(path);

        _backgroundImageSource = image;
        OnPropertyChanged(nameof(BackgroundImageSource));
        OnPropertyChanged(nameof(HasBackgroundImage));
        OnPropertyChanged(nameof(HasBackgroundImageSetting));
        OnPropertyChanged(nameof(BackgroundImageInfoText));
        OnPropertyChanged(nameof(BackgroundImageStretch));
        RebuildBackgroundHistory();
    }

    /// <summary>解码图片：不锁文件（OnLoad）、超过 <paramref name="maxDecodeWidth"/> 的按它缩一下，冻结后跨绑定安全。</summary>
    private static ImageSource? LoadImageBitmap(string path, int maxDecodeWidth)
    {
        try
        {
            var pixelWidth = 0;
            try
            {
                var probe = System.Windows.Media.Imaging.BitmapFrame.Create(
                    new Uri(path, UriKind.Absolute),
                    System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation
                    | System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile,
                    System.Windows.Media.Imaging.BitmapCacheOption.None);
                pixelWidth = probe.PixelWidth;
            }
            catch { /* 拿不到宽度就按不缩放解码（下面 EndInit 会再报错一次，由外层 catch 兜底） */ }

            var bitmap = new System.Windows.Media.Imaging.BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;   // 不锁源文件
            bitmap.CreateOptions = System.Windows.Media.Imaging.BitmapCreateOptions.IgnoreColorProfile;
            if (pixelWidth > maxDecodeWidth)
                bitmap.DecodePixelWidth = maxDecodeWidth;
            bitmap.UriSource = new Uri(path, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;   // 损坏 / 不支持的格式：当成没有背景图
        }
    }

    private static ImageSource? LoadBackgroundBitmap(string path) => LoadImageBitmap(path, MaxBackgroundDecodeWidth);

    private static ImageSource? LoadThumbnailBitmap(string path) => LoadImageBitmap(path, 180);

    // ---------- 背景图 / 光标图历史（v0.91.0） ----------
    //
    // 背景图和自定义光标都保留所有用过的文件（不再换一张删一张），配置里各有一份文件名历史，
    // 设置页显示缩略图，点一下即可切回。历史只存文件名，真实图片在 Data\shell\background / cursor。

    /// <summary>用过的背景图（最新在前；点缩略图可切回）。</summary>
    public ObservableCollection<ImageHistoryItem> BackgroundImageHistory { get; } = new();

    /// <summary>用过的自定义光标图（最新在前；点缩略图可切回）。</summary>
    public ObservableCollection<ImageHistoryItem> CursorImageHistory { get; } = new();

    private void RememberBackgroundHistory(string? fileName)
    {
        _shell.BackgroundImageHistory ??= new();
        if (string.IsNullOrWhiteSpace(fileName)) return;
        _shell.BackgroundImageHistory.RemoveAll(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
        _shell.BackgroundImageHistory.Insert(0, fileName);
    }

    private void RememberCursorHistory(string? fileName)
    {
        _shell.CursorImageHistory ??= new();
        if (string.IsNullOrWhiteSpace(fileName)) return;
        _shell.CursorImageHistory.RemoveAll(f => string.Equals(f, fileName, StringComparison.OrdinalIgnoreCase));
        _shell.CursorImageHistory.Insert(0, fileName);
    }

    private void RebuildBackgroundHistory()
    {
        BackgroundImageHistory.Clear();
        _shell.BackgroundImageHistory ??= new();

        if (!string.IsNullOrWhiteSpace(_shell.BackgroundImage)
            && ShellBackgroundImage.Exists(_shell.BackgroundImage)
            && !_shell.BackgroundImageHistory.Contains(_shell.BackgroundImage, StringComparer.OrdinalIgnoreCase))
        {
            _shell.BackgroundImageHistory.Insert(0, _shell.BackgroundImage!);
        }

        var valid = new List<string>();
        foreach (var file in _shell.BackgroundImageHistory)
        {
            if (string.IsNullOrWhiteSpace(file) || valid.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            var path = ShellBackgroundImage.Resolve(file);
            if (path is null) continue;   // 文件被手动删了：从历史里剔掉，但不影响当前配置
            valid.Add(file);
            BackgroundImageHistory.Add(new ImageHistoryItem(
                file, LoadThumbnailBitmap(path),
                string.Equals(file, _shell.BackgroundImage, StringComparison.OrdinalIgnoreCase),
                ApplyBackgroundHistory));
        }

        if (!valid.SequenceEqual(_shell.BackgroundImageHistory, StringComparer.OrdinalIgnoreCase))
            _shell.BackgroundImageHistory = valid;
    }

    private void ApplyBackgroundHistory(string fileName)
    {
        if (ShellBackgroundImage.Resolve(fileName) is null) return;
        _shell.BackgroundImage = fileName;
        RememberBackgroundHistory(fileName);
        ReloadBackgroundImage();
    }

    private void RebuildCursorHistory()
    {
        CursorImageHistory.Clear();
        _shell.CursorImageHistory ??= new();

        if (!string.IsNullOrWhiteSpace(_shell.CustomCursorImage)
            && ShellCursorImage.Resolve(_shell.CustomCursorImage) is not null
            && !_shell.CursorImageHistory.Contains(_shell.CustomCursorImage, StringComparer.OrdinalIgnoreCase))
        {
            _shell.CursorImageHistory.Insert(0, _shell.CustomCursorImage!);
        }

        var valid = new List<string>();
        foreach (var file in _shell.CursorImageHistory)
        {
            if (string.IsNullOrWhiteSpace(file) || valid.Contains(file, StringComparer.OrdinalIgnoreCase)) continue;
            var path = ShellCursorImage.Resolve(file);
            if (path is null) continue;
            valid.Add(file);
            CursorImageHistory.Add(new ImageHistoryItem(
                file, LoadThumbnailBitmap(path),
                string.Equals(file, _shell.CustomCursorImage, StringComparison.OrdinalIgnoreCase),
                ApplyCursorHistory));
        }

        if (!valid.SequenceEqual(_shell.CursorImageHistory, StringComparer.OrdinalIgnoreCase))
            _shell.CursorImageHistory = valid;
    }

    private void ApplyCursorHistory(string fileName)
    {
        if (ShellCursorImage.Resolve(fileName) is null) return;
        _shell.CustomCursorImage = fileName;
        _shell.CursorStyle = InAppCursorStyle.Custom;
        _shell.UseInAppCursor = true;
        RememberCursorHistory(fileName);
        ReloadCustomCursorImage();
        OnPropertyChanged(nameof(SelectedCursorStyleId));
        OnPropertyChanged(nameof(CursorStyleDescription));
        OnPropertyChanged(nameof(UseInAppCursor));
        OnPropertyChanged(nameof(InAppCursorKind));
    }

    // ---------- 应用内光标（v0.91.0） ----------

    private ImageSource? _customCursorImageSource;

    /// <summary>应用内光标是否启用（绑给 InAppCursorOverlay.IsActive）。</summary>
    public bool UseInAppCursor
    {
        get => _shell.UseInAppCursor;
        set
        {
            if (_shell.UseInAppCursor == value) return;
            _shell.UseInAppCursor = value;
            OnPropertyChanged();
        }
    }

    /// <summary>自定义光标图片（null = 没有 / 文件丢了；此时回退到主题内置箭头）。</summary>
    public ImageSource? CustomCursorImageSource => _customCursorImageSource;

    public bool HasCustomCursorImage => _customCursorImageSource is not null;

    /// <summary>配置里是不是记着一份光标图（文件丢了也算 true，让「清除」仍然可点）。</summary>
    public bool HasCustomCursorImageSetting => !string.IsNullOrWhiteSpace(_shell.CustomCursorImage);

    /// <summary>光标样式下拉框的选项。</summary>
    public IReadOnlyList<CursorStyleDefinition> CursorStyleOptions => InAppCursorStyle.Definitions;

    /// <summary>当前选中的光标样式 Id（auto / default / liquid / ... / custom）。</summary>
    public string SelectedCursorStyleId
    {
        get => InAppCursorStyle.Normalize(_shell.CursorStyle);
        set
        {
            var normalized = InAppCursorStyle.Normalize(value);
            if (string.Equals(SelectedCursorStyleId, normalized, StringComparison.Ordinal)) return;
            _shell.CursorStyle = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InAppCursorKind));
            OnPropertyChanged(nameof(CursorStyleDescription));
        }
    }

    /// <summary>当前光标样式的一句话说明（设置页下拉框下方）。</summary>
    public string CursorStyleDescription
        => InAppCursorStyle.Definitions.FirstOrDefault(d => d.Id == SelectedCursorStyleId)?.Description ?? "";

    /// <summary>光标深浅下拉框的选项（v0.98.0）。</summary>
    public IReadOnlyList<CursorToneDefinition> CursorToneOptions => InAppCursorStyle.ToneDefinitions;

    /// <summary>
    /// 当前选中的光标深浅 Id（<c>auto</c> / <c>light</c> / <c>dark</c>，v0.98.0）：
    /// 读写 <see cref="ShellConfig.CursorTone"/>；auto 跟外观模式，light / dark 强制指定。
    /// </summary>
    public string SelectedCursorToneId
    {
        get => InAppCursorStyle.NormalizeTone(_shell.CursorTone);
        set
        {
            var normalized = InAppCursorStyle.NormalizeTone(value);
            if (string.Equals(SelectedCursorToneId, normalized, StringComparison.Ordinal)) return;
            _shell.CursorTone = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CursorToneDescription));
            OnPropertyChanged(nameof(InAppCursorToneIsDark));
        }
    }

    /// <summary>当前光标深浅的一句话说明（设置页下拉框下方）。</summary>
    public string CursorToneDescription
        => InAppCursorStyle.ToneDefinitions.FirstOrDefault(d => d.Id == SelectedCursorToneId)?.Description ?? "";

    /// <summary>内置箭头是否用深色系（绑给 <c>InAppCursorOverlay.UseDarkTone</c>；跟着界面深浅或用户强制）。</summary>
    public bool InAppCursorToneIsDark
        => InAppCursorStyle.UseDarkTone(_shell.CursorTone, IsLightMode);

    /// <summary>实际画哪套光标：auto 跟主题；custom 没图片时回退主题样式。</summary>
    public InAppCursorKind InAppCursorKind
        => InAppCursorStyle.Resolve(_shell.CursorStyle, UiTheme, HasCustomCursorImage);

    /// <summary>设置页里自定义光标的状态文字。</summary>
    public string CursorImageInfoText
    {
        get
        {
            if (HasCustomCursorImage)
            {
                var size = ShellCursorImage.SizeText(_shell.CustomCursorImage);
                return string.IsNullOrEmpty(size)
                    ? _shell.CustomCursorImage!
                    : $"{_shell.CustomCursorImage}（{size}）";
            }

            return string.IsNullOrWhiteSpace(_shell.CustomCursorImage)
                ? "还没有上传自定义光标图。"
                : "光标图文件不见了（可能被手动删了），请重新选择。";
        }
    }

    public RelayCommand ChooseCursorImageCommand { get; }
    public RelayCommand ClearCursorImageCommand { get; }

    private void ChooseCursorImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择自定义光标图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = ShellCursorImage.Resolve(_shell.CustomCursorImage) is { } current
                ? Path.GetDirectoryName(current)!
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        if (dialog.ShowDialog() != true) return;
        try
        {
            var fileName = ShellCursorImage.Save(dialog.FileName);
            _shell.CustomCursorImage = fileName;
            _shell.CursorStyle = InAppCursorStyle.Custom;
            _shell.UseInAppCursor = true;
            RememberCursorHistory(fileName);
            ReloadCustomCursorImage();
            OnPropertyChanged(nameof(SelectedCursorStyleId));
            OnPropertyChanged(nameof(CursorStyleDescription));
            OnPropertyChanged(nameof(UseInAppCursor));
            OnPropertyChanged(nameof(InAppCursorKind));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"光标图片设置失败：{ex.Message}", "应用内光标",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearCursorImage()
    {
        if (string.IsNullOrWhiteSpace(_shell.CustomCursorImage) && _customCursorImageSource is null) return;
        _shell.CustomCursorImage = null;
        _shell.CursorStyle = InAppCursorStyle.Auto;
        ReloadCustomCursorImage();
        OnPropertyChanged(nameof(SelectedCursorStyleId));
        OnPropertyChanged(nameof(CursorStyleDescription));
        OnPropertyChanged(nameof(InAppCursorKind));
    }

    private void ReloadCustomCursorImage()
    {
        var path = ShellCursorImage.Resolve(_shell.CustomCursorImage);
        _customCursorImageSource = path is null ? null : LoadImageBitmap(path, 512);
        OnPropertyChanged(nameof(CustomCursorImageSource));
        OnPropertyChanged(nameof(HasCustomCursorImage));
        OnPropertyChanged(nameof(HasCustomCursorImageSetting));
        OnPropertyChanged(nameof(CursorImageInfoText));
        OnPropertyChanged(nameof(InAppCursorKind));
        RebuildCursorHistory();
    }

    // ---------- 粒子颜色（v0.22.0） ----------

    /// <summary>
    /// 是否启用自定义粒子颜色（默认关 = 原来的淡紫白）。开启后颜色 1 / 2 才参与取色。
    /// 读写 <see cref="ShellConfig.ParticleCustomColors"/>，自动落盘。
    /// </summary>
    public bool ParticleCustomColorsEnabled
    {
        get => _shell.ParticleCustomColors;
        set
        {
            if (_shell.ParticleCustomColors == value) return;
            _shell.ParticleCustomColors = value;
            OnPropertyChanged();
        }
    }

    /// <summary>颜色 1 是否参与取色（默认开；总开关关着时不起作用）。</summary>
    public bool ParticleColor1Enabled
    {
        get => _shell.ParticleColor1Enabled;
        set
        {
            if (_shell.ParticleColor1Enabled == value) return;
            _shell.ParticleColor1Enabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>颜色 2 是否参与取色（默认开；只勾一种时粒子是单色）。</summary>
    public bool ParticleColor2Enabled
    {
        get => _shell.ParticleColor2Enabled;
        set
        {
            if (_shell.ParticleColor2Enabled == value) return;
            _shell.ParticleColor2Enabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>颜色 1（主页设置里的拾色器双向绑定；存 <c>#RRGGBB</c>）。</summary>
    public Color ParticleColor1Value
    {
        get => ParticleColors.Parse(_shell.ParticleColor1, ParticleColors.Default1);
        set
        {
            var hex = ParticleColors.ToHex(value);
            if (string.Equals(_shell.ParticleColor1, hex, StringComparison.Ordinal)) return;
            _shell.ParticleColor1 = hex;
            OnPropertyChanged();
        }
    }

    /// <summary>颜色 2（主页设置里的拾色器双向绑定；存 <c>#RRGGBB</c>）。</summary>
    public Color ParticleColor2Value
    {
        get => ParticleColors.Parse(_shell.ParticleColor2, ParticleColors.Default2);
        set
        {
            var hex = ParticleColors.ToHex(value);
            if (string.Equals(_shell.ParticleColor2, hex, StringComparison.Ordinal)) return;
            _shell.ParticleColor2 = hex;
            OnPropertyChanged();
        }
    }

    /// <summary>
    /// 「点 × 时最小化到托盘」是否选中（主页设置里的两个单选项之一）。
    /// 读写 <see cref="ShellConfig.CloseAction"/>，由 <see cref="ToolConfigStore"/> 自动落盘。
    /// <para>两个单选项各绑一个 bool 属性：WPF 取消选中时会传 false，这里**只处理 true**，
    /// 否则两个属性会互相把对方写回去。</para>
    /// </summary>
    public bool MinimizeToTrayOnClose
    {
        get => _shell.CloseAction == ShellCloseAction.MinimizeToTray;
        set
        {
            if (!value || MinimizeToTrayOnClose) return;
            _shell.CloseAction = ShellCloseAction.MinimizeToTray;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ExitOnClose));
        }
    }

    /// <summary>「点 × 时关闭应用」是否选中（默认）。见 <see cref="MinimizeToTrayOnClose"/>。</summary>
    public bool ExitOnClose
    {
        get => _shell.CloseAction == ShellCloseAction.Exit;
        set
        {
            if (!value || ExitOnClose) return;
            _shell.CloseAction = ShellCloseAction.Exit;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MinimizeToTrayOnClose));
        }
    }

    // ---------- 打开方式关联（v0.79.0，主页设置里的开关 + 清理按钮） ----------

    private string _openWithStatusText = "";

    /// <summary>
    /// 「打开方式」关联开关在当前构建里是否可用：**只有 Release / publish.ps1 发布版可用**；
    /// Debug 构建固定关闭（界面灰掉），启动时还会自动清理残留（原因见
    /// <see cref="OpenWithRegistration.UnsupportedBuildMessage"/>）。
    /// </summary>
    public bool OpenWithAssociationAvailable => OpenWithRegistration.IsBuildSupported;

    /// <summary>
    /// 主页设置 → 打开方式关联：是否把本工具登记进 Windows 右键「打开方式」。
    /// <para>打开 = 立即登记 3 个入口；关闭 = 立即清理并落盘，之后每次启动都会自动清掉残留。
    /// Debug 构建下固定为 <c>false</c>（不可操作）。</para>
    /// </summary>
    public bool OpenWithAssociationEnabled
    {
        get => OpenWithAssociationAvailable && _shell.OpenWithAssociationEnabled;
        set
        {
            if (!OpenWithAssociationAvailable || OpenWithAssociationEnabled == value) return;
            var mainExe = OpenWithMainExecutablePath();

            if (value)
            {
                var result = OpenWithRegistration.Register(mainExe);
                if (result.Success) _shell.OpenWithAssociationEnabled = true;
                OpenWithStatusText = result.Message;
            }
            else
            {
                var result = OpenWithRegistration.ClearAll(mainExe);
                _shell.OpenWithAssociationEnabled = false;
                OpenWithStatusText = result.Message;
            }

            OnPropertyChanged();
        }
    }

    /// <summary>打开方式关联卡片里的说明（Debug 构建用不可用原因）。</summary>
    public string OpenWithAssociationHint => OpenWithAssociationAvailable
        ? "打开后：右键任意文件 → 打开方式 里出现 3 个「凉雨工具集」入口（按文件类型 / 以文本方式 / 以压缩包方式），"
          + "程序更新 / 换目录后启动会自动刷新。关闭后：立即清理登记，而且每次启动都会自动清一次，"
          + "防止 Windows 记住旧条目。只写当前用户注册表（HKCU），不需要管理员。"
        : OpenWithRegistration.UnsupportedBuildMessage;

    /// <summary>打开方式开关 / 清理操作的结果说明（设置页里显示，空 = 不显示）。</summary>
    public string OpenWithStatusText
    {
        get => _openWithStatusText;
        set => Set(ref _openWithStatusText, value);
    }

    /// <summary>
    /// 启动时同步「打开方式」：开关开着 → 登记 / 刷新入口副本；关着（或 Debug 构建）→ 有残留就清理。
    /// <para>由 <c>App.OnStartup</c> 在主窗口显示前调用。失败只写 Debug 输出，不影响启动。</para>
    /// </summary>
    public void SyncOpenWithAssociationOnStartup()
    {
        try
        {
            var mainExe = OpenWithMainExecutablePath();

            if (!OpenWithAssociationAvailable)
            {
                // Debug / 自检构建：开关固定关闭，并且把之前版本留下的登记清掉
                if (_shell.OpenWithAssociationEnabled)
                {
                    _shell.OpenWithAssociationEnabled = false;
                    OnPropertyChanged(nameof(OpenWithAssociationEnabled));
                }

                if (OpenWithRegistration.HasRegistrationArtifacts(mainExe))
                    OpenWithRegistration.ClearAll(mainExe);
                return;
            }

            if (_shell.OpenWithAssociationEnabled)
            {
                var result = OpenWithRegistration.Register(mainExe);
                OpenWithStatusText = result.Message;
                if (!result.Success) System.Diagnostics.Debug.WriteLine($"[OpenWith] 启动登记失败：{result.Message}");
            }
            else if (OpenWithRegistration.HasRegistrationArtifacts(mainExe))
            {
                // 开关关着：Windows 可能还记着上次的登记 → 每次启动自动清一次
                var result = OpenWithRegistration.ClearAll(mainExe);
                OpenWithStatusText = result.Message;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[OpenWith] 启动同步失败：{ex.Message}");
        }
    }

    private void ClearOpenWithAssociation()
    {
        var result = OpenWithRegistration.ClearAll(OpenWithMainExecutablePath());
        if (_shell.OpenWithAssociationEnabled)
        {
            _shell.OpenWithAssociationEnabled = false;
            OnPropertyChanged(nameof(OpenWithAssociationEnabled));
        }

        OpenWithStatusText = result.Message;
    }

    private static string OpenWithMainExecutablePath()
        => OpenWithRegistration.ResolveCanonicalExecutablePath(Environment.ProcessPath);

    // ---------- 开机自启（v0.99.0，主页设置里的开关） ----------

    private string _startupStatusText = "";

    /// <summary>
    /// 主页设置 → 开机自启：开机后是否自动启动本程序。
    /// <para>打开 = 立即写当前用户的开机启动项（<c>HKCU\…\Run</c>，不需要管理员）；
    /// 关闭 = 立即删掉，并清掉任务管理器里那条「已禁用」记录。开关本身存
    /// <see cref="ShellConfig.StartWithWindows"/>，由 <see cref="ToolConfigStore"/> 自动落盘。</para>
    /// <para>写注册表失败时开关保持原样，只把原因写进 <see cref="StartupStatusText"/>，
    /// 免得界面显示「已开启」而系统里其实没有。</para>
    /// </summary>
    public bool StartWithWindows
    {
        get => _shell.StartWithWindows;
        set
        {
            if (StartWithWindows == value) return;

            var result = value
                ? StartupRegistration.Register(Environment.ProcessPath)
                : StartupRegistration.Unregister();

            StartupStatusText = result.Message;
            if (!result.Success) return;   // 写失败：保持原开关（界面不会骗人）

            _shell.StartWithWindows = value;
            OnPropertyChanged();
        }
    }

    /// <summary>开机自启开关操作的结果说明（设置页里显示，空 = 不显示）。</summary>
    public string StartupStatusText
    {
        get => _startupStatusText;
        set => Set(ref _startupStatusText, value);
    }

    // ---------- 标题栏日期时间（v1.46.0） ----------

    /// <summary>标题栏是否显示**日期**（默认开）。</summary>
    public bool ShowTitleBarDate
    {
        get => _shell.ShowTitleBarDate;
        set
        {
            if (_shell.ShowTitleBarDate == value) return;
            _shell.ShowTitleBarDate = value;
            OnPropertyChanged();
            RefreshTitleBarClock();
        }
    }

    /// <summary>标题栏是否显示**时间**（默认开）。</summary>
    public bool ShowTitleBarTime
    {
        get => _shell.ShowTitleBarTime;
        set
        {
            if (_shell.ShowTitleBarTime == value) return;
            _shell.ShowTitleBarTime = value;
            OnPropertyChanged();
            RefreshTitleBarClock();
        }
    }

    private string _titleBarClockText = "";

    /// <summary>标题栏上那行日期时间文字（由计时器每秒刷新）。</summary>
    public string TitleBarClockText
    {
        get => _titleBarClockText;
        private set => Set(ref _titleBarClockText, value);
    }

    private bool _titleBarDateVisible = true;

    /// <summary>标题栏那整块要不要显示（两个开关都关掉 = 隐藏）。</summary>
    public bool TitleBarDateVisible
    {
        get => _titleBarDateVisible;
        private set => Set(ref _titleBarDateVisible, value);
    }

    /// <summary>标题栏当前跟随的是哪个时区（设置页里给用户一句说明）。</summary>
    public string TitleBarClockSourceText
    {
        get
        {
            var source = ClockBarSource.Current();
            if (source is { } s)
            {
                var (_, offset, _, _, isFallback) = ClockBarSource.Resolve(DateTime.UtcNow);
                var offsetText = offset == TimeSpan.Zero ? "UTC" : $"UTC{(offset < TimeSpan.Zero ? "-" : "+")}{offset.Duration():hh\\:mm}";
                return isFallback ? $"标题栏时间：{s.Name}（{offsetText}）" : $"标题栏时间跟随：{s.Name}（{offsetText}）";
            }

            return "标题栏时间跟随：本机时区（时钟工具里还没有城市）";
        }
    }

    /// <summary>
    /// 刷新标题栏上那行日期时间。
    /// <para>时区来自 <see cref="ClockBarSource"/>（全球时钟工具选定的那只钟）；
    /// 显示哪几段由两个开关决定。</para>
    /// </summary>
    public void RefreshTitleBarClock()
    {
        var showDate = _shell.ShowTitleBarDate;
        var showTime = _shell.ShowTitleBarTime;
        var visible = showDate || showTime;

        TitleBarDateVisible = visible;
        if (!visible)
        {
            TitleBarClockText = "";
            return;
        }

        var (wallClock, _, _, _, _) = ClockBarSource.Resolve(DateTime.UtcNow);
        TitleBarClockText = ClockBarSource.FormatBar(wallClock, showDate, showTime);

        OnPropertyChanged(nameof(TitleBarClockSourceText));
    }

    /// <summary>
    /// 分步快捷键两步之间等多久（毫秒；<b>0 = 不限时</b>）。
    /// <para>全程序统一一份（<see cref="ShellConfig.ShortcutSequenceTimeoutMs"/>）；
    /// 改一下立即写进引擎并对所有分步快捷键生效，不需要重启。</para>
    /// </summary>
    public int ShortcutSequenceTimeoutMs
    {
        get => _shell.ShortcutSequenceTimeoutMs;
        set
        {
            var normalized = value <= 0
                ? 0
                : Math.Clamp(value, ShortcutTiming.MinSequenceTimeoutMs, ShortcutTiming.MaxSequenceTimeoutMs);
            if (_shell.ShortcutSequenceTimeoutMs == normalized) return;

            _shell.ShortcutSequenceTimeoutMs = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShortcutSequenceTimeoutText));
            OnPropertyChanged(nameof(SequenceTimeoutUnlimited));

            ShortcutRegistry.SequenceTimeoutMs = normalized;
            ShortcutHub.ApplyAll();
        }
    }

    /// <summary>等待时长的可读文字（「5 秒」/「不限时」）。</summary>
    public string ShortcutSequenceTimeoutText => ShortcutTiming.Describe(_shell.ShortcutSequenceTimeoutMs);

    /// <summary>是否选了「不限时」（界面据此禁用滑块）。</summary>
    public bool SequenceTimeoutUnlimited
    {
        get => _shell.ShortcutSequenceTimeoutMs <= 0;
        set
        {
            if (SequenceTimeoutUnlimited == value) return;

            // 勾上 = 0（不限时）；取消 = 回到默认 5 秒
            ShortcutSequenceTimeoutMs = value ? 0 : ShortcutTiming.DefaultSequenceTimeoutMs;
        }
    }

    /// <summary>
    /// 启动时同步「开机自启」：以配置为准把注册表对齐 —— 开着就刷新成当前 exe 路径
    /// （程序换过目录也能启动对的那个），关着但系统里还留着就清掉。
    /// <para>由 <c>App.OnStartup</c> 在主窗口显示前调用；失败只写 Debug 输出，不影响启动。</para>
    /// </summary>
    public void SyncStartWithWindowsOnStartup()
    {
        try
        {
            if (_shell.StartWithWindows)
            {
                var result = StartupRegistration.EnsureUpToDate(Environment.ProcessPath);
                if (!result.Success) System.Diagnostics.Debug.WriteLine($"[Startup] 刷新开机自启失败：{result.Message}");
                return;
            }

            if (StartupRegistration.IsRegistered())
            {
                var result = StartupRegistration.Unregister();
                if (!result.Success) System.Diagnostics.Debug.WriteLine($"[Startup] 清理开机自启失败：{result.Message}");
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Startup] 启动同步失败：{ex.Message}");
        }
    }

    // ---------- 命令 ----------

    public RelayCommand GoHomeCommand { get; }
    public RelayCommand OpenToolCommand { get; }
    public RelayCommand ClearSearchCommand { get; }
    public RelayCommand SearchTagCommand { get; }

    /// <summary>标签墙「展开全部 / 收起」（3 行横向滚动 ↔ 原来的换行铺开；只改内存状态，不写配置）。</summary>
    public RelayCommand ToggleTagBarExpandedCommand { get; }

    /// <summary>进某个类别页（参数可为 <see cref="CategoryCard"/> / <see cref="ToolCatalogNode"/> / 类别名）。</summary>
    public RelayCommand NavigateCategoryCommand { get; }

    /// <summary>后退：按访问顺序回到上一个页面（主页 / 类别页 / 工具页都算）。</summary>
    public RelayCommand GoBackCommand { get; }

    /// <summary>前进：回到后退之前所在的页面。</summary>
    public RelayCommand GoForwardCommand { get; }

    /// <summary>
    /// 返回上一级：工具 → 所属类别；类别 → 父类别 / 主页（**只在类别页顶部 / 空状态里用**；
    /// 顶部工具条已经换成浏览器式的后退 / 前进按钮了）。
    /// </summary>
    public RelayCommand NavigateParentCommand { get; }

    /// <summary>点面包屑跳转（参数是 <see cref="BreadcrumbItem"/>）。</summary>
    public RelayCommand NavigateBreadcrumbCommand { get; }

    /// <summary>打开「主页设置」窗口（标题区右上角 ⚙ 按钮）。</summary>
    public RelayCommand OpenSettingsCommand { get; }

    /// <summary>主页设置 → 打开方式关联：「清理」按钮（Debug 构建也能用；同时把开关落成关闭）。</summary>
    public RelayCommand ClearOpenWithAssociationCommand { get; }

    /// <summary>点左下角迷你条 → 回到那个正在后台播放的工具。</summary>
    public RelayCommand OpenBackgroundToolCommand { get; }

    /// <summary>新建一个空白标签页（主页）。</summary>
    public RelayCommand NewTabCommand { get; }

    /// <summary>切到某个标签页（参数是 <see cref="ToolTab"/>）。</summary>
    public RelayCommand ActivateTabCommand { get; }

    /// <summary>关闭某个标签页（参数是 <see cref="ToolTab"/>；关最后一个会自动补一个主页标签）。</summary>
    public RelayCommand CloseTabCommand { get; }

    // ---------- 左下角迷你条（后台播放） ----------

    private FrameworkElement? _keptAliveView;
    private ITool? _keptAliveTool;
    private IBackgroundTool? _keptAliveBackground;

    // ---------- 工具页状态缓存（切走不销毁，切回来原样复用） ----------

    /// <summary>最多缓存多少个工具页（超出按最久未用淘汰，淘汰时才会真的 NotifyClosed）。</summary>
    private const int MaxCachedToolViews = 12;

    /// <summary>工具 Id → 上次离开时留着的视图（DataContext 就是原来那个 ViewModel，状态全在）。</summary>
    private readonly Dictionary<string, FrameworkElement> _toolViewCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>缓存使用顺序（旧 → 新），用来按 LRU 淘汰。</summary>
    private readonly List<string> _toolViewCacheOrder = new();

    private object? _miniPanelSource;
    private bool _miniPanelVisible;

    /// <summary>迷你条绑定用的对象（通常是那个工具的 ViewModel）；没有后台工具时为 null。</summary>
    public object? MiniPanelSource
    {
        get => _miniPanelSource;
        private set => Set(ref _miniPanelSource, value);
    }

    /// <summary>迷你条要不要显示。</summary>
    public bool MiniPanelVisible
    {
        get => _miniPanelVisible;
        private set => Set(ref _miniPanelVisible, value);
    }

    public MainViewModel(IEnumerable<ITool> tools)
    {
        _shellStore = ToolConfigStore.For(ShellToolId);
        _shell = _shellStore.Load<ShellConfig>();

        // 分步快捷键的等待时长（全程序统一）：配置 → 注册表 → 引擎（App 启动时 ApplyAll 会用它）
        ShortcutRegistry.SequenceTimeoutMs = _shell.ShortcutSequenceTimeoutMs;
        InitializeEffects();
        InitializeThemeBlurOptions();     // 三套半透明玻璃风格的「背景图模糊度」滑块（选中对应风格才显示）
        InitializeContextMenuOptions();    // 右键菜单模糊度滑块 + 模糊 / 出现效果
        InitializeCloudOptions();          // 云间天上的云朵速度 / 密度滑块（选中云间天上才显示）
        InitializeRenderGpu();              // 渲染 GPU（v0.96.0）：记录本次启动实际用的模式 + 检测显卡
        ApplyPaneSplitterHintOpacity();   // 工具页分隔条的「提示线」全局透明度（主页设置里可调）

        // 开发 / 截图：YLT_THEME=liquid-glass / dao 临时切 UI；YLT_THEME_MODE=light|dark 临时改深浅；
        // YLT_PALETTE=teal|indigo|… 临时指定默认风格的配色（都只影响本次运行、不写配置）
        _themeOverride = ThemeManager.ParseThemeName(Environment.GetEnvironmentVariable("YLT_THEME"));
        _appearanceModeOverride = SystemThemeMode.Parse(Environment.GetEnvironmentVariable("YLT_THEME_MODE"));
        var paletteOverride = Environment.GetEnvironmentVariable("YLT_PALETTE")?.Trim();
        _paletteOverride = string.IsNullOrWhiteSpace(paletteOverride) ? null : paletteOverride;

        InitializeThemePalettes();

        // 跟随系统：只在 System 模式跑定时器（2 秒看一次注册表，成本可忽略；退出时停掉）
        _systemThemeTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2),
        };
        _systemThemeTimer.Tick += OnSystemThemeTimerTick;
        EnsureSystemThemeTimer();

        // 标题栏日期时间（v1.46.0）：对齐到整秒刷新；时区来源变了（时钟工具改跟随）立即重算
        RefreshTitleBarClock();
        _titleBarClockTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _titleBarClockTimer.Tick += (_, _) => RefreshTitleBarClock();
        _titleBarClockTimer.Start();
        ClockBarSource.Changed += (_, _) => RefreshTitleBarClock();

        // 背景图（v0.43.0）：启动时按配置解码一次；文件不在 / 损坏就当作没有背景图
        ReloadBackgroundImage();
        ReloadCustomCursorImage();

        // 截图 / 调试：YLT_HOME_TAGS=hidden 临时隐藏标签墙（验证「设置里关掉」的样子）、
        // =expanded 临时展开（同时强制显示，免得配置里刚好关着标签墙时截图截不到）；只影响本次运行，不写配置。
        switch (Environment.GetEnvironmentVariable("YLT_HOME_TAGS")?.Trim().ToLowerInvariant())
        {
            case "hidden" or "hide" or "off":
                _homeTagsVisibleOverride = false;
                break;
            case "expanded" or "expand" or "open":
                _homeTagsVisibleOverride = true;
                _isTagBarExpanded = true;
                break;
        }

        GoHomeCommand = new RelayCommand(_ => GoHome());
        OpenToolCommand = new RelayCommand(p =>
        {
            if (p is ITool t) OpenTool(t);
            else if (p is ToolCard c) OpenTool(c.Tool);
        });
        ClearSearchCommand = new RelayCommand(_ => SearchText = "");
        SearchTagCommand = new RelayCommand(p =>
        {
            if (p is string tag && !string.IsNullOrWhiteSpace(tag)) SearchText = tag;
        });
        ToggleTagBarExpandedCommand = new RelayCommand(_ => IsTagBarExpanded = !IsTagBarExpanded);
        NavigateCategoryCommand = new RelayCommand(p =>
        {
            switch (p)
            {
                case CategoryCard card:
                    NavigateToNode(card.Node);
                    break;
                case ToolCatalogNode node:
                    NavigateToNode(node);
                    break;
                case string name when !string.IsNullOrWhiteSpace(name):
                    if (_catalogRoot.FindByPath(new[] { name }) is { IsRoot: false } found) NavigateToNode(found);
                    break;
            }
        });
        GoBackCommand = new RelayCommand(_ => GoBack());
        GoForwardCommand = new RelayCommand(_ => GoForward());
        NavigateParentCommand = new RelayCommand(_ => NavigateParent());
        NavigateBreadcrumbCommand = new RelayCommand(p =>
        {
            if (p is BreadcrumbItem item) NavigateBreadcrumb(item);
        });
        OpenSettingsCommand = new RelayCommand(_ => OpenSettings());   // 进「主页设置」页面（v0.26.0 起不再是独立窗口）
        ClearOpenWithAssociationCommand = new RelayCommand(_ => ClearOpenWithAssociation());
        OpenBackgroundToolCommand = new RelayCommand(_ =>
        {
            if (_keptAliveTool is { } tool) OpenTool(tool);
        });
        NewTabCommand = new RelayCommand(_ => NewTab());
        ActivateTabCommand = new RelayCommand(p =>
        {
            if (p is ToolTab tab) ActivateTab(tab);
        });
        CloseTabCommand = new RelayCommand(p =>
        {
            if (p is ToolTab tab) CloseTab(tab);
        });

        // 背景图（v0.43.0）：选图 / 清除，都只改 Data\shell\background 里的那份副本
        ChooseBackgroundImageCommand = new RelayCommand(_ => ChooseBackgroundImage());
        ClearBackgroundImageCommand = new RelayCommand(_ => ClearBackgroundImage());
        ChooseCursorImageCommand = new RelayCommand(_ => ChooseCursorImage());
        ClearCursorImageCommand = new RelayCommand(_ => ClearCursorImage());

        // 渲染 GPU（v0.96.0）：重启本程序 / 打开 Windows 图形设置核对（设置改完要重启才生效）
        RestartAppCommand = new RelayCommand(_ => RestartForRenderGpu());
        OpenWindowsGraphicsSettingsCommand = new RelayCommand(_ => OpenWindowsGraphicsSettings());

        BuildCatalog(tools);

        AllTags = ToolFilter.CollectTags(_allCards);

        // 主页设置 → AI 设置：全局 AI 配置 + 按工具开关（实现 IAiTool 的工具自动进来）
        Ai = new AiSettingsViewModel(Tools);

        // 「清理缓存 / 重建配置」面板：功能列表按目录树顺序，外壳自己也算一个配置
        // （Config\shell\config.json 就是主页设置本身，重建它 = 主页设置恢复默认）。
        var configTargets = new List<ToolRef> { new(ShellToolId, "主页 / 外壳设置"), new("ai", "AI 设置") };
        configTargets.AddRange(_catalogRoot.AllTools.Select(tool => new ToolRef(tool.Id, tool.Name)));
        Maintenance = new MaintenanceViewModel(Tools.ToList(), configTargets, ResetToolConfig, OnConfigImported);

        // 开发调试：YLT_HOME_SEARCH=关键词 可以在启动时预置搜索词（截图验证“筛选后/无结果”状态用）
        var presetSearch = Environment.GetEnvironmentVariable("YLT_HOME_SEARCH");
        if (!string.IsNullOrWhiteSpace(presetSearch)) _searchText = presetSearch;

        var ffmpeg = FFmpegLocator.Find(null);
        StatusText = $"共加载 {Tools.Count} 个工具 · {_catalogRoot.Children.Count} 个类别"
                     + $" · FFmpeg：{(ffmpeg is not null ? "已找到" : "未找到（可在工具内配置）")}"
                     + $" · 数据/配置目录：{AppPaths.Root} · v{AppVersion}";

        // 至少有一个标签页；第一页固定是主页。它自己带着一份导航历史，
        // 之后新建的标签也各有一份（互不影响）。
        var initialTab = new ToolTab();
        initialTab.SearchText = _searchText;
        ToolTabs.Add(initialTab);
        _activeTab = initialTab;
        initialTab.IsActive = true;
        initialTab.UpdateFromLocation(ShellLocation.Home);

        GoHome();

        // 截图用：YLT_MINI_DEMO=1 —— 打开播放器（配合 YLT_PLAYER_DEMO 塞几条假列表）再切回主页，
        // 让左下角的迷你条出现（就是“后台播放”的那个效果）
        if (Environment.GetEnvironmentVariable("YLT_MINI_DEMO") is not null) SeedMiniPanelDemo();
    }

    /// <summary>建目录树、卡片索引与侧边栏（顺序：首页 + 根层类别 + 根层工具）。</summary>
    private void BuildCatalog(IEnumerable<ITool> tools)
    {
        var toolList = tools.Where(t => t is not null).ToList();
        _catalogRoot = ToolCatalog.Build(toolList, ShellCategories.All);
        _currentNode = _catalogRoot;
        _currentToolNode = _catalogRoot;

        foreach (var tool in toolList)
        {
            Tools.Add(tool);
            var card = new ToolCard(tool, _shell.GetLastUsed(tool.Id));
            _allCards.Add(card);
            _cardById[tool.Id] = card;
        }

        // 快捷栏只认当前真实存在的工具 Id：插件被删 / 改名后，旧 Id 清掉（顺序保持不变）
        _shell.QuickSidebarTools = QuickSidebarList.Normalize(
            _shell.QuickSidebarTools, toolList.Select(t => t.Id));

        RebuildNavItems();
    }

    /// <summary>只给截图/冒烟用：开一下播放器再回主页，制造“正在后台播放”的状态。</summary>
    private void SeedMiniPanelDemo()
    {
        var player = Tools.FirstOrDefault(t => string.Equals(t.Id, "media-player", StringComparison.OrdinalIgnoreCase));
        if (player is null) return;
        OpenTool(player);
        GoHome();
    }

    /// <summary>程序版本（取自程序集，别再写死在状态栏里）。</summary>
    private static string AppVersion
        => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    // ---------- 导航 ----------

    /// <summary>回主页：显示根层类别卡片 + 根层工具卡片。</summary>
    private void GoHome()
    {
        CloseCurrentTool();
        _pageKind = ShellPageKind.Home;
        _currentNode = _catalogRoot;
        _currentTool = null;
        _currentToolNode = _catalogRoot;

        RefreshToolCards();

        _syncingNav = true;
        SelectedNavItem = NavItems.FirstOrDefault(n => n.IsHome);
        _syncingNav = false;

        CurrentView = new HomeView { DataContext = this };
        UpdateBreadcrumbs();
        RefreshHeader();
        RecordHistory(ShellLocation.Home);
        CurrentTitle = "工具集主页";
        UpdateMiniPanel();
    }

    /// <summary>进类别页（node.IsRoot 时等价于回主页）。任意深度都走这一条。</summary>
    private void NavigateToNode(ToolCatalogNode node)
    {
        if (node.IsRoot)
        {
            GoHome();
            return;
        }

        CloseCurrentTool();
        _pageKind = ShellPageKind.Category;
        _currentNode = node;
        _currentTool = null;
        _currentToolNode = node;

        RefreshToolCards();

        _syncingNav = true;
        SelectedNavItem = FindNavItemForNode(node);
        _syncingNav = false;

        CurrentView = new CategoryView { DataContext = this };
        UpdateBreadcrumbs();
        RefreshHeader();
        RecordHistory(ShellLocation.ForCategory(node));
        CurrentTitle = node.Name;
        UpdateMiniPanel();
    }

    /// <summary>
    /// 返回上一级（**类别页顶部 / 空状态里的按钮**用；顶部工具条已经换成浏览器式后退 / 前进）：
    /// 工具 → 所属类别；类别 → 父类别；主页不动。
    /// </summary>
    private void NavigateParent()
    {
        switch (_pageKind)
        {
            case ShellPageKind.Tool:
                NavigateToNode(_currentToolNode);
                break;
            case ShellPageKind.Category:
                NavigateToNode(_currentNode.Parent ?? _catalogRoot);
                break;
            case ShellPageKind.Settings:
                GoHome();
                break;
            default:
                GoHome();
                break;
        }
    }

    // ---------- 浏览器式导航历史（每个标签页一份） ----------

    /// <summary>
    /// 把一次“访问页面”记进**当前标签页**的历史。重复访问当前页不会新增；
    /// 在历史中间导航会截断后面的“前进”记录。
    /// </summary>
    private void RecordHistory(ShellLocation location)
    {
        if (_activeTab is null) return;

        // 标签标题跟着当前页走（记录 / 回放 / 切换标签都要更新）
        _activeTab.UpdateFromLocation(location);

        if (_replayingHistory)
        {
            NotifyHistoryChanged();
            return;
        }

        _activeTab.History.Push(location);
        NotifyHistoryChanged();
    }

    private void NotifyHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(ActiveTab));
    }

    /// <summary>后退一格：把页面切回当前标签页历史里的上一个位置（不再往历史里记）。</summary>
    private void GoBack()
    {
        if (_activeTab?.History is not { } history || !history.TryGoBack(out var location)) return;
        ReplayHistory(location);
    }

    /// <summary>前进一格：把页面切回当前标签页历史里的下一个位置。</summary>
    private void GoForward()
    {
        if (_activeTab?.History is not { } history || !history.TryGoForward(out var location)) return;
        ReplayHistory(location);
    }

    /// <summary>
    /// 给「← / → 右键菜单」用的历史项：后退菜单从最近的一页往前排，前进菜单从最近的一页往后排。
    /// 最多取 <paramref name="max"/> 条，避免菜单长到屏幕外。
    /// </summary>
    public IReadOnlyList<HistoryMenuEntry> GetHistoryMenuEntries(bool forward, int max = 20)
    {
        var history = _activeTab?.History;
        if (history is null || history.Index < 0) return Array.Empty<HistoryMenuEntry>();

        var indices = forward
            ? Enumerable.Range(history.Index + 1, history.Count - history.Index - 1)
            : Enumerable.Range(0, history.Index).Reverse();

        return indices.Take(Math.Max(0, max))
            .Select(i => new HistoryMenuEntry(i, history.Entries[i]))
            .ToList();
    }

    /// <summary>跳到当前标签页历史里的某一项（右键菜单点某一页时用）。</summary>
    public void GoToHistoryIndex(int index)
    {
        var history = _activeTab?.History;
        if (history is null || index < 0 || index >= history.Count) return;

        while (history.Index > index && history.TryGoBack(out _))
        {
        }
        while (history.Index < index && history.TryGoForward(out _))
        {
        }

        if (history.Current is { } location) ReplayHistory(location);
    }

    /// <summary>
    /// 按历史记录重建页面。回放期间 <see cref="RecordHistory"/> 不记新历史；
    /// 工具页不刷新“最近使用”（回看旧页面 ≠ 刚打开这个功能）。
    /// </summary>
    private void ReplayHistory(ShellLocation location)
    {
        _replayingHistory = true;
        try
        {
            ShowLocation(location);
        }
        finally
        {
            _replayingHistory = false;
        }

        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    // ---------- 工具标签页 ----------

    /// <summary>标签页数量大于 1（标签上的 ✕ / 设置页提示用）。</summary>
    public bool HasMultipleTabs => ToolTabs.Count > 1;

    /// <summary>当前是否有标签页可关闭（始终至少有一个，所以只为空时 false）。</summary>
    public bool CanCloseActiveTab => _activeTab is not null;

    /// <summary>新建一个空白标签页（主页）。</summary>
    public void NewTab()
    {
        if (!ToolTabsEnabled) return;
        CreateTabAndNavigate(ShellLocation.Home, "");
    }

    /// <summary>
    /// 在**新标签页**打开某个页面（右键菜单 / Ctrl+左键用）。
    /// 工具页与设置页如果已经在别的标签里，就直接切过去，避免同一个工具出现两份定时器 / 播放器。
    /// </summary>
    public void OpenLocationInNewTab(ShellLocation location)
    {
        if (location is null) return;
        if (!ToolTabsEnabled)
        {
            ShowLocation(location);
            return;
        }

        if (location.Kind is ShellLocationKind.Tool or ShellLocationKind.Settings)
        {
            var existing = ToolTabs.FirstOrDefault(t => t.Location.Equals(location));
            if (existing is not null)
            {
                ActivateTab(existing);
                return;
            }
        }

        CreateTabAndNavigate(location, "");
    }

    /// <summary>关闭当前标签页（Ctrl+W）；只剩一个时自动补一个主页标签。</summary>
    public void CloseActiveTab()
    {
        if (_activeTab is { } tab) CloseTab(tab);
    }

    /// <summary>按顺序切换标签页（Ctrl+Tab / Ctrl+Shift+Tab，delta = +1 / -1）。</summary>
    public void SwitchTab(int delta)
    {
        if (ToolTabs.Count <= 1 || _activeTab is null) return;
        var index = ToolTabs.IndexOf(_activeTab);
        if (index < 0) return;
        var next = (index + delta) % ToolTabs.Count;
        if (next < 0) next += ToolTabs.Count;
        ActivateTab(ToolTabs[next]);
    }

    private void CreateTabAndNavigate(ShellLocation location, string searchText)
    {
        var tab = new ToolTab { SearchText = searchText };
        var insert = _activeTab is null ? ToolTabs.Count : ToolTabs.IndexOf(_activeTab) + 1;
        insert = Math.Clamp(insert, 0, ToolTabs.Count);
        ToolTabs.Insert(insert, tab);
        SwitchToTab(tab, location, searchText);
    }

    private void ActivateTab(ToolTab tab)
    {
        if (tab is null || ReferenceEquals(tab, _activeTab) || !ToolTabs.Contains(tab)) return;
        SwitchToTab(tab, tab.Location, tab.SearchText);
    }

    /// <summary>把活动标签切到 <paramref name="tab"/>，并按它记住的位置重建页面（不新增历史）。</summary>
    private void SwitchToTab(ToolTab tab, ShellLocation location, string searchText)
    {
        _activeTab = tab;
        foreach (var item in ToolTabs) item.IsActive = ReferenceEquals(item, tab);

        _searchText = searchText ?? "";
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(HasSearchText));
        OnPropertyChanged(nameof(ShowTagBar));

        _replayingHistory = true;
        try
        {
            ShowLocation(location);
        }
        finally
        {
            _replayingHistory = false;
        }

        // 新建标签时 ShowLocation 走的是“回放”分支（不记历史），这里把初始页补进去：
        // 之后从这一页再导航，后退才有落点；切换已有标签时当前页已在历史里，Push 会自动去重。
        if (_activeTab.History.Current is null || !_activeTab.History.Current.Equals(location))
        {
            _activeTab.History.Push(location);
        }

        NotifyHistoryChanged();
        NotifyTabCollectionChanged();
    }

    /// <summary>按页面位置重建界面（切换标签 / 回放历史共用）。</summary>
    private void ShowLocation(ShellLocation location)
    {
        switch (location.Kind)
        {
            case ShellLocationKind.Home:
                GoHome();
                break;

            case ShellLocationKind.Category when location.Node is { } node:
                NavigateToNode(node);
                break;

            case ShellLocationKind.Tool when location.Tool is { } tool:
                OpenTool(tool, markUsed: false);
                break;

            case ShellLocationKind.Settings:
                NavigateToSettings();
                break;

            default:
                GoHome();
                break;
        }
    }

    private void CloseTab(ToolTab tab)
    {
        if (tab is null || !ToolTabs.Contains(tab)) return;
        if (!ConfirmTabClose(tab)) return;

        // 关的是当前标签：先把活动标签切到邻居；只有这一个标签时补一个新的主页标签。
        if (ReferenceEquals(tab, _activeTab))
        {
            var index = ToolTabs.IndexOf(tab);
            ToolTab? next = index + 1 < ToolTabs.Count
                ? ToolTabs[index + 1]
                : index > 0 ? ToolTabs[index - 1] : null;

            if (next is null)
            {
                var replacement = new ToolTab();
                ToolTabs.Add(replacement);
                SwitchToTab(replacement, ShellLocation.Home, "");
            }
            else
            {
                SwitchToTab(next, next.Location, next.SearchText);
            }
        }

        ToolTabs.Remove(tab);
        CleanupClosedTab(tab);
        NotifyTabCollectionChanged();
    }

    /// <summary>关闭标签前问一下工具有没有未保存的东西（只有实现了 <see cref="ICloseConfirmer"/> 的工具会弹）。</summary>
    private bool ConfirmTabClose(ToolTab tab)
    {
        ToolViewModelBase? vm = null;

        if (ReferenceEquals(tab, _activeTab)
            && CurrentView is FrameworkElement activeView
            && activeView.DataContext is ToolViewModelBase activeVm)
        {
            vm = activeVm;
        }
        else if (tab.Location.Tool is { } tool
                 && _toolViewCache.TryGetValue(tool.Id, out var cachedView)
                 && cachedView.DataContext is ToolViewModelBase cachedVm)
        {
            vm = cachedVm;
        }
        else if (tab.Location.Tool is { } keptTool
                 && _keptAliveView is { } keptView
                 && keptView.DataContext is ToolViewModelBase keptVm
                 && string.Equals(keptVm.ToolId, keptTool.Id, StringComparison.OrdinalIgnoreCase))
        {
            vm = keptVm;
        }

        if (vm is not ICloseConfirmer confirmer) return true;

        try
        {
            return confirmer.ConfirmClose();
        }
        catch
        {
            return true;   // 和程序退出时的兜底一致：确认流程出错不困住用户
        }
    }

    /// <summary>关标签后把它的工具视图 / 后台播放清掉（别的标签还在用同一个工具时不丢缓存）。</summary>
    private void CleanupClosedTab(ToolTab tab)
    {
        if (tab.Location.Tool is not { } tool) return;

        var stillUsed = ToolTabs.Any(t =>
            t.Location.Tool is { } other &&
            string.Equals(other.Id, tool.Id, StringComparison.OrdinalIgnoreCase));
        if (stillUsed) return;

        if (_keptAliveTool is { } alive &&
            string.Equals(alive.Id, tool.Id, StringComparison.OrdinalIgnoreCase))
        {
            ClearKeptAlive(stopPlayback: true);
        }

        DropCachedToolView(tool.Id);
    }

    private void NotifyTabCollectionChanged()
    {
        OnPropertyChanged(nameof(ToolTabs));
        OnPropertyChanged(nameof(HasMultipleTabs));
        OnPropertyChanged(nameof(CanCloseActiveTab));
        OnPropertyChanged(nameof(ActiveTab));
    }

    /// <summary>点面包屑：主页回主页、类别进类别页、工具打开工具、主页设置进设置页。</summary>
    private void NavigateBreadcrumb(BreadcrumbItem item)
    {
        if (item.IsCurrent) return;
        if (item.IsSettings)
        {
            NavigateToSettings();
            return;
        }
        if (item.Tool is { } tool)
        {
            OpenTool(tool);
            return;
        }
        if (item.Node is { } node) NavigateToNode(node);
    }

    /// <summary>
    /// 开发调试 / 截图用：按类别路径直接进类别页（例如 "音游工具" 或 "音游工具/谱面处理"）。
    /// 路径不存在返回 false，不影响正常启动。
    /// </summary>
    public bool NavigateToCategory(IEnumerable<string>? path)
    {
        var node = _catalogRoot.FindByPath(path);
        if (node is null || node.IsRoot) return false;
        NavigateToNode(node);
        return true;
    }

    /// <summary>按路径查目录节点（调试 / 标签页演示用；找不到返回 null）。</summary>
    public ToolCatalogNode? FindCategoryNode(IEnumerable<string>? path) => _catalogRoot.FindByPath(path);

    /// <summary>
    /// 「返回上一级」对应的页面位置（右键在新标签页打开时用）：工具 → 所属类别；类别 → 父级；设置 → 主页。
    /// </summary>
    public ShellLocation? CurrentParentLocation => _pageKind switch
    {
        ShellPageKind.Tool => _currentToolNode.IsRoot
            ? ShellLocation.Home
            : ShellLocation.ForCategory(_currentToolNode),
        ShellPageKind.Category => _currentNode.Parent is { } parent
            ? (parent.IsRoot ? ShellLocation.Home : ShellLocation.ForCategory(parent))
            : ShellLocation.Home,
        ShellPageKind.Settings => ShellLocation.Home,
        _ => null,
    };

    /// <summary>侧边栏选中态：进入某类别子树时选中它的根类别；根层工具选中自己。</summary>
    private NavItem? FindNavItemForNode(ToolCatalogNode node)
    {
        if (node.IsRoot) return NavItems.FirstOrDefault(n => n.IsHome);

        // 快捷模式只有工具项、没有类别项：类别页就不强行高亮「首页」（免得看起来像还在主页）
        if (IsQuickSidebarMode) return null;

        var rootCategory = node.Breadcrumb.FirstOrDefault(n => !n.IsRoot);
        if (rootCategory is null) return NavItems.FirstOrDefault(n => n.IsHome);
        return NavItems.FirstOrDefault(n => n.Node is not null && ReferenceEquals(n.Node, rootCategory))
               ?? NavItems.FirstOrDefault(n => n.IsHome);
    }

    private NavItem? FindNavItemForTool(ITool tool)
    {
        if (tool.CategoryPath is { Count: > 0 })
        {
            var normalized = ToolCatalog.NormalizePath(tool.CategoryPath);
            var first = normalized.Count > 0 ? _catalogRoot.FindChild(normalized[0]) : null;
            if (first is not null)
            {
                var categoryItem = NavItems.FirstOrDefault(n => n.Node is not null && ReferenceEquals(n.Node, first));
                if (categoryItem is not null) return categoryItem;
            }
        }
        return NavItems.FirstOrDefault(n => ReferenceEquals(n.Tool, tool));
    }

    /// <summary>按当前页面类型、搜索词与排序方式重算「类别卡片 + 工具卡片 + 计数」。</summary>
    private void RefreshToolCards()
    {
        var keywords = ToolFilter.SplitKeywords(_searchText);
        var searching = keywords.Length > 0;

        // 类别卡片：只在「不搜索」时显示当前层的子类别
        CategoryCards.Clear();
        if (!searching)
        {
            var children = _pageKind == ShellPageKind.Category ? _currentNode.Children : _catalogRoot.Children;
            foreach (var child in children) CategoryCards.Add(new CategoryCard(child));
        }

        // 工具卡片：
        //   搜索中 → 主页在全部工具里扁平过滤（分类里的工具也能搜到）；类别页只在本类别子树里过滤；
        //   无搜索 → 主页显示根层工具；类别页显示当前类别下的**直接**工具（子类别用类别卡片继续下钻）。
        IReadOnlyList<ToolCard> visible;
        if (searching)
        {
            var scope = _pageKind == ShellPageKind.Category
                ? CardsOf(_currentNode.AllTools)
                : _allCards;
            visible = ToolFilter.Apply(scope, _searchText, _shell.SortMode);
        }
        else
        {
            var scope = _pageKind == ShellPageKind.Category
                ? CardsOf(_currentNode.Tools)
                : CardsOf(_catalogRoot.Tools);
            visible = ToolFilter.Sort(scope, _shell.SortMode);
        }

        ToolCards.Clear();
        foreach (var card in visible)
        {
            // 只有按“最近使用”排序时才在卡片上显示“x 分钟前用过”
            card.ShowLastUsed = _shell.SortMode == ToolSortMode.RecentlyUsed && card.LastUsed is not null;
            ToolCards.Add(card);
        }

        ShowCategoryCards = CategoryCards.Count > 0;
        ShowToolCards = ToolCards.Count > 0;
        ToolSectionTitle = searching
            ? "搜索结果"
            : (_pageKind == ShellPageKind.Category ? "工具" : "全部功能");

        HasNoResults = ToolCards.Count == 0 && CategoryCards.Count == 0;

        FilterSummary = searching
            ? (_pageKind == ShellPageKind.Category
                ? $"匹配 {ToolCards.Count} / {_currentNode.AllTools.Count} 个工具"
                : $"匹配 {ToolCards.Count} / {_allCards.Count} 个功能")
            : (_pageKind == ShellPageKind.Category
                ? (_currentNode.Children.Count > 0
                    ? $"共 {_currentNode.ToolCount} 个工具 · {_currentNode.Children.Count} 个子分类"
                    : $"共 {_currentNode.ToolCount} 个工具")
                : $"共 {_allCards.Count} 个功能");

        if (searching)
        {
            NoResultHint = $"没有匹配「{_searchText.Trim()}」的功能。"
                           + "试试更短的关键词——名称、分类、标签、描述、Id 都能搜到；"
                           + "也可以用空格组合多个关键词（比如「视频 mp3」）。";
        }
        else if (_pageKind == ShellPageKind.Category)
        {
            NoResultHint = $"「{_currentNode.Name}」下还没有工具。"
                           + "子类别会显示成上面的类别卡片，点进去就能看到里面的工具。";
        }
        else
        {
            NoResultHint = "还没有任何功能。把实现了 ITool 的 dll 放进程序目录或 plugins 目录，重启后就会出现在这里。";
        }
    }

    /// <summary>把一批工具换成它们对应的卡片（按 Id 去重，保持目录树里的顺序）。</summary>
    private IEnumerable<ToolCard> CardsOf(IEnumerable<ITool> tools)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tool in tools)
        {
            if (!_cardById.TryGetValue(tool.Id, out var card)) continue;
            if (!seen.Add(tool.Id)) continue;
            yield return card;
        }
    }

    /// <summary>
    /// 重算顶部面包屑：主页永远第一枚；类别页按祖先链；工具页 = 父类别路径 + 工具名（当前项）；
    /// 主页设置页 = 主页 + 主页设置（当前项，v0.26.0）。
    /// </summary>
    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();

        if (_pageKind == ShellPageKind.Settings)
        {
            Breadcrumbs.Add(BreadcrumbItem.ForHome(_catalogRoot, isCurrent: false, isFirst: true));
            Breadcrumbs.Add(BreadcrumbItem.ForSettings(isCurrent: true, isFirst: false));
            return;
        }

        if (_pageKind == ShellPageKind.Tool && _currentTool is { } tool)
        {
            var chain = _currentToolNode.Breadcrumb;   // 根 → 所属类别
            for (var i = 0; i < chain.Count; i++)
            {
                var node = chain[i];
                Breadcrumbs.Add(node.IsRoot
                    ? BreadcrumbItem.ForHome(node, isCurrent: false, isFirst: i == 0)
                    : BreadcrumbItem.ForCategory(node, isCurrent: false, isFirst: i == 0));
            }
            Breadcrumbs.Add(BreadcrumbItem.ForTool(tool, isFirst: Breadcrumbs.Count == 0));
            return;
        }

        var nodes = _pageKind == ShellPageKind.Category ? _currentNode.Breadcrumb : _catalogRoot.Breadcrumb;
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            var isCurrent = i == nodes.Count - 1;
            Breadcrumbs.Add(node.IsRoot
                ? BreadcrumbItem.ForHome(node, isCurrent, isFirst: i == 0)
                : BreadcrumbItem.ForCategory(node, isCurrent, isFirst: i == 0));
        }
    }

    /// <summary>重算页面标题区（类别页 / 主页顶部的 emoji、标题、描述、统计）。</summary>
    private void RefreshHeader()
    {
        switch (_pageKind)
        {
            case ShellPageKind.Category:
                CurrentNodeName = _currentNode.Name;
                CurrentNodeEmoji = _currentNode.EmojiIcon;
                CurrentNodeDescription = _currentNode.Description;
                CurrentNodeSummary = _currentNode.Children.Count > 0
                    ? $"共 {_currentNode.ToolCount} 个工具 · {_currentNode.Children.Count} 个子分类"
                    : $"共 {_currentNode.ToolCount} 个工具";
                break;

            case ShellPageKind.Tool when _currentTool is { } tool:
                CurrentNodeName = tool.Name;
                CurrentNodeEmoji = tool.EmojiIcon;
                CurrentNodeDescription = tool.Description;
                CurrentNodeSummary = "";
                break;

            case ShellPageKind.Settings:
                CurrentNodeName = "主页设置";
                CurrentNodeEmoji = "⚙";
                CurrentNodeDescription = "外壳设置：外观模式（深 / 浅 / 跟随系统）、界面风格与配色、背景图、主页显示、特效 / 粒子颜色、窗口行为，以及清理缓存与重建配置";
                CurrentNodeSummary = "";
                break;

            default:
                CurrentNodeName = "工具集主页";
                CurrentNodeEmoji = "🏠";
                CurrentNodeDescription = "";
                CurrentNodeSummary = $"共 {_allCards.Count} 个功能 · {_catalogRoot.Children.Count} 个类别";
                break;
        }

        OnPropertyChanged(nameof(IsHomePage));
        OnPropertyChanged(nameof(IsCategoryPage));
        OnPropertyChanged(nameof(IsToolPage));
        OnPropertyChanged(nameof(IsSettingsPage));
        OnPropertyChanged(nameof(ShowTagBar));
    }

    // ---------- 主页设置页（v0.26.0 起从独立小窗改成页面） ----------

    /// <summary>
    /// 打开「主页设置」页面（主页右上角 ⚙ / 托盘菜单都走它）。
    /// v0.26.0 起设置是主窗口里的一个页面：面包屑显示「主页 › 主页设置」，后退 / 前进也能回到它。
    /// </summary>
    public void OpenSettings() => NavigateToSettings();

    /// <summary>导航到「主页设置」页（重复进入不新增历史，由 <see cref="RecordHistory"/> 去重）。</summary>
    private void NavigateToSettings()
    {
        if (_pageKind == ShellPageKind.Settings) return;

        CloseCurrentTool();
        _pageKind = ShellPageKind.Settings;
        _currentTool = null;

        // 设置页不是功能列表里的一项：清掉侧边栏选中态，避免看起来像还在某个工具里
        _syncingNav = true;
        SelectedNavItem = null;
        _syncingNav = false;

        CurrentView = new ShellSettingsView { DataContext = this };
        Maintenance.Refresh();   // 每次进设置页都重新扫一遍缓存 / 配置现状（文件可能被别人改过）
        UpdateBreadcrumbs();
        RefreshHeader();
        RecordHistory(ShellLocation.Settings);
        CurrentTitle = "主页设置";
        UpdateMiniPanel();
    }

    // ---------- 缓存清理 / 配置重建（v0.39.0，板块见 MaintenanceViewModel） ----------

    /// <summary>
    /// 「导入配置」收尾：配置 / 数据已经写进本地，这里让界面按新配置重刷一遍（尽量不重启）。
    /// 失败的异常由调用方（<see cref="MaintenanceViewModel"/>）捕获并显示，不吞在这里。
    /// </summary>
    private void OnConfigImported(ConfigArchiveResult result)
    {
        // 布局记忆（Config\layout.json）在 ConfigArchive 导入时已经 ReloadFromDisk 过，
        // 它会触发 ResetCompleted 让开着的页面重新按记忆里的尺寸排；这里只管外壳自己的外观。
        RefreshAfterConfigImport(result.AffectedConfigToolIds);
    }

    /// <summary>
    /// 「重建配置」真正执行的地方：删配置文件 + 把内存里的配置改回默认值（<see cref="ToolConfigStore.ResetTool"/>）。
    /// 外壳自己的配置被重建时要额外刷新界面（主题、特效、排序依据…），否则界面还在用重置前的状态。
    /// </summary>
    private bool ResetToolConfig(string toolId)
    {
        var ok = ToolConfigStore.ResetTool(toolId);
        if (!string.Equals(toolId, ShellToolId, StringComparison.OrdinalIgnoreCase))
        {
            DropCachedToolView(toolId);   // 缓存里的旧界面 / 旧内存配置也要清掉，下次打开才是默认值
        }

        if (string.Equals(toolId, ShellToolId, StringComparison.OrdinalIgnoreCase))
        {
            RefreshAfterShellConfigReset();
        }
        else if (string.Equals(toolId, "ai", StringComparison.OrdinalIgnoreCase))
        {
            Ai.RefreshAll();   // 全局 AI 配置被重建：设置页的 Key / 模型 / 工具开关全部重读
        }
        return ok;
    }

    /// <summary>
    /// 外壳配置（<c>Config\shell\config.json</c>）被「重建配置」重置后刷新界面。
    ///
    /// <para><see cref="ShellConfig"/> 是<b>原地</b>改回默认值的（对象身份不变），所以大部分绑定靠
    /// 属性变更通知自动刷新；这里补三类非绑定 / 需要重建的状态：</para>
    /// <list type="number">
    ///   <item>主题要重新 <see cref="ThemeManager.Apply"/>（换肤不是绑定）；</item>
    ///   <item>特效勾选项 / 参数滑块是按配置现建的，要重新 <see cref="InitializeEffects"/>；</item>
    ///   <item>「最近使用」被清空 → 卡片上的时间与排序依据要重算。</item>
    /// </list>
    /// </summary>
    public void RefreshAfterShellConfigReset()
    {
        _themeOverride = null;              // 调试覆盖也清掉，以重建后的配置为准
        _appearanceModeOverride = null;
        _paletteOverride = null;
        _homeTagsVisibleOverride = null;
        IsTagBarExpanded = false;           // 回到默认：标签墙 3 行
        InitializeThemePalettes();          // 配色卡片按新配置重新选默认项
        EnsureSystemThemeTimer();
        ApplyTheme(force: true);            // 主题 / 色调 / 外观模式都回默认
        ReloadBackgroundImage();            // 背景图也回默认（配置清空 → 不显示；旧图片文件留在 Data 里不删）
        ReloadCustomCursorImage();          // 自定义光标也回默认（历史文件不删）

        InitializeEffects();
        OnPropertyChanged(nameof(AutoEffectOptions));
        OnPropertyChanged(nameof(ClickEffectOptions));
        NotifyTuningChanged();
        SyncThemeBlurOptions();           // 三条模糊度滑块也回默认值
        SyncContextMenuOptions();          // 右键菜单模糊 / 出现效果回默认值
        SyncCloudOptions();               // 云间天上的速度 / 密度也回默认值
        ResetRenderGpu();                 // 渲染 GPU 回「自动」并清掉 Windows 图形首选项里的本程序项
        SyncStartWithWindowsOnStartup();  // 开机自启回默认（关）→ 顺手清掉注册表里那条启动项
        ApplyPaneSplitterHintOpacity();   // 分隔条提示线也回默认（0.18）

        foreach (var card in _allCards) card.LastUsed = null;   // LastUsed 字典已被重置为空

        OnPropertyChanged(string.Empty);    // 其余所有绑定（主题单选、粒子颜色、关闭行为、标签墙…）全部重读
        NotifyUiThemeChanged();
        RebuildNavItems();                  // 快捷栏开关 / 内容也可能被重置回默认（完整功能列表）
        RefreshToolCards();
        RefreshHeader();
    }

    // ---------- 工具切换 / 后台保活 ----------

    /// <summary>
    /// 「导入配置」写完盘之后刷新界面：与 <see cref="RefreshAfterShellConfigReset"/> 同样的重放清单，
    /// 但<b>不</b>把任何东西改成默认值 —— 一切以刚导入的配置为准。
    ///
    /// <para>与重置版的差别：不清调试覆盖（用户可能正用 <c>YLT_THEME</c> 之类的调试参数）、
    /// 不 <see cref="ResetRenderGpu"/>（渲染 GPU 是系统级设置、要重启才生效，交给用户自己决定）、
    /// 不把标签墙 / 特效勾选的「临时展开状态」推回默认。</para>
    /// </summary>
    public void RefreshAfterConfigImport(IReadOnlyList<string> affectedToolIds)
    {
        // 被覆盖配置的功能很可能还开着旧界面 / 旧内存配置：丢掉缓存，下次进来按新配置重建
        foreach (var toolId in affectedToolIds)
        {
            if (string.Equals(toolId, ShellToolId, StringComparison.OrdinalIgnoreCase)) continue;
            DropCachedToolView(toolId);
        }

        // 外壳自己的配置（主题 / 背景 / 粒子 / 主页卡片…）——这些都不是绑定，要重放一遍
        InitializeThemePalettes();          // 配色卡片按导入进来的配色重新选默认项
        EnsureSystemThemeTimer();
        ApplyTheme(force: true);            // 主题 / 色调 / 外观模式
        ReloadBackgroundImage();            // 背景图（导入包里已换成新文件 / 新路径，这里读配置重挂）
        ReloadCustomCursorImage();          // 自定义光标

        InitializeEffects();
        OnPropertyChanged(nameof(AutoEffectOptions));
        OnPropertyChanged(nameof(ClickEffectOptions));
        NotifyTuningChanged();
        SyncThemeBlurOptions();
        SyncContextMenuOptions();
        SyncCloudOptions();
        ApplyPaneSplitterHintOpacity();     // 分隔条提示线透明度

        OnPropertyChanged(nameof(RenderGpuRestartPending));   // 导入的渲染设置可能要重启才生效
        SyncStartWithWindowsOnStartup();     // 导入的开机自启设置要落到注册表（不影响本次运行）
        OnPropertyChanged(string.Empty);     // 其余所有绑定（主题单选、粒子颜色、关闭行为、标签墙…）全部重读
        NotifyUiThemeChanged();
        RebuildNavItems();                   // 快捷栏开关 / 内容
        RefreshToolCards();                  // 「最近使用」等卡片状态
        RefreshHeader();
    }

    /// <summary>
    /// 切换功能前通知上一个工具：落盘未保存的配置、停止后台任务。
    /// <para>如果它说自己要「后台继续」（<see cref="IBackgroundTool"/>），就**把视图留着不销毁**
    /// —— 视图一销毁，里面的播放器也就没了；左下角的迷你条会接管暂停 / 换歌。</para>
    /// </summary>
    private void CloseCurrentTool()
    {
        if (CurrentView is not FrameworkElement fe || fe.DataContext is not ToolViewModelBase vm) return;

        if (vm is IBackgroundTool background && background.KeepAliveOnLeave)
        {
            KeepAliveView(fe, vm, background);
            return;
        }

        // 其它工具：把视图连同 ViewModel 一起留着，切回来原样挂回去 —— 打开的文件 / 文件夹 / 列表 /
        // 游戏局面 / 下载进度都还在。真释放只发生在三种情况：缓存超上限被淘汰、重建配置、程序退出。
        CacheToolView(fe, vm);

        // 当前这个工具不再要求后台保活：只有「保活的就是它自己」时才放掉（并且先停声）。
        if (ReferenceEquals(_keptAliveView, fe))
        {
            ClearKeptAlive(stopPlayback: true);
        }
    }

    /// <summary>把工具视图放进缓存（只留一份；同一工具已有旧视图时先真的 Dispose 掉旧的）。</summary>
    private void CacheToolView(FrameworkElement view, ToolViewModelBase vm)
    {
        try { vm.ConfigStore.Flush(); } catch { /* 落盘失败不影响切换 */ }

        var id = vm.ToolId;
        if (_toolViewCache.TryGetValue(id, out var old) && !ReferenceEquals(old, view))
        {
            DisposeToolView(old);
        }

        _toolViewCache[id] = view;
        _toolViewCacheOrder.Remove(id);
        _toolViewCacheOrder.Add(id);

        while (_toolViewCacheOrder.Count > MaxCachedToolViews)
        {
            var oldest = _toolViewCacheOrder[0];
            _toolViewCacheOrder.RemoveAt(0);
            if (_toolViewCache.Remove(oldest, out var evicted)) DisposeToolView(evicted);
        }
    }

    /// <summary>从缓存取回某个工具的视图（取不到 / 工具 Id 对不上返回 null）。</summary>
    private FrameworkElement? TryTakeCachedToolView(string toolId)
    {
        if (!_toolViewCache.Remove(toolId, out var view)) return null;

        _toolViewCacheOrder.Remove(toolId);

        if (view.DataContext is ToolViewModelBase vm
            && string.Equals(vm.ToolId, toolId, StringComparison.OrdinalIgnoreCase))
        {
            vm.NotifyOpened();   // 恢复后台自动保存（离开时 Flush 过，但没 StopWatching 也不冲突）
            return view;
        }

        DisposeToolView(view);
        return null;
    }

    /// <summary>真的丢掉一个缓存视图：先让工具清理（停定时器 / 后台任务 / 释放文档），再 Dispose。</summary>
    private static void DisposeToolView(FrameworkElement view)
    {
        if (view.DataContext is not ToolViewModelBase vm) return;
        try { vm.NotifyClosed(); } catch { /* 清理失败不影响切换 */ }
        try { vm.Dispose(); } catch { /* 同上 */ }
    }

    /// <summary>
    /// 程序退出 / 系统关机前，把当前工具和所有缓存工具都关掉（本来就该在 App.Exit 里调）。
    /// 不调用的话，缓存里的定时器 / 后台任务会一直活到进程结束。
    /// </summary>
    public void ShutdownTools()
    {
        _systemThemeTimer.Stop();
        _titleBarClockTimer.Stop();

        if (CurrentView is FrameworkElement current) DisposeToolView(current);
        CurrentView = null;

        foreach (var view in _toolViewCache.Values.ToList()) DisposeToolView(view);
        _toolViewCache.Clear();
        _toolViewCacheOrder.Clear();

        ClearKeptAlive(stopPlayback: true);
    }

    /// <summary>
    /// 真正退出前问一遍所有还活着的工具「有没有未保存的东西」。
    ///
    /// <para>只认实现了 <see cref="ICloseConfirmer"/> 的工具（目前是谱面编辑器）。
    /// 任意一个返回 false（用户点了「取消」）就中止退出。</para>
    ///
    /// <para>⚠ 顺序：先问**当前页**（用户眼前那个），再问缓存里的 —— 缓存里的工具也改过东西。</para>
    /// </summary>
    /// <returns>true = 可以退出；false = 用户取消。</returns>
    public bool ConfirmCloseTools()
    {
        var seen = new HashSet<ToolViewModelBase>();

        // 当前页优先（用户眼前那个）
        if (CurrentView is FrameworkElement currentPage &&
            currentPage.DataContext is ToolViewModelBase currentVm &&
            !ConfirmOne(currentVm, seen))
        {
            return false;
        }

        // 缓存里的工具也改过东西
        foreach (var view in _toolViewCache.Values)
        {
            if (view.DataContext is not ToolViewModelBase vm) continue;
            if (!ConfirmOne(vm, seen)) return false;
        }

        return true;
    }

    private static bool ConfirmOne(ToolViewModelBase vm, HashSet<ToolViewModelBase> seen)
    {
        if (!seen.Add(vm)) return true;
        if (vm is not ICloseConfirmer confirmer) return true;

        try
        {
            return confirmer.ConfirmClose();
        }
        catch
        {
            // 确认流程出错时不要困住用户（但也别吞掉真正需要的保存：错误已由工具自己记日志）
            return true;
        }
    }

    /// <summary>「重建配置」后把该工具缓存里的旧视图丢掉，下次打开按新配置重新建（否则界面还是旧设置）。</summary>
    private void DropCachedToolView(string toolId)
    {
        if (!_toolViewCache.Remove(toolId, out var view)) return;
        _toolViewCacheOrder.Remove(toolId);
        DisposeToolView(view);
    }

    /// <summary>留住一个后台视图（只留一份；旧视图真要丢掉时先停声）。</summary>
    private void KeepAliveView(FrameworkElement view, ToolViewModelBase vm, IBackgroundTool background)
    {
        if (ReferenceEquals(_keptAliveView, view)) return;

        ClearKeptAlive(stopPlayback: true);   // 旧的背景视图不会再回来：先停声，避免两个播放器同时响

        _keptAliveView = view;
        _keptAliveTool = Tools.FirstOrDefault(t => t.Id == vm.ToolId);
        _keptAliveBackground = background;
        background.BackgroundStateChanged -= OnBackgroundStateChanged;
        background.BackgroundStateChanged += OnBackgroundStateChanged;

        UpdateMiniPanel();
    }

    /// <summary>
    /// 放掉后台视图的引用。
    /// <para><paramref name="stopPlayback"/> = true 表示这个视图**真的不要了**（不会再挂回界面）：
    /// 必须让工具先停掉后台播放（<see cref="IBackgroundTool.StopBackgroundPlayback"/>），
    /// 否则 MediaElement 还挂着媒体继续出声、又没人能控制它 —— 就是「重复音频 / 偶发断音」的来源。</para>
    /// <para>只是「拿到引用、马上原样复用」时传 false（例如打开播放器复用保活的视图）。</para>
    /// </summary>
    private void ClearKeptAlive(bool stopPlayback)
    {
        if (_keptAliveBackground is not null)
        {
            _keptAliveBackground.BackgroundStateChanged -= OnBackgroundStateChanged;
            if (stopPlayback)
            {
                try { _keptAliveBackground.StopBackgroundPlayback(); }
                catch { /* 释放流程里别把切换页面搞崩 */ }
            }
        }

        _keptAliveView = null;
        _keptAliveTool = null;
        _keptAliveBackground = null;
        UpdateMiniPanel();
    }

    private void OnBackgroundStateChanged(object? sender, EventArgs e) => UpdateMiniPanel();

    /// <summary>
    /// 迷你条只在「后台工具不在前台」且「它自己说该显示」时出现。
    /// 前台 / 后台的判定用视图实例比较，不需要工具自己汇报。
    /// </summary>
    private void UpdateMiniPanel()
    {
        var show = _keptAliveView is not null
                   && _keptAliveBackground is not null
                   && !ReferenceEquals(CurrentView, _keptAliveView)
                   && _keptAliveBackground.ShowMiniPanel;

        MiniPanelSource = show ? _keptAliveView!.DataContext : null;
        MiniPanelVisible = show;
    }

    /// <summary>记一笔“这个功能刚被用过”（“最近使用”排序与卡片提示都靠它）。</summary>
    private void MarkToolUsed(string toolId)
    {
        _shell.MarkUsed(toolId);   // 字典改动会被 ToolConfigStore 的后台内容比对捡到并落盘
        var card = _allCards.FirstOrDefault(c => c.Id == toolId);
        if (card is not null) card.LastUsed = DateTime.Now;
    }

    /// <summary>打开一个工具页。<paramref name="markUsed"/>=false 用于按历史回放（不刷新“最近使用”）。</summary>
    private void OpenTool(ITool tool, bool markUsed = true)
    {
        CloseCurrentTool();
        if (markUsed) MarkToolUsed(tool.Id);

        _pageKind = ShellPageKind.Tool;
        _currentTool = tool;
        _currentToolNode = _catalogRoot.FindByPath(tool.CategoryPath) ?? _catalogRoot;
        _currentNode = _currentToolNode;

        _syncingNav = true;
        SelectedNavItem = FindNavItemForTool(tool);
        _syncingNav = false;

        // 之前被“后台保活”的正是这个工具的视图 → 原样挂回去：播放不断，列表 / 设置状态都还在
        // （判据用**视图自己 DataContext 的 ToolId**，不依赖 _keptAliveTool 的工具查找结果）
        FrameworkElement? reused = null;
        if (_keptAliveView is { } kept
            && kept.DataContext is ToolViewModelBase keptVm
            && string.Equals(keptVm.ToolId, tool.Id, StringComparison.OrdinalIgnoreCase))
        {
            reused = kept;
            ClearKeptAlive(stopPlayback: false);   // 马上复用它：**不能**停声
        }
        else
        {
            // 普通工具：从「离开时留下的视图缓存」里原样拿回来（ViewModel / 打开的文件 / 阅读位置都还在）
            reused = TryTakeCachedToolView(tool.Id);
        }

        CurrentView = reused ?? tool.CreateView();
        (reused?.DataContext as ToolViewModelBase)?.NotifyOpened();   // 恢复后台自动保存

        UpdateBreadcrumbs();
        RefreshHeader();
        RecordHistory(ShellLocation.ForTool(tool));
        CurrentTitle = tool.Name;
        UpdateMiniPanel();
    }
}
