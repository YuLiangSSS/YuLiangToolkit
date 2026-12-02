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
public partial class MainViewModel : ObservableObject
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

}
