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

public partial class MainViewModel
{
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
}
