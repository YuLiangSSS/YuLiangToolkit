using YuLiangToolkit.Core.Tools;

namespace YuLiangToolkit.App.Models;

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
