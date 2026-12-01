using YuLiangToolkit.Core.Mvvm;

namespace YuLiangToolkit.App.Models;

/// <summary>标签页的摆放位置（主页设置 → 界面布局 → 工具标签页）。</summary>
public enum ToolTabPlacement
{
    /// <summary>顶部横向标签栏（默认，和浏览器一样）。</summary>
    Top,

    /// <summary>左侧竖向标签栏，会把原「功能列表」栏往右挤。</summary>
    Left,
}

/// <summary>
/// 一个工具标签页：记住它当前停在哪一页、自己的后退 / 前进历史，以及页面上的搜索词。
///
/// <para>标签页只保存「页面位置」和界面状态，不直接持有工具视图：工具视图仍由
/// <c>MainViewModel</c> 的缓存统一管理（切走不销毁、切回来原样复用），
/// 这样同一个工具不会因为多开标签而出现两份定时器 / 两份播放器。</para>
///
/// <para>本类不碰 WPF，自检可以直接构造并断言标题 / emoji / 历史。</para>
/// </summary>
public sealed class ToolTab : ObservableObject
{
    private string _title = "主页";
    private string _emoji = "🏠";
    private string _toolTip = "主页";
    private bool _isActive;

    /// <summary>标签页稳定 Id（只用于界面识别，不写配置）。</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>这个标签页自己的浏览历史（主页 / 类别 / 工具 / 设置都算一页）。</summary>
    public NavigationHistory<ShellLocation> History { get; } = new();

    private ShellLocation _location = ShellLocation.Home;

    /// <summary>当前页面位置（切换标签 / 恢复页面时用）。</summary>
    public ShellLocation Location => _location;

    /// <summary>标签上显示的文字（主页 / 类别名 / 工具名 / 主页设置）。</summary>
    public string Title
    {
        get => _title;
        private set => Set(ref _title, value);
    }

    /// <summary>标签上显示的 emoji。</summary>
    public string Emoji
    {
        get => _emoji;
        private set => Set(ref _emoji, value);
    }

    /// <summary>鼠标悬停在标签上时的完整说明。</summary>
    public string ToolTip
    {
        get => _toolTip;
        private set => Set(ref _toolTip, value);
    }

    /// <summary>当前是不是正在显示的标签（界面用它高亮）。</summary>
    public bool IsActive
    {
        get => _isActive;
        set => Set(ref _isActive, value);
    }

    /// <summary>这个标签页最后停留的页面上的搜索词（切回标签时恢复）。</summary>
    public string SearchText { get; set; } = "";

    /// <summary>把标签标题 / 图标更新成某个页面位置的显示信息。</summary>
    public void UpdateFromLocation(ShellLocation location)
    {
        _location = location;
        Emoji = location.Emoji;
        Title = location.Title;
        ToolTip = location.Kind switch
        {
            ShellLocationKind.Category when location.Node is { } node => "分类：" + node.PathText,
            ShellLocationKind.Tool when location.Tool is { } tool => "工具：" + tool.Name,
            ShellLocationKind.Settings => "主页设置",
            _ => "主页",
        };
    }
}
