using System.Windows;
using YuLiangToolkit.Core.AI;
using YuLiangToolkit.Core.Tools;
using YuLiangToolkit.Tools.AppDataCleaner.ViewModels;
using YuLiangToolkit.Tools.AppDataCleaner.Views;

namespace YuLiangToolkit.Tools.AppDataCleaner;

/// <summary>
/// 「AppData 清理」工具入口：扫描 AppData 顶层文件 / 文件夹，结合规则与 AI 分析判断能不能删，
/// 默认删除到回收站，分析记录在文件 / 文件夹还存在时一直保留。
/// </summary>
public sealed class AppDataCleanerTool : ITool, IAiTool
{
    public string Id => AppDataCleanerConfig.ToolId;

    public string Name => "AppData 清理";

    public string Description =>
        "扫描 %LOCALAPPDATA% / %APPDATA% / LocalLow，按大小和应用匹配列出可疑目录；支持 AI 联网分析文件用途与删除风险，分析记录会保留，删除默认进回收站。";

    public string EmojiIcon => "🧹";

    public string Category => "系统";

    public IReadOnlyList<string> CategoryPath => new[] { "系统" };

    public IReadOnlyList<string> Tags => new[]
    {
        "AppData", "缓存", "清理", "磁盘", "C盘", "AI", "分析", "回收站",
    };

    public int Order => 520;

    /// <inheritdoc />
    public string AiFeatureName => "AI 文件夹分析";

    /// <inheritdoc />
    public string AiFeatureDescription => "把 AppData 文件 / 文件夹的名称、路径、大小等元数据交给 AI 分析用途与删除风险（可联网搜索公开资料）";

    public FrameworkElement CreateView()
        => new AppDataCleanerView { DataContext = new AppDataCleanerViewModel() };
}
